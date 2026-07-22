using ClassCall.OfficeServer.Data;
using ClassCall.OfficeServer.Options;
using Microsoft.Extensions.Options;

namespace ClassCall.OfficeServer.Services;

public sealed class ServerIdentityProvider(OfficeStore store, IOptions<OfficeServerOptions> options)
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private string? _serverId;

    public string ServerName => options.Value.ServerName.Trim();

    public async Task<string> GetServerIdAsync(CancellationToken cancellationToken = default)
    {
        if (_serverId is not null)
        {
            return _serverId;
        }
        await _lock.WaitAsync(cancellationToken);
        try
        {
            return _serverId ??= await store.GetOrCreateServerIdAsync(cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }
}
