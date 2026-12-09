using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace GameDock.Services.Platform;

/// <summary>
/// Keeps App Launcher to one running copy per user. The first copy holds an exclusive lock on
/// <c>instance.lock</c> in the settings folder (released by the OS even if the process crashes) and listens on a
/// local pipe. A later copy fails to take the lock, asks the running copy through that pipe to show its window and
/// exits before any UI is created.
/// </summary>
/// <remarks>
/// The pipe is restricted to the current user (<see cref="PipeOptions.CurrentUserOnly"/>). On Linux / macOS it is a
/// Unix domain socket next to the lock file, so it stays inside the user's private settings folder.
/// </remarks>
public sealed class SingleInstanceGuard : IDisposable
{
    private const string LockFileName = "instance.lock";
    private const string SocketFileName = "instance.sock";
    private const byte ActivateMessage = 1;

    /// <summary>Unix domain socket paths are limited to ~104 bytes (macOS) / 108 bytes (Linux).</summary>
    private const int MaxSocketPathLength = 100;

    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>A connected client must send its message quickly; a silent one must not block later activations.</summary>
    private static readonly TimeSpan MessageTimeout = TimeSpan.FromSeconds(2);

    private readonly FileStream? _lock;
    private readonly string _pipeName;
    private CancellationTokenSource? _listening;

    private SingleInstanceGuard(FileStream? lockFile, string pipeName)
    {
        _lock = lockFile;
        _pipeName = pipeName;
    }

    /// <summary>
    /// <c>false</c> when the lock file could not be created at all (e.g. read-only settings folder): the app then runs
    /// without the single-instance check rather than not starting.
    /// </summary>
    public bool IsEnforced => _lock is not null;

    /// <summary>
    /// Takes the single-instance lock in <paramref name="folder"/>.
    /// </summary>
    /// <param name="folder">Per-user folder that holds the lock file (created if missing).</param>
    /// <param name="wait">
    /// How long to keep retrying while another copy holds the lock, e.g. right after an update while the old version
    /// is still shutting down. <see cref="TimeSpan.Zero"/> tries once.
    /// </param>
    /// <returns>The guard (dispose it on exit), or <c>null</c> if another copy is running.</returns>
    public static SingleInstanceGuard? TryAcquire(string folder, TimeSpan wait = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);

        var lockPath = Path.Combine(folder, LockFileName);
        var pipeName = GetPipeName(folder);
        var deadline = Environment.TickCount64 + (long)Math.Max(0, wait.TotalMilliseconds);

        while (true)
        {
            try
            {
                Directory.CreateDirectory(folder);

                // FileShare.None: a sharing lock on Windows, flock(LOCK_EX) on Linux / macOS.
                // The file is never deleted: unlinking it could let two processes lock different files.
                var stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
                    bufferSize: 1, FileOptions.None);
                return new SingleInstanceGuard(stream, pipeName);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or DirectoryNotFoundException
                                           or PathTooLongException)
            {
                Debug.WriteLine($"Single-instance lock unavailable, running without it: {ex.Message}");
                return new SingleInstanceGuard(null, pipeName);
            }
            catch (IOException)
            {
                // Held by the running copy.
                if (Environment.TickCount64 >= deadline)
                    return null;

                Thread.Sleep(RetryInterval);
            }
        }
    }

    /// <summary>
    /// Asks the copy that holds the lock in <paramref name="folder"/> to bring its window to the front.
    /// Waits up to <paramref name="timeout"/> for it to listen (it may itself be starting up).
    /// </summary>
    /// <returns><c>true</c> if the request was delivered.</returns>
    public static bool SignalRunningInstance(string folder, TimeSpan timeout)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);

        // This process was just started by the user, so Windows lets it hand the foreground over to the running copy.
        if (OperatingSystem.IsWindows())
            AllowSetForegroundWindow(AsfwAny);

        try
        {
            using var client = new NamedPipeClientStream(".", GetPipeName(folder), PipeDirection.Out,
                PipeOptions.CurrentUserOnly);
            client.Connect((int)Math.Clamp(timeout.TotalMilliseconds, 0, int.MaxValue));
            client.WriteByte(ActivateMessage);
            client.Flush();
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Could not reach the running App Launcher: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Starts listening (on a thread-pool thread) for activation requests from later copies.
    /// <paramref name="onActivationRequested"/> runs on a background thread: marshal to the UI thread yourself.
    /// Does nothing when the lock is not held or listening has already started.
    /// </summary>
    public void StartListening(Action onActivationRequested)
    {
        ArgumentNullException.ThrowIfNull(onActivationRequested);

        if (_lock is null || _listening is not null)
            return;

        _listening = new CancellationTokenSource();
        var token = _listening.Token;
        _ = Task.Run(() => ListenAsync(onActivationRequested, token), token);
    }

    public void Dispose()
    {
        // Cancelled but not disposed: the listener may still be linking a timeout to its token.
        _listening?.Cancel();

        _lock?.Dispose();
    }

    /// <summary>
    /// Windows: a pipe name (machine-wide namespace, so derived from the per-user folder).
    /// Linux / macOS: an absolute socket path, which .NET uses as is.
    /// </summary>
    internal static string GetPipeName(string folder)
    {
        var fullPath = Path.GetFullPath(folder);
        var hash = Fnv1A(OperatingSystem.IsWindows() ? fullPath.ToUpperInvariant() : fullPath);

        if (OperatingSystem.IsWindows())
            return $"GameDock-{hash:x16}";

        var socketPath = Path.Combine(fullPath, SocketFileName);
        return socketPath.Length <= MaxSocketPathLength
            ? socketPath
            : Path.Combine(Path.GetTempPath(), $"GameDock-{hash:x16}.sock");
    }

    private async Task ListenAsync(Action onActivationRequested, CancellationToken cancellationToken)
    {
        var buffer = new byte[1];

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                // We hold the lock, so a socket file left here can only be from a copy that crashed.
                DeleteStaleSocket();

                await using var server = new NamedPipeServerStream(_pipeName, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);

                using var messageTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                messageTimeout.CancelAfter(MessageTimeout);
                var read = await server.ReadAsync(buffer, messageTimeout.Token).ConfigureAwait(false);

                if (read == 1 && buffer[0] == ActivateMessage)
                    onActivationRequested();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // A client that disconnected or timed out, or a pipe that cannot be created right now: try again,
                // without spinning if the problem persists. Never let this take the app down.
                Debug.WriteLine($"Single-instance listener: {ex.Message}");
                try
                {
                    await Task.Delay(RetryInterval, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    private void DeleteStaleSocket()
    {
        if (OperatingSystem.IsWindows())
            return;

        try
        {
            File.Delete(_pipeName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Could not remove {_pipeName}: {ex.Message}");
        }
    }

    /// <summary>64-bit FNV-1a: stable across processes, unlike <see cref="string.GetHashCode()"/>.</summary>
    private static ulong Fnv1A(string text)
    {
        var hash = 14695981039346656037UL;
        foreach (var c in text)
        {
            hash ^= c;
            hash *= 1099511628211UL;
        }

        return hash;
    }

    private const int AsfwAny = -1;

    // DllImport rather than LibraryImport: the latter would need AllowUnsafeBlocks for one blittable call.
    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
