using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ClassCall.Protocol.Security;
using Microsoft.Extensions.Logging;

namespace ClassCall.ClassroomPlugin.Services;

public sealed class DeviceCertificateService
{
    private readonly ClassroomSettingsStore _settingsStore;
    private readonly ILogger<DeviceCertificateService> _logger;
    private readonly object _gate = new();
    private X509Certificate2? _certificate;

    public DeviceCertificateService(
        ClassroomSettingsStore settingsStore,
        ILogger<DeviceCertificateService> logger)
    {
        _settingsStore = settingsStore;
        _logger = logger;
    }

    public X509Certificate2 GetCertificate()
    {
        lock (_gate)
        {
            _certificate ??= LoadOrCreate();
            return _certificate;
        }
    }

    public string GetFingerprint()
    {
        var raw = GetCertificate().RawData;
        return Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant();
    }

    private X509Certificate2 LoadOrCreate()
    {
        var settings = _settingsStore.GetSnapshot();
        if (File.Exists(_settingsStore.CertificatePath))
        {
            try
            {
                var loaded = new X509Certificate2(
                    _settingsStore.CertificatePath,
                    settings.CertificatePassword,
                    X509KeyStorageFlags.Exportable | X509KeyStorageFlags.PersistKeySet);
                if (loaded.NotAfter.ToUniversalTime() > DateTime.UtcNow.AddDays(30) && loaded.HasPrivateKey)
                {
                    return loaded;
                }

                loaded.Dispose();
            }
            catch (Exception exception) when (exception is CryptographicException or IOException)
            {
                _logger.LogWarning(exception, "读取 ClassCall 设备证书失败，将重新生成。 ");
            }
        }

        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            $"CN=ClassCall-{settings.DeviceId}",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
            true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new("1.3.6.1.5.5.7.3.1") },
            true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));

        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(Dns.GetHostName());
        foreach (var address in NetworkAddressProvider.GetLocalAddresses())
        {
            if (IPAddress.TryParse(address, out var ip))
            {
                san.AddIpAddress(ip);
            }
        }
        request.CertificateExtensions.Add(san.Build());

        using var generated = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddYears(10));
        var exported = generated.Export(X509ContentType.Pkcs12, settings.CertificatePassword);
        File.WriteAllBytes(_settingsStore.CertificatePath, exported);
        _logger.LogInformation("已生成并持久化 ClassCall 设备 TLS 证书。 ");
        return new X509Certificate2(
            exported,
            settings.CertificatePassword,
            X509KeyStorageFlags.Exportable | X509KeyStorageFlags.PersistKeySet);
    }
}
