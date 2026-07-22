using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using ClassCall.OfficeServer.Models;
using ClassCall.OfficeServer.Options;
using ClassCall.Protocol;
using ClassCall.Protocol.Dtos;
using ClassCall.Protocol.Security;
using ClassCall.Protocol.Transport;
using Microsoft.Extensions.Options;

namespace ClassCall.OfficeServer.Devices;

public sealed record PairingResult(
    string DeviceId,
    string DeviceName,
    string CertificateFingerprint,
    string AccessToken);

public sealed class ClassroomProtocolException(string message, string? code = null, Exception? innerException = null)
    : Exception(message, innerException)
{
    public string? Code { get; } = code;
}

public sealed class ClassroomProtocolClient
{
    private static readonly HashSet<string> TerminalStates = new(StringComparer.Ordinal)
    {
        AnnouncementStates.Completed,
        AnnouncementStates.Interrupted,
        AnnouncementStates.Failed,
        AnnouncementStates.Expired,
        AnnouncementStates.Invalid,
        AnnouncementStates.Unauthorized,
        "rejected"
    };

    private readonly OfficeServerOptions _options;
    private readonly ILogger<ClassroomProtocolClient> _logger;

    public ClassroomProtocolClient(IOptions<OfficeServerOptions> options, ILogger<ClassroomProtocolClient> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public async Task<PairingResult> PairAsync(
        DeviceRecord device,
        string pin,
        string serverId,
        string serverName,
        CancellationToken cancellationToken = default)
    {
        if (!PairingProof.IsValidPin(pin))
        {
            throw new ClassroomProtocolException("配对码必须是四位数字。", "invalidPin");
        }

        await using var session = await ConnectAsync(device, allowUnpinnedCertificate: true, cancellationToken);
        var clientNonce = PairingProof.GenerateNonce();
        string proof;
        try
        {
            proof = PairingProof.Compute(
                pin,
                session.Hello.ChallengeId,
                session.Hello.ChallengeSalt,
                session.Hello.ChallengeNonce,
                clientNonce,
                serverId,
                session.Hello.DeviceId,
                session.ActualFingerprint,
                session.Hello.Pbkdf2Iterations);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException)
        {
            throw new ClassroomProtocolException("教室端返回了无效的配对挑战。", "invalidPairingChallenge", exception);
        }
        var request = new PairRequestDto(serverId, serverName, clientNonce, proof);
        var response = await RequestAsync<PairRequestDto, PairResponseDto>(
            session.Connection, MessageTypes.Pair, request, cancellationToken);

        if (!response.Success || string.IsNullOrWhiteSpace(response.Token))
        {
            var lockText = response.LockedUntilUtc is { } lockedUntil
                ? $"，锁定至 {lockedUntil.ToLocalTime():yyyy-MM-dd HH:mm:ss}"
                : string.Empty;
            throw new ClassroomProtocolException(
                (response.Message ?? "配对失败，请检查配对码。") + lockText,
                response.ErrorCode ?? "pairingFailed");
        }
        if (!string.Equals(response.DeviceId, session.Hello.DeviceId, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(response.DeviceName) || response.DeviceName.Length > 80 ||
            response.Token.Length > 512)
        {
            throw new ClassroomProtocolException("教室端返回的配对身份无效。", "invalidPairingResponse");
        }

        return new PairingResult(
            response.DeviceId,
            response.DeviceName,
            session.ActualFingerprint,
            response.Token);
    }

    public async Task<DeviceHealthDto> ProbeAsync(
        DeviceRecord device,
        string serverId,
        string accessToken,
        CancellationToken cancellationToken = default)
    {
        await using var session = await ConnectAsync(device, allowUnpinnedCertificate: false, cancellationToken);
        ValidatePairedIdentity(device, session);
        return await RequestAsync<HealthRequestDto, DeviceHealthDto>(
            session.Connection,
            MessageTypes.Health,
            new HealthRequestDto(serverId, accessToken),
            cancellationToken);
    }

    public async Task RevokeAsync(
        DeviceRecord device,
        string serverId,
        string accessToken,
        CancellationToken cancellationToken = default)
    {
        await using var session = await ConnectAsync(device, allowUnpinnedCertificate: false, cancellationToken);
        ValidatePairedIdentity(device, session);
        var response = await RequestAsync<RevokeRequestDto, RevokeResponseDto>(
            session.Connection,
            MessageTypes.Revoke,
            new RevokeRequestDto(serverId, accessToken),
            cancellationToken);
        if (!response.Success)
        {
            throw new ClassroomProtocolException(
                string.IsNullOrWhiteSpace(response.Message) ? "教室端未能撤销配对。" : response.Message,
                "revokeFailed");
        }
    }

    public async Task DeliverAsync(
        DeviceRecord device,
        AnnouncementRecord announcement,
        string serverId,
        string accessToken,
        Func<string, string?, DateTimeOffset, CancellationToken, Task> onStatus,
        CancellationToken cancellationToken = default)
    {
        await using var session = await ConnectAsync(device, allowUnpinnedCertificate: false, cancellationToken);
        ValidatePairedIdentity(device, session);

        var requestId = Guid.NewGuid().ToString("N");
        var request = new AnnouncementRequestDto(
            serverId,
            accessToken,
            announcement.EventId,
            announcement.BodyText,
            announcement.SenderDisplayName,
            ToProtocolSeverity(announcement.Severity),
            announcement.IssuedAtUtc,
            announcement.ExpiresAtUtc,
            null);
        await session.Connection.WriteAsync(
            ProtocolEnvelope.Create(MessageTypes.Announce, request, requestId),
            cancellationToken);

        var acknowledged = false;
        using var receiptTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        receiptTimeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(10, _options.TerminalReceiptTimeoutSeconds)));
        while (true)
        {
            ProtocolEnvelope envelope;
            try
            {
                envelope = await ReadRequiredAsync(session.Connection, receiptTimeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                if (acknowledged)
                {
                    _logger.LogWarning("设备 {Device} 已接收事件 {EventId}，但终态回执超时。", device.Name, announcement.EventId);
                    return;
                }
                throw new ClassroomProtocolException("等待教室端接收回执超时。", "receiptTimeout");
            }

            if (envelope.Type == MessageTypes.Error && envelope.RequestId == requestId)
            {
                var error = GetPayload<ErrorDto>(envelope);
                throw new ClassroomProtocolException(error.Message, error.Code);
            }

            if (envelope.Type == MessageTypes.Announce && envelope.RequestId == requestId)
            {
                var ack = GetPayload<AnnouncementAckDto>(envelope);
                if (!string.Equals(ack.EventId, announcement.EventId, StringComparison.Ordinal))
                {
                    throw new ClassroomProtocolException("教室端返回了不匹配的事件编号。", "eventIdMismatch");
                }
                acknowledged = ack.State is AnnouncementStates.Accepted or AnnouncementStates.Duplicate;
                await onStatus(ack.State, ack.Message, ack.OccurredAtUtc, cancellationToken);
                if (!acknowledged || ack.State == AnnouncementStates.Duplicate)
                {
                    return;
                }
                continue;
            }

            if (envelope.Type == MessageTypes.EventStatus)
            {
                var status = GetPayload<AnnouncementEventStatusDto>(envelope);
                if (!string.Equals(status.EventId, announcement.EventId, StringComparison.Ordinal))
                {
                    continue;
                }
                await onStatus(status.State, status.Message, status.OccurredAtUtc, cancellationToken);
                if (TerminalStates.Contains(status.State))
                {
                    return;
                }
            }
        }
    }

    private async Task<DeviceSession> ConnectAsync(
        DeviceRecord device,
        bool allowUnpinnedCertificate,
        CancellationToken cancellationToken)
    {
        using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connectTimeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _options.DeviceConnectTimeoutSeconds)));
        var tcpClient = new TcpClient { NoDelay = true };
        try
        {
            await tcpClient.ConnectAsync(device.Host, device.Port, connectTimeout.Token);
            string? callbackFingerprint = null;
            var ssl = new SslStream(tcpClient.GetStream(), leaveInnerStreamOpen: false);
            var expectedFingerprint = NormalizeFingerprint(device.CertificateFingerprint);
            var sslOptions = new SslClientAuthenticationOptions
            {
                TargetHost = device.Host,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                {
                    if (certificate is null)
                    {
                        return false;
                    }
                    callbackFingerprint = Fingerprint(certificate);
                    return allowUnpinnedCertificate ||
                           string.Equals(callbackFingerprint, expectedFingerprint, StringComparison.Ordinal);
                }
            };
            await ssl.AuthenticateAsClientAsync(sslOptions, connectTimeout.Token);
            var actualFingerprint = callbackFingerprint
                ?? (ssl.RemoteCertificate is { } certificate ? Fingerprint(certificate) : null)
                ?? throw new AuthenticationException("教室端没有提供 TLS 证书。");
            var connection = new LengthPrefixedJsonConnection(ssl);
            var helloEnvelope = await ReadRequiredAsync(connection, connectTimeout.Token);
            if (helloEnvelope.Version != ProtocolConstants.Version || helloEnvelope.Type != MessageTypes.Hello)
            {
                await connection.DisposeAsync();
                throw new ClassroomProtocolException("教室端协议版本不兼容或缺少 hello 消息。", "invalidHello");
            }
            var hello = GetPayload<DeviceHelloDto>(helloEnvelope);
            if (string.IsNullOrWhiteSpace(hello.DeviceId) || hello.DeviceId.Length > 128 ||
                string.IsNullOrWhiteSpace(hello.DeviceName) || hello.DeviceName.Length > 80 ||
                hello.Port is < 1 or > 65_535 ||
                string.IsNullOrWhiteSpace(hello.ChallengeId) || hello.ChallengeId.Length > 128 ||
                string.IsNullOrWhiteSpace(hello.ChallengeSalt) || hello.ChallengeSalt.Length > 256 ||
                string.IsNullOrWhiteSpace(hello.ChallengeNonce) || hello.ChallengeNonce.Length > 256 ||
                hello.Pbkdf2Iterations is < 10_000 or > 1_000_000)
            {
                await connection.DisposeAsync();
                throw new ClassroomProtocolException("教室端 hello 消息字段无效。", "invalidHello");
            }
            if (!string.Equals(NormalizeFingerprint(hello.CertificateFingerprint), actualFingerprint, StringComparison.Ordinal))
            {
                await connection.DisposeAsync();
                throw new ClassroomProtocolException("TLS 证书指纹与教室端声明不一致。", "fingerprintMismatch");
            }
            return new DeviceSession(tcpClient, connection, hello, actualFingerprint);
        }
        catch (ClassroomProtocolException)
        {
            tcpClient.Dispose();
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            tcpClient.Dispose();
            throw;
        }
        catch (OperationCanceledException exception)
        {
            tcpClient.Dispose();
            throw new ClassroomProtocolException("连接教室端超时，请检查 IP、端口和防火墙。", "connectTimeout", exception);
        }
        catch (SocketException exception)
        {
            tcpClient.Dispose();
            throw new ClassroomProtocolException("无法连接教室端，请检查 IP、端口和防火墙。", "connectionFailed", exception);
        }
        catch (AuthenticationException exception)
        {
            tcpClient.Dispose();
            throw new ClassroomProtocolException("教室端 TLS 身份验证失败，请确认设备未被替换。", "tlsAuthenticationFailed", exception);
        }
        catch (IOException exception)
        {
            tcpClient.Dispose();
            throw new ClassroomProtocolException("与教室端的网络连接已中断。", "connectionClosed", exception);
        }
        catch (JsonException exception)
        {
            tcpClient.Dispose();
            throw new ClassroomProtocolException("教室端返回了无法解析的协议数据。", "invalidHello", exception);
        }
    }

    private static void ValidatePairedIdentity(DeviceRecord device, DeviceSession session)
    {
        if (!string.Equals(device.RemoteDeviceId, session.Hello.DeviceId, StringComparison.Ordinal))
        {
            throw new ClassroomProtocolException("当前地址上的教室设备身份与已配对设备不一致。", "deviceIdMismatch");
        }
    }

    private async Task<TResponse> RequestAsync<TRequest, TResponse>(
        LengthPrefixedJsonConnection connection,
        string type,
        TRequest request,
        CancellationToken cancellationToken)
    {
        var requestId = Guid.NewGuid().ToString("N");
        await connection.WriteAsync(ProtocolEnvelope.Create(type, request, requestId), cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _options.DeviceResponseTimeoutSeconds)));
        while (true)
        {
            ProtocolEnvelope envelope;
            try
            {
                envelope = await ReadRequiredAsync(connection, timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new ClassroomProtocolException("等待教室端响应超时。", "responseTimeout");
            }
            if (envelope.RequestId != requestId)
            {
                continue;
            }
            if (envelope.Type == MessageTypes.Error)
            {
                var error = GetPayload<ErrorDto>(envelope);
                throw new ClassroomProtocolException(error.Message, error.Code);
            }
            if (envelope.Type != type)
            {
                throw new ClassroomProtocolException($"教室端返回了意外消息类型 {envelope.Type}。", "unexpectedMessage");
            }
            return GetPayload<TResponse>(envelope);
        }
    }

    private static T GetPayload<T>(ProtocolEnvelope envelope)
    {
        try
        {
            return envelope.GetPayload<T>();
        }
        catch (JsonException exception)
        {
            throw new ClassroomProtocolException("教室端返回了无法解析的协议数据。", "invalidResponse", exception);
        }
    }

    private static async Task<ProtocolEnvelope> ReadRequiredAsync(
        LengthPrefixedJsonConnection connection,
        CancellationToken cancellationToken) =>
        await connection.ReadAsync(cancellationToken)
        ?? throw new EndOfStreamException("教室端已关闭连接。");

    private static CallSeverity ToProtocolSeverity(AnnouncementSeverity severity) => severity switch
    {
        AnnouncementSeverity.Normal => CallSeverity.Normal,
        AnnouncementSeverity.Important => CallSeverity.Important,
        AnnouncementSeverity.Urgent => CallSeverity.Urgent,
        AnnouncementSeverity.Immediate => CallSeverity.Immediate,
        _ => throw new ArgumentOutOfRangeException(nameof(severity), severity, null)
    };

    private static string Fingerprint(X509Certificate certificate) =>
        Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData())).ToLowerInvariant();

    private static string? NormalizeFingerprint(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? null
            : value.Replace(":", string.Empty, StringComparison.Ordinal)
                .Replace("-", string.Empty, StringComparison.Ordinal)
                .Trim()
                .ToLowerInvariant();

    private sealed class DeviceSession(
        TcpClient tcpClient,
        LengthPrefixedJsonConnection connection,
        DeviceHelloDto hello,
        string actualFingerprint) : IAsyncDisposable
    {
        public LengthPrefixedJsonConnection Connection { get; } = connection;
        public DeviceHelloDto Hello { get; } = hello;
        public string ActualFingerprint { get; } = actualFingerprint;

        public async ValueTask DisposeAsync()
        {
            await Connection.DisposeAsync();
            tcpClient.Dispose();
        }
    }
}
