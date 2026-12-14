using System.Text.RegularExpressions;

namespace GameDock.Services.GitHub;

/// <summary>Reads GitHub Releases and downloads their assets.</summary>
public interface IGitHubReleaseClient
{
    /// <summary>
    /// Returns the release marked "Latest" (drafts and pre-releases are ignored), or <c>null</c> when the
    /// repository has no published release yet. Its tag is read without the GitHub API; the API is asked only for a
    /// tag not seen before.
    /// </summary>
    /// <param name="installerPattern">Selects the installer for this platform among the release assets.</param>
    /// <exception cref="GitHubRateLimitException">The anonymous rate limit is used up.</exception>
    Task<ReleaseInfo?> GetLatestReleaseAsync(
        string owner,
        string repository,
        Regex installerPattern,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Downloads <paramref name="asset"/> into <paramref name="folder"/>, verifies its size and SHA-256
    /// and returns the local file path.
    /// </summary>
    Task<string> DownloadAsync(
        ReleaseAsset asset,
        string folder,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken = default) =>
        DownloadAsync(asset, folder, progress, signatureVerifier: null, cancellationToken);

    /// <summary>
    /// Like <see cref="DownloadAsync(ReleaseAsset, string, IProgress{DownloadProgress}?, CancellationToken)"/>; with a
    /// <paramref name="signatureVerifier"/> the asset must also carry a valid detached signature
    /// (<see cref="ReleaseAsset.SignatureUrl"/>).
    /// </summary>
    /// <exception cref="InvalidDataException">The asset is unsigned, or its signature, size or SHA-256 is wrong.</exception>
    Task<string> DownloadAsync(
        ReleaseAsset asset,
        string folder,
        IProgress<DownloadProgress>? progress,
        ISignatureVerifier? signatureVerifier,
        CancellationToken cancellationToken = default);
}
