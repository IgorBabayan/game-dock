using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using GameDock.Services.GitHub;

namespace GameDock.Services.Updates;

/// <summary>
/// Verifies the <c>&lt;asset&gt;.sig</c> files that <c>.github/workflows/release-installer.yml</c> publishes next to
/// every release asset (<c>openssl dgst -sha256 -sign</c>, base64-encoded) with the public key built into the app.
/// Supports ECDSA (P-256 / P-384 / P-521, DER signatures) and RSA (2048 bit or more, PKCS#1 v1.5).
/// </summary>
public sealed class UpdateSignatureVerifier : ISignatureVerifier, IDisposable
{
    /// <summary>
    /// Name of the embedded public key. CI embeds it with <c>-p:UpdatePublicKeyFile=&lt;pem&gt;</c> (see GameDock.csproj);
    /// local builds have none and skip signature checks.
    /// </summary>
    public const string ResourceName = "GameDock.UpdatePublicKey.pem";

    private const int MinRsaKeySize = 2048;
    private const string PublicKeyLabel = "PUBLIC KEY";

    private readonly ECDsa? _ecdsa;
    private readonly RSA? _rsa;

    private UpdateSignatureVerifier(ECDsa? ecdsa, RSA? rsa)
    {
        _ecdsa = ecdsa;
        _rsa = rsa;
    }

    /// <summary>"ECDSA" or "RSA".</summary>
    public string Algorithm => _ecdsa is not null ? "ECDSA" : "RSA";

    /// <summary>Creates a verifier from a PEM <c>-----BEGIN PUBLIC KEY-----</c> (SubjectPublicKeyInfo) block.</summary>
    /// <exception cref="InvalidDataException">The text holds no usable public key.</exception>
    public static UpdateSignatureVerifier FromPem(string pem)
    {
        ArgumentNullException.ThrowIfNull(pem);

        if (!PemEncoding.TryFind(pem, out var fields))
            throw new InvalidDataException("The update public key is not in PEM format.");

        // Never accept a private key here: it would mean the signing key was shipped inside the app.
        if (!pem.AsSpan()[fields.Label].SequenceEqual(PublicKeyLabel))
            throw new InvalidDataException($"The update public key must be a \"{PublicKeyLabel}\" PEM block.");

        try
        {
            var der = Convert.FromBase64String(pem[fields.Base64Data]);
            var key = PublicKey.CreateFromSubjectPublicKeyInfo(der, out _);

            var ecdsa = key.GetECDsaPublicKey();
            if (ecdsa is not null)
                return new UpdateSignatureVerifier(ecdsa, null);

            var rsa = key.GetRSAPublicKey();
            if (rsa is null)
                throw new InvalidDataException("Unsupported update public key: use an ECDSA or RSA key.");

            if (rsa.KeySize < MinRsaKeySize)
            {
                rsa.Dispose();
                throw new InvalidDataException($"The RSA update public key must have at least {MinRsaKeySize} bits.");
            }

            return new UpdateSignatureVerifier(null, rsa);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            throw new InvalidDataException("The update public key is invalid.", ex);
        }
    }

    /// <summary>The key built into App Launcher, or <c>null</c> for a build without one (local / development).</summary>
    /// <exception cref="InvalidDataException">The embedded key is invalid.</exception>
    public static UpdateSignatureVerifier? LoadEmbedded() => LoadEmbedded(typeof(UpdateSignatureVerifier).Assembly);

    /// <summary>Tests: reads <see cref="ResourceName"/> from <paramref name="assembly"/>.</summary>
    internal static UpdateSignatureVerifier? LoadEmbedded(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        using var stream = assembly.GetManifestResourceStream(ResourceName);
        if (stream is null)
            return null;

        using var reader = new StreamReader(stream);
        return FromPem(reader.ReadToEnd());
    }

    public bool VerifySha256(ReadOnlySpan<byte> sha256, ReadOnlySpan<byte> signature)
    {
        if (sha256.Length != SHA256.HashSizeInBytes || signature.IsEmpty)
            return false;

        try
        {
            return _ecdsa is not null
                // openssl writes ECDSA signatures as an ASN.1 DER sequence.
                ? _ecdsa.VerifyHash(sha256, signature, DSASignatureFormat.Rfc3279DerSequence)
                : _rsa!.VerifyHash(sha256, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch (CryptographicException)
        {
            // Malformed signature bytes.
            return false;
        }
    }

    public void Dispose()
    {
        _ecdsa?.Dispose();
        _rsa?.Dispose();
    }
}
