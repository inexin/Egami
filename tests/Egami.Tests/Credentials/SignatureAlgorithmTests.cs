using System.Security.Cryptography;
using System.Text.Json;

using Egami.ContentCredentials;

namespace Egami.Tests.Credentials;

/// <summary>Egami's own Ed25519 (RFC 8032) and ML-DSA (FIPS 204) verification.</summary>
public class SignatureAlgorithmTests
{
    private static string Folder => Path.Combine(AppContext.BaseDirectory, "images", "c2pa");

    // RFC 8032, 7.1: TEST 1, 2, 3 and SHA(abc).
    [Theory]
    [InlineData(
        "d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a",
        "",
        "e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e065224901555fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b")]
    [InlineData(
        "3d4017c3e843895a92b70aa74d1b7ebc9c982ccf2ec4968cc0cd55f12af4660c",
        "72",
        "92a009a9f0d4cab8720e820b5f642540a2b27b5416503f8fb3762223ebdb69da085ac1e43e15996e458f3613d0f11d8c387b2eaeb4302aeeb00d291612bb0c00")]
    [InlineData(
        "fc51cd8e6218a1a38da47ed00230f0580816ed13ba3303ac5deb911548908025",
        "af82",
        "6291d657deec24024827e69c3abe01a30ce548a284743a445e3680d7db5ac3ac18ff9b538d16f290ae67f760984dc6594a7c15e9716ed28dc027beceea1ec40a")]
    [InlineData(
        "ec172b93ad5e563bf4932c70e1245034c35467ef2efd4d64ebf819683467e2bf",
        "ddaf35a193617abacc417349ae20413112e6fa4e89a97ea20a9eeee64b55d39a2192992a274fc1a836ba3c23a3feebbd454d4423643ce80e2a9ac94fa54ca49f",
        "dc2a4459e7369633a52b1bf277839a00201009a3efbf3ecb69bea2186c26b58909351fc9ac90b3ecfdfbc7c66431e0303dca179c138ac17ad9bef1177331a704")]
    public void Ed25519VerifiesTheRfcVectorsAndNothingChanged(string key, string message, string signature)
    {
        byte[] publicKey = Convert.FromHexString(key);
        byte[] text = Convert.FromHexString(message);
        byte[] signed = Convert.FromHexString(signature);
        Assert.True(Ed25519Verifier.Verify(publicKey, text, signed));
        Assert.False(Ed25519Verifier.Verify(publicKey, [.. text, 0], signed));
        foreach (int at in new[] { 0, 31, 32, 63 })
        {
            byte[] changed = [.. signed];
            changed[at] ^= 1;
            Assert.False(Ed25519Verifier.Verify(publicKey, text, changed));
        }

        byte[] other = [.. publicKey];
        other[0] ^= 1;
        Assert.False(Ed25519Verifier.Verify(other, text, signed));
        Assert.False(Ed25519Verifier.Verify(publicKey, text, signed.AsSpan(0, 63)));
    }

    // RFC 8032, 5.1.7: S must be below the order of the base point.
    [Fact]
    public void Ed25519RefusesAnSOfTheOrderOrMore()
    {
        byte[] publicKey = Convert.FromHexString("d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a");
        byte[] signed = Convert.FromHexString(
            "e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e065224901555fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b");
        System.Numerics.BigInteger order = (System.Numerics.BigInteger.One << 252)
            + System.Numerics.BigInteger.Parse("27742317777372353535851937790883648493", System.Globalization.CultureInfo.InvariantCulture);
        System.Numerics.BigInteger s = new System.Numerics.BigInteger(signed.AsSpan(32), isUnsigned: true) + order;
        s.TryWriteBytes(signed.AsSpan(32), out _, isUnsigned: true);
        Assert.False(Ed25519Verifier.Verify(publicKey, [], signed));
    }

    // The example certificates of RFC 9881, appendix C: self-signed, so each is a signature made elsewhere.
    [Theory]
    [InlineData(44)]
    [InlineData(65)]
    [InlineData(87)]
    public void MlDsaVerifiesTheRfcCertificates(int parameterSet)
    {
        Certificate certificate = Certificate.TryRead(File.ReadAllBytes(Path.Combine(Folder, $"ml-dsa-{parameterSet}.der")))!;
        byte[] signed = certificate.ToBeSigned.ToArray();
        Assert.True(SignatureAlgorithms.Verify(certificate, certificate.SignatureAlgorithm, signed, certificate.Signature.Span));
        foreach (int at in new[] { 0, signed.Length / 2, signed.Length - 1 })
        {
            signed[at] ^= 1;
            Assert.False(SignatureAlgorithms.Verify(certificate, certificate.SignatureAlgorithm, signed, certificate.Signature.Span));
            signed[at] ^= 1;
        }

        byte[] signature = certificate.Signature.ToArray();
        foreach (int at in new[] { 0, 100, signature.Length - 1 })
        {
            signature[at] ^= 1;
            Assert.False(SignatureAlgorithms.Verify(certificate, certificate.SignatureAlgorithm, signed, signature));
            signature[at] ^= 1;
        }
    }

#pragma warning disable SYSLIB5006 // .NET's ML-DSA, where the operating system has it, is only the signer to check against.
    [Theory]
    [InlineData(44)]
    [InlineData(65)]
    [InlineData(87)]
    public void MlDsaAgreesWithTheOperatingSystem(int parameterSet)
    {
        Assert.SkipUnless(MLDsa.IsSupported, "The operating system has no ML-DSA.");

        MLDsaAlgorithm algorithm = parameterSet == 44 ? MLDsaAlgorithm.MLDsa44
            : parameterSet == 65 ? MLDsaAlgorithm.MLDsa65 : MLDsaAlgorithm.MLDsa87;
        Random random = new(204);
        for (int i = 0; i < 20; i++)
        {
            using MLDsa key = MLDsa.GenerateKey(algorithm);
            byte[] message = new byte[random.Next(0, 600)];
            random.NextBytes(message);
            byte[] publicKey = key.ExportMLDsaPublicKey();
            byte[] signature = key.SignData(message);
            Assert.True(MlDsaVerifier.Verify(parameterSet, publicKey, message, signature));
            signature[random.Next(signature.Length)] ^= (byte)(1 << random.Next(8));
            Assert.Equal(key.VerifyData(message, signature), MlDsaVerifier.Verify(parameterSet, publicKey, message, signature));
        }
    }
#pragma warning restore SYSLIB5006

    // NIST's ACVP signature verification vectors (usnistgov/ACVP-Server, ML-DSA-sigVer-FIPS204): prompt.json and
    // expectedResults.json in the folder EGAMI_ACVP_MLDSA names. They are not in the repository; without them the test is skipped.
    [Fact]
    public void MlDsaAgreesWithTheAcvpVectors()
    {
        string folder = Environment.GetEnvironmentVariable("EGAMI_ACVP_MLDSA") is { Length: > 0 } named
            ? named
            : @"C:\Source\Repos\specs\c2pa\ml-dsa-sigver";
        string prompt = Path.Combine(folder, "prompt.json");
        string expected = Path.Combine(folder, "expectedResults.json");
        Assert.SkipUnless(File.Exists(prompt) && File.Exists(expected), "The ACVP ML-DSA vectors are not on this machine.");
        using JsonDocument cases = JsonDocument.Parse(File.ReadAllBytes(prompt));
        using JsonDocument answers = JsonDocument.Parse(File.ReadAllBytes(expected));
        Dictionary<int, bool> passes = answers.RootElement.GetProperty("testGroups").EnumerateArray()
            .SelectMany(g => g.GetProperty("tests").EnumerateArray())
            .ToDictionary(t => t.GetProperty("tcId").GetInt32(), t => t.GetProperty("testPassed").GetBoolean());
        int run = 0;
        foreach (JsonElement group in cases.RootElement.GetProperty("testGroups").EnumerateArray())
        {
            int parameterSet = int.Parse(group.GetProperty("parameterSet").GetString()![^2..], System.Globalization.CultureInfo.InvariantCulture);
            bool external = group.GetProperty("signatureInterface").GetString() == "external";

            // C2PA and X.509 use pure ML-DSA on a whole message, so pre-hashed and external-mu groups do not apply.
            if ((external && group.GetProperty("preHash").GetString() != "pure")
                || (group.TryGetProperty("externalMu", out JsonElement mu) && mu.ValueKind == JsonValueKind.True))
            {
                continue;
            }

            foreach (JsonElement test in group.GetProperty("tests").EnumerateArray())
            {
                byte[] context = external ? Convert.FromHexString(test.GetProperty("context").GetString()!) : [];
                byte[] prefix = external ? [0, (byte)context.Length, .. context] : [];
                bool verified = MlDsaVerifier.VerifyInternal(
                    parameterSet,
                    Convert.FromHexString(test.GetProperty("pk").GetString()!),
                    prefix,
                    Convert.FromHexString(test.GetProperty("message").GetString()!),
                    Convert.FromHexString(test.GetProperty("signature").GetString()!));
                int id = test.GetProperty("tcId").GetInt32();
                Assert.True(passes[id] == verified, $"tcId {id}");
                run++;
            }
        }

        Assert.True(run >= 45, $"Only {run} vectors applied.");
    }
}

