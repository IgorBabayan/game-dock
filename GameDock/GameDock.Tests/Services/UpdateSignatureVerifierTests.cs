using System.Security.Cryptography;
using System.Text;
using GameDock.Services.Updates;

namespace GameDock.Tests.Services;

public class UpdateSignatureVerifierTests
{
    // ===== Vectors made with openssl, exactly like packaging/update-signing.sh signs release assets =====
    //   printf 'App Launcher signed update' > data.bin
    //   openssl dgst -sha256 -sign <key> -out sig.bin data.bin && openssl base64 -A -in sig.bin

    private static readonly byte[] SignedData = Encoding.ASCII.GetBytes("App Launcher signed update");

    /// <summary>Same key as Support/update-test-public-key.pem (embedded into this test assembly).</summary>
    private const string EcPublicKey = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEpyLvTgGe5escnriImz0+iwDXx2M3
        AbG9WnG9qlnZkQ1m9JISWMFzZ3j8FPTrJk5Ix6pduPePKj1gepsExhA0sQ==
        -----END PUBLIC KEY-----
        """;

    private const string EcSignature =
        "MEYCIQDAVuvt2TC2mHW/aQil1DSVVeY7+eXfOxeR48jGg5124QIhAJRrZR9DXInrg33QhRJVF+mVWeX+HKgQqHFRNpnLP5JQ";

    private const string RsaPublicKey = """
        -----BEGIN PUBLIC KEY-----
        MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEAmbNUEjG9zYWDiIaJT7As
        zsB1FCP+JVqCgXdcm6k3PcwtMjVqa52udOCdU4e9T2RaDgOB/6OqDsP4MV6WaJdw
        qntgsFZBFOnLBRFY9XBnvl90algWb1aYYvN9uVPkIAsHMDIovRJ7634Qs8OmbkVL
        SXENeyuP2iXCqaklWjD5dZQpkIb0BeGelmIZoeuBg1vfyMnT0P0vHwEl3cmvLp0P
        Rp4DQjXw/CYfYQzMfoMKid8AlrY+5YI6d/8b1ebxwHZJ2R0AmdMQ1FS/vNFpQhW+
        KOP7+34wNrfiibZzTRjSwigGKA2DHTMeMVEf/HXX6HG84OLzEjkWSLWJiW6eDo0q
        8QIDAQAB
        -----END PUBLIC KEY-----
        """;

    private const string RsaSignature =
        "Fa6SDJJSlDmZe7XqdooWn3w29gkPcuPyUQ5Pw1tnxlzIr/snBNncbemuQMxV5zobi+Qsn1a7WXtwlKEOZYOkPcfGoX8TxghqEntjQa/5tl/D2/gXgkKDMURo1/X93zCtthnLfhcuiF1fZKjFgnyQLR3wxNcYls/dohc2TdJ8tJtZACOqcNPOJbtytBLiTk7PJ2lbh2y7SUpi9Uq2Z2Vs/seZad861H8twKzzlZ4Q8+GiJJeTye2uQk/kpj+p+CpYYAYN/x7WHQvPGw9g4FCz4d8UBjqIRIjOZzuUaVBNoIEkSM2vSH2r7K5DD9z8EltwLVtieG/DCQiZ9exiWmfr8w==";

    private const string Rsa1024PublicKey = """
        -----BEGIN PUBLIC KEY-----
        MIGfMA0GCSqGSIb3DQEBAQUAA4GNADCBiQKBgQC6+vlPoBZsRx+p956qirsKpDwX
        9eRu21zSEHzl346M6u4gDVjVQYU+UyLkr1C1Y/zNt20x/wimw4XUkvep9qityL+a
        ofIeSUJX1Pkfw4bQ+O8TTY3fQvb8Mon7ymY2+p9hZkT0M9tJbAuMBrEaEGmnBRKm
        NQA8ilMmxW78mo5TVQIDAQAB
        -----END PUBLIC KEY-----
        """;

    private const string Ed25519PublicKey = """
        -----BEGIN PUBLIC KEY-----
        MCowBQYDK2VwAyEAPAYiW/81gTsg19VqEsyx3HR2X1rZqhSz2kaOE5imr30=
        -----END PUBLIC KEY-----
        """;

    private static byte[] Digest => SHA256.HashData(SignedData);

    private static byte[] Tampered(byte[] bytes, int index = 0)
    {
        var copy = (byte[])bytes.Clone();
        copy[index] ^= 0x01;
        return copy;
    }

    // ===== Verification =====

    [Theory]
    [InlineData(EcPublicKey, EcSignature, "ECDSA")]
    [InlineData(RsaPublicKey, RsaSignature, "RSA")]
    public void OpenSslSignature_Verifies(string publicKey, string signature, string algorithm)
    {
        using var verifier = UpdateSignatureVerifier.FromPem(publicKey);

        Assert.Equal(algorithm, verifier.Algorithm);
        Assert.True(verifier.VerifySha256(Digest, Convert.FromBase64String(signature)));
    }

    [Theory]
    [InlineData(EcPublicKey, EcSignature)]
    [InlineData(RsaPublicKey, RsaSignature)]
    public void TamperedFile_IsRejected(string publicKey, string signature)
    {
        using var verifier = UpdateSignatureVerifier.FromPem(publicKey);

        Assert.False(verifier.VerifySha256(Tampered(Digest), Convert.FromBase64String(signature)));
    }

    [Theory]
    [InlineData(EcPublicKey, EcSignature)]
    [InlineData(RsaPublicKey, RsaSignature)]
    public void TamperedSignature_IsRejected(string publicKey, string signature)
    {
        using var verifier = UpdateSignatureVerifier.FromPem(publicKey);
        var bytes = Convert.FromBase64String(signature);

        Assert.False(verifier.VerifySha256(Digest, Tampered(bytes, bytes.Length - 1)));
    }

    [Fact]
    public void SignatureFromAnotherKey_IsRejected()
    {
        using var verifier = UpdateSignatureVerifier.FromPem(EcPublicKey);
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var signature = otherKey.SignHash(Digest, DSASignatureFormat.Rfc3279DerSequence);

        Assert.False(verifier.VerifySha256(Digest, signature));
    }

    [Fact]
    public void SignatureOfOtherAlgorithm_IsRejected()
    {
        // An RSA signature checked against the ECDSA key (and vice versa) is just malformed input.
        using var ecdsa = UpdateSignatureVerifier.FromPem(EcPublicKey);
        using var rsa = UpdateSignatureVerifier.FromPem(RsaPublicKey);

        Assert.False(ecdsa.VerifySha256(Digest, Convert.FromBase64String(RsaSignature)));
        Assert.False(rsa.VerifySha256(Digest, Convert.FromBase64String(EcSignature)));
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 1, 2, 3 })]
    public void MalformedSignature_ReturnsFalseWithoutThrowing(byte[] signature)
    {
        using var verifier = UpdateSignatureVerifier.FromPem(EcPublicKey);

        Assert.False(verifier.VerifySha256(Digest, signature));
    }

    [Fact]
    public void DigestOfWrongLength_IsRejected()
    {
        using var verifier = UpdateSignatureVerifier.FromPem(EcPublicKey);

        Assert.False(verifier.VerifySha256(Digest.AsSpan(0, 20), Convert.FromBase64String(EcSignature)));
    }

    [Theory]
    [InlineData(384)]
    [InlineData(521)]
    public void OtherEcCurves_AreSupported(int bits)
    {
        using var key = ECDsa.Create(bits == 384 ? ECCurve.NamedCurves.nistP384 : ECCurve.NamedCurves.nistP521);
        using var verifier = UpdateSignatureVerifier.FromPem(key.ExportSubjectPublicKeyInfoPem());

        var signature = key.SignHash(Digest, DSASignatureFormat.Rfc3279DerSequence);

        Assert.True(verifier.VerifySha256(Digest, signature));
    }

    // ===== Key parsing =====

    [Fact]
    public void PrivateKey_IsRefused()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        var ex = Assert.Throws<InvalidDataException>(() => UpdateSignatureVerifier.FromPem(key.ExportPkcs8PrivateKeyPem()));
        Assert.Contains("PUBLIC KEY", ex.Message);
    }

    [Fact]
    public void WeakRsaKey_IsRefused()
    {
        var ex = Assert.Throws<InvalidDataException>(() => UpdateSignatureVerifier.FromPem(Rsa1024PublicKey));
        Assert.Contains("2048", ex.Message);
    }

    [Fact]
    public void Ed25519Key_IsRefused()
    {
        Assert.Throws<InvalidDataException>(() => UpdateSignatureVerifier.FromPem(Ed25519PublicKey));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a key")]
    [InlineData("-----BEGIN PUBLIC KEY-----\nAAAA\n-----END PUBLIC KEY-----")]
    public void InvalidPem_IsRefused(string pem)
    {
        Assert.Throws<InvalidDataException>(() => UpdateSignatureVerifier.FromPem(pem));
    }

    [Fact]
    public void FromPem_Null_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => UpdateSignatureVerifier.FromPem(null!));
    }

    // ===== Embedded key =====

    [Fact]
    public void LoadEmbedded_ReadsTheKeyResource()
    {
        // GameDock.Tests.csproj embeds Support/update-test-public-key.pem under the app's resource name.
        using var verifier = UpdateSignatureVerifier.LoadEmbedded(typeof(UpdateSignatureVerifierTests).Assembly);

        Assert.NotNull(verifier);
        Assert.True(verifier.VerifySha256(Digest, Convert.FromBase64String(EcSignature)));
    }

    [Fact]
    public void LoadEmbedded_AssemblyWithoutKey_ReturnsNull()
    {
        Assert.Null(UpdateSignatureVerifier.LoadEmbedded(typeof(object).Assembly));
    }

    [Fact]
    public void LoadEmbedded_Null_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => UpdateSignatureVerifier.LoadEmbedded(null!));
    }
}
