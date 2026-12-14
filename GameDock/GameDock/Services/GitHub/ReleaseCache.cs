using System.Diagnostics;
using System.Text.Json;

namespace GameDock.Services.GitHub;

/// <summary>The release last read for a repository.</summary>
/// <param name="Tag">Tag <c>/releases/latest</c> pointed to when the release was read.</param>
/// <param name="PatternKey">Installer pattern <see cref="Release"/> was parsed with.</param>
/// <param name="ETag">ETag of the API answer, for a conditional re-read.</param>
/// <param name="PublishedAt">When GitHub published the release.</param>
/// <param name="FetchedAt">When the release was read from the API.</param>
/// <param name="Release">The parsed release, or <c>null</c> (draft, pre-release, unknown tag).</param>
internal sealed record CachedRelease(
    string Tag,
    string PatternKey,
    string? ETag,
    DateTimeOffset? PublishedAt,
    DateTimeOffset FetchedAt,
    ReleaseInfo? Release);

/// <summary>
/// The last release per repository, kept in a small JSON file so a restart does not read every release from the
/// GitHub API again (60 anonymous requests an hour). Without a file (tests) it lives in memory only.
/// </summary>
internal sealed class ReleaseCache(string? path)
{
    private readonly Lock _gate = new();
    private Dictionary<string, CachedRelease>? _entries;

    public CachedRelease? Get(string key)
    {
        lock (_gate)
            return Entries.GetValueOrDefault(key);
    }

    public void Set(string key, CachedRelease release)
    {
        lock (_gate)
        {
            Entries[key] = release;
            Save();
        }
    }

    public void Remove(string key)
    {
        lock (_gate)
        {
            if (Entries.Remove(key))
                Save();
        }
    }

    /// <summary>Read on the first check, so start-up does not pay for it.</summary>
    private Dictionary<string, CachedRelease> Entries => _entries ??= Load();

    private Dictionary<string, CachedRelease> Load()
    {
        if (path is null || !File.Exists(path))
            return new Dictionary<string, CachedRelease>(StringComparer.Ordinal);

        try
        {
            var loaded = JsonSerializer.Deserialize(File.ReadAllBytes(path), GitHubJsonContext.Default.DictionaryStringCachedRelease);
            return new Dictionary<string, CachedRelease>(loaded ?? [], StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Only a cache: the releases are read from GitHub again.
            Debug.WriteLine($"Ignoring the release cache {path}: {ex.Message}");
            return new Dictionary<string, CachedRelease>(StringComparer.Ordinal);
        }
    }

    private void Save()
    {
        if (path is null)
            return;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(_entries!, GitHubJsonContext.Default.DictionaryStringCachedRelease));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Could not save the release cache {path}: {ex.Message}");
        }
    }
}
