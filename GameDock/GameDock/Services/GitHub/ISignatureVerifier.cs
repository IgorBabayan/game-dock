namespace GameDock.Services.GitHub;

/// <summary>Checks a detached signature of a downloaded file against a trusted public key.</summary>
public interface ISignatureVerifier
{
    /// <summary>
    /// Returns <c>true</c> if <paramref name="signature"/> was made over the SHA-256 digest
    /// <paramref name="sha256"/> with the private key matching this verifier. Never throws for bad input.
    /// </summary>
    /// <remarks>
    /// Takes the digest, not the file: the downloader already hashes the bytes while they arrive, so a large
    /// installer is never read back from disk just to be verified.
    /// </remarks>
    bool VerifySha256(ReadOnlySpan<byte> sha256, ReadOnlySpan<byte> signature);
}
