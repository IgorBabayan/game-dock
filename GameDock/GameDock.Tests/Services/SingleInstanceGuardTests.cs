using GameDock.Services.Platform;
using GameDock.Tests.Support;

namespace GameDock.Tests.Services;

public class SingleInstanceGuardTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly TempDirectory _temp = new();

    private string Folder => _temp.Combine("settings");

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void TryAcquire_FirstCopy_GetsTheLock()
    {
        using var guard = SingleInstanceGuard.TryAcquire(Folder);

        Assert.NotNull(guard);
        Assert.True(guard.IsEnforced);
        Assert.True(File.Exists(Path.Combine(Folder, "instance.lock")));
    }

    [Fact]
    public void TryAcquire_WhileHeld_ReturnsNull()
    {
        using var first = SingleInstanceGuard.TryAcquire(Folder);

        Assert.NotNull(first);
        Assert.Null(SingleInstanceGuard.TryAcquire(Folder));
    }

    [Fact]
    public void TryAcquire_AfterRelease_Succeeds()
    {
        SingleInstanceGuard.TryAcquire(Folder)!.Dispose();

        using var second = SingleInstanceGuard.TryAcquire(Folder);

        Assert.NotNull(second);
    }

    [Fact]
    public async Task TryAcquire_WithWait_GetsTheLockOnceReleased()
    {
        var first = SingleInstanceGuard.TryAcquire(Folder)!;
        var release = Task.Run(async () =>
        {
            await Task.Delay(300);
            first.Dispose();
        });

        using var second = SingleInstanceGuard.TryAcquire(Folder, TimeSpan.FromSeconds(10));
        await release;

        Assert.NotNull(second);
    }

    [Fact]
    public void TryAcquire_WithWait_GivesUpAfterTheWait()
    {
        using var first = SingleInstanceGuard.TryAcquire(Folder);

        Assert.Null(SingleInstanceGuard.TryAcquire(Folder, TimeSpan.FromMilliseconds(300)));
    }

    [Fact]
    public void TryAcquire_EmptyFolder_Throws()
    {
        Assert.ThrowsAny<ArgumentException>(() => SingleInstanceGuard.TryAcquire(" "));
    }

    [Fact]
    public async Task SignalRunningInstance_ActivatesTheListeningCopy()
    {
        using var guard = SingleInstanceGuard.TryAcquire(Folder)!;
        var activated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        guard.StartListening(() => activated.TrySetResult());

        Assert.True(SingleInstanceGuard.SignalRunningInstance(Folder, Timeout));
        await activated.Task.WaitAsync(Timeout);
    }

    [Fact]
    public async Task SignalRunningInstance_KeepsWorkingForLaterCopies()
    {
        using var guard = SingleInstanceGuard.TryAcquire(Folder)!;
        var count = 0;
        var twice = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        guard.StartListening(() =>
        {
            if (Interlocked.Increment(ref count) == 2)
                twice.TrySetResult();
        });

        Assert.True(SingleInstanceGuard.SignalRunningInstance(Folder, Timeout));
        Assert.True(SingleInstanceGuard.SignalRunningInstance(Folder, Timeout));
        await twice.Task.WaitAsync(Timeout);
    }

    [Fact]
    public async Task SignalRunningInstance_BackToBackLaunches_AreAllDelivered()
    {
        // Regression: a client connecting while the previous one was being served used to be lost on Linux / macOS.
        const int launches = 10;
        using var guard = SingleInstanceGuard.TryAcquire(Folder)!;
        var count = 0;
        var all = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        guard.StartListening(() =>
        {
            if (Interlocked.Increment(ref count) == launches)
                all.TrySetResult();
        });

        for (var i = 0; i < launches; i++)
            Assert.True(SingleInstanceGuard.SignalRunningInstance(Folder, Timeout));

        await all.Task.WaitAsync(Timeout);
        Assert.Equal(launches, Volatile.Read(ref count));
    }

    [Fact]
    public void SignalRunningInstance_NobodyListening_ReturnsFalse()
    {
        Assert.False(SingleInstanceGuard.SignalRunningInstance(Folder, TimeSpan.FromMilliseconds(200)));
    }

    [Fact]
    public void SignalRunningInstance_AfterDispose_ReturnsFalse()
    {
        var guard = SingleInstanceGuard.TryAcquire(Folder)!;
        guard.StartListening(() => { });
        guard.Dispose();

        Assert.False(SingleInstanceGuard.SignalRunningInstance(Folder, TimeSpan.FromMilliseconds(500)));
    }

    [Fact]
    public void StartListening_Null_Throws()
    {
        using var guard = SingleInstanceGuard.TryAcquire(Folder)!;

        Assert.Throws<ArgumentNullException>(() => guard.StartListening(null!));
    }

    [Fact]
    public void GetPipeName_IsStablePerFolderAndDiffersBetweenFolders()
    {
        var name = SingleInstanceGuard.GetPipeName(Folder);

        Assert.Equal(name, SingleInstanceGuard.GetPipeName(Folder));
        Assert.NotEqual(name, SingleInstanceGuard.GetPipeName(_temp.Combine("other")));
    }

    [Fact]
    public void GetPipeName_Unix_IsAShortAbsoluteSocketPath()
    {
        if (OperatingSystem.IsWindows())
            return;

        var name = SingleInstanceGuard.GetPipeName(_temp.Combine(new string('x', 200)));

        Assert.True(Path.IsPathRooted(name));
        Assert.True(name.Length <= 100);
    }
}
