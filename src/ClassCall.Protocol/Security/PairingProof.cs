using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ClassCall.Protocol.Security;

public static partial class PairingProof
{
    public static bool IsValidPin(string? pin) =>
        pin is not null && FourDigitPinRegex().IsMatch(pin);

    public static string GeneratePin() =>
        RandomNumberGenerator.GetInt32(0, 10_000).ToString("D4");

    public static string GenerateNonce(int byteCount = 24)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(byteCount, 16);
        return Base64Url.Encode(RandomNumberGenerator.GetBytes(byteCount));
    }

    public static string GenerateDeviceToken() =>
        Base64Url.Encode(RandomNumberGenerator.GetBytes(ProtocolConstants.DeviceTokenBytes));

    public static string Compute(
        string pin,
        string challengeId,
        string challengeSalt,
        string challengeNonce,
        string clientNonce,
        string serverId,
        string deviceId,
        string certificateFingerprint,
        int iterations = ProtocolConstants.PairingKeyDerivationIterations)
    {
        if (!IsValidPin(pin))
        {
            throw new ArgumentException("配对码必须是四位数字。", nameof(pin));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(iterations, 10_000);
        var salt = Base64Url.Decode(challengeSalt);
        _ = Base64Url.Decode(challengeNonce);
        _ = Base64Url.Decode(clientNonce);
        var normalizedFingerprint = NormalizeCertificateFingerprint(certificateFingerprint);

        var key = Rfc2898DeriveBytes.Pbkdf2(
            pin,
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            32);
        try
        {
            var canonical = string.Join('\n',
                challengeId,
                challengeNonce,
                clientNonce,
                serverId,
                deviceId,
                normalizedFingerprint);
            var proof = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(canonical));
            return Base64Url.Encode(proof);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static bool Verify(
        string suppliedProof,
        string pin,
        string challengeId,
        string challengeSalt,
        string challengeNonce,
        string clientNonce,
        string serverId,
        string deviceId,
        string certificateFingerprint,
        int iterations = ProtocolConstants.PairingKeyDerivationIterations)
    {
        try
        {
            var expected = Base64Url.Decode(Compute(pin, challengeId, challengeSalt, challengeNonce,
                clientNonce, serverId, deviceId, certificateFingerprint, iterations));
            var supplied = Base64Url.Decode(suppliedProof);
            return expected.Length == supplied.Length &&
                   CryptographicOperations.FixedTimeEquals(expected, supplied);
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException)
        {
            return false;
        }
    }

    public static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    public static bool VerifyToken(string token, string expectedHash)
    {
        try
        {
            var actual = Convert.FromHexString(HashToken(token));
            var expected = Convert.FromHexString(expectedHash);
            return actual.Length == expected.Length &&
                   CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string NormalizeCertificateFingerprint(string certificateFingerprint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(certificateFingerprint);
        var normalized = certificateFingerprint.Trim().ToLowerInvariant();
        if (normalized.Length != 64 || !normalized.All(Uri.IsHexDigit))
        {
            throw new ArgumentException("证书指纹必须是 64 位 SHA-256 十六进制字符串。", nameof(certificateFingerprint));
        }

        return normalized;
    }

    [GeneratedRegex("^[0-9]{4}$", RegexOptions.CultureInvariant)]
    private static partial Regex FourDigitPinRegex();
}
