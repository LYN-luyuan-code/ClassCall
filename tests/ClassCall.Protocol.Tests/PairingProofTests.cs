using ClassCall.Protocol.Security;

namespace ClassCall.Protocol.Tests;

public sealed class PairingProofTests
{
    [Fact]
    public void Proof_VerifiesOnlyMatchingTranscript()
    {
        const string pin = "0042";
        var salt = Base64Url.Encode(Enumerable.Range(0, 16).Select(value => (byte)value).ToArray());
        var challengeNonce = Base64Url.Encode(Enumerable.Range(16, 24).Select(value => (byte)value).ToArray());
        var clientNonce = Base64Url.Encode(Enumerable.Range(40, 24).Select(value => (byte)value).ToArray());
        const string fingerprint = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        var proof = PairingProof.Compute(pin, "challenge", salt, challengeNonce, clientNonce,
            "office-1", "device-1", fingerprint, 10_000);

        Assert.True(PairingProof.Verify(proof, pin, "challenge", salt, challengeNonce, clientNonce,
            "office-1", "device-1", fingerprint, 10_000));
        Assert.False(PairingProof.Verify(proof, "0043", "challenge", salt, challengeNonce, clientNonce,
            "office-1", "device-1", fingerprint, 10_000));
        Assert.False(PairingProof.Verify(proof, pin, "challenge", salt, challengeNonce, clientNonce,
            "office-2", "device-1", fingerprint, 10_000));
        Assert.False(PairingProof.Verify(proof, pin, "challenge", salt, challengeNonce, clientNonce,
            "office-1", "device-1",
            "1123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", 10_000));
        Assert.True(PairingProof.Verify(proof, pin, "challenge", salt, challengeNonce, clientNonce,
            "office-1", "device-1", fingerprint.ToUpperInvariant(), 10_000));
    }

    [Fact]
    public void GeneratedSecrets_HaveExpectedShape()
    {
        Assert.Matches("^[0-9]{4}$", PairingProof.GeneratePin());
        Assert.True(Base64Url.Decode(PairingProof.GenerateDeviceToken()).Length >= 32);
    }

    [Fact]
    public void TokenHash_UsesConstantTimeCompatibleVerification()
    {
        var token = PairingProof.GenerateDeviceToken();
        var hash = PairingProof.HashToken(token);

        Assert.True(PairingProof.VerifyToken(token, hash));
        Assert.False(PairingProof.VerifyToken(PairingProof.GenerateDeviceToken(), hash));
    }
}
