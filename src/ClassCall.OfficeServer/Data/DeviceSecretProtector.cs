using Microsoft.AspNetCore.DataProtection;

namespace ClassCall.OfficeServer.Data;

public sealed class DeviceSecretProtector(IDataProtectionProvider provider)
{
    private readonly IDataProtector _protector = provider.CreateProtector("ClassCall.OfficeServer.DeviceAccessToken.v1");

    public string Protect(string accessToken) => _protector.Protect(accessToken);

    public string Unprotect(string protectedAccessToken) => _protector.Unprotect(protectedAccessToken);
}
