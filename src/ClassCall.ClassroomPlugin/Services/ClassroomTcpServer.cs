using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using ClassCall.ClassroomPlugin.Notifications;
using ClassCall.Protocol;
using ClassCall.Protocol.Dtos;
using ClassCall.Protocol.Security;
using ClassCall.Protocol.Transport;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ClassCall.ClassroomPlugin.Services;

public sealed class ClassroomTcpServer : IHostedService
{
    private const int MaximumConcurrentClients = 32;
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan UnauthenticatedIdleTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan AuthenticatedIdleTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ListenRetryDelay = TimeSpan.FromSeconds(15);
    private readonly ConcurrentDictionary<Guid, ClientSession> _sessions = new();
    private readonly SemaphoreSlim _clientSlots = new(MaximumConcurrentClients, MaximumConcurrentClients);
    private readonly object _listenerGate = new();
    private readonly ClassroomSettingsStore _settingsStore;
    private readonly DeviceCertificateService _certificateService;
    private readonly PairingAttemptLimiter _pairingAttemptLimiter;
    private readonly ClassCallNotificationProvider _notificationProvider;
    private readonly ILogger<ClassroomTcpServer> _logger;
    private readonly DateTimeOffset _startedAtUtc = DateTimeOffset.UtcNow;
    private CancellationTokenSource? _stoppingSource;
    private TcpListener? _listener;
    private Task? _acceptTask;
    private string _listenerStatusMessage = "尚未启动";

    public ClassroomTcpServer(
        ClassroomSettingsStore settingsStore,
        DeviceCertificateService certificateService,
        PairingAttemptLimiter pairingAttemptLimiter,
        ClassCallNotificationProvider notificationProvider,
        ILogger<ClassroomTcpServer> logger)
    {
        _settingsStore = settingsStore;
        _certificateService = certificateService;
        _pairingAttemptLimiter = pairingAttemptLimiter;
        _notificationProvider = notificationProvider;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _stoppingSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _notificationProvider.StatusChanged += NotificationProviderOnStatusChanged;
        SetListenerStatus("正在启动监听…");
        // 监听失败（最常见为端口冲突）只影响本插件的网络服务，不能阻止 ClassIsland 启动。
        _acceptTask = RunListenerAsync(_stoppingSource.Token);
        return Task.CompletedTask;
    }

    public event EventHandler? ListenerStatusChanged;

    public string ListenerStatusMessage
    {
        get
        {
            lock (_listenerGate)
            {
                return _listenerStatusMessage;
            }
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _notificationProvider.StatusChanged -= NotificationProviderOnStatusChanged;
        if (_stoppingSource is null)
        {
            return;
        }

        await _stoppingSource.CancelAsync();
        lock (_listenerGate)
        {
            _listener?.Stop();
        }
        foreach (var session in _sessions.Values)
        {
            await session.DisposeAsync();
        }

        if (_acceptTask is not null)
        {
            try
            {
                await _acceptTask.WaitAsync(cancellationToken);
            }
            catch (Exception exception) when (exception is OperationCanceledException or SocketException)
            {
                // 正常停止监听。
            }
        }

        _stoppingSource.Dispose();
        _stoppingSource = null;
        lock (_listenerGate)
        {
            _listener = null;
        }
        SetListenerStatus("已停止");
    }

    private async Task RunListenerAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var port = _settingsStore.GetSnapshot().Port;
            TcpListener? listener = null;
            try
            {
                listener = new TcpListener(IPAddress.Any, port);
                listener.Start();
                lock (_listenerGate)
                {
                    _listener = listener;
                }

                SetListenerStatus($"正在监听 TCP {port}（TLS）");
                _logger.LogInformation("ClassCall 教室端正在 TCP {Port} 端口监听 TLS 连接。", port);
                await AcceptLoopAsync(listener, cancellationToken);
            }
            catch (Exception exception) when (
                cancellationToken.IsCancellationRequested &&
                exception is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                break;
            }
            catch (SocketException exception)
            {
                SetListenerStatus($"端口 {port} 监听失败，15 秒后重试");
                _logger.LogError(exception,
                    "ClassCall 无法监听 TCP {Port}。端口可能已被占用；ClassIsland 将继续运行，插件会在 {DelaySeconds} 秒后重试。",
                    port,
                    ListenRetryDelay.TotalSeconds);
            }
            catch (Exception exception)
            {
                SetListenerStatus($"网络服务启动失败，15 秒后重试：{exception.Message}");
                _logger.LogError(exception,
                    "ClassCall 网络监听发生意外错误；ClassIsland 将继续运行，插件会在 {DelaySeconds} 秒后重试。",
                    ListenRetryDelay.TotalSeconds);
            }
            finally
            {
                listener?.Stop();
                lock (_listenerGate)
                {
                    if (ReferenceEquals(_listener, listener))
                    {
                        _listener = null;
                    }
                }
            }

            try
            {
                await Task.Delay(ListenRetryDelay, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var client = await listener.AcceptTcpClientAsync(cancellationToken);

            try
            {
                await _clientSlots.WaitAsync(cancellationToken);
            }
            catch
            {
                client.Dispose();
                throw;
            }

            _ = HandleClientAndReleaseAsync(client, cancellationToken);
        }
    }

    private async Task HandleClientAndReleaseAsync(TcpClient client, CancellationToken cancellationToken)
    {
        try
        {
            await HandleClientAsync(client, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // 服务器停止、TLS 握手超时或会话空闲超时均会走这里。
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "ClassCall 客户端连接异常关闭。 ");
        }
        finally
        {
            client.Dispose();
            _clientSlots.Release();
        }
    }

    private void SetListenerStatus(string message)
    {
        lock (_listenerGate)
        {
            _listenerStatusMessage = message;
        }

        try
        {
            ListenerStatusChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "ClassCall 监听状态订阅方处理失败。");
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken serverCancellationToken)
    {
        client.NoDelay = true;
        var remoteAddress = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "unknown";
        await using var ssl = new SslStream(client.GetStream(), false);
        using (var handshakeSource = CancellationTokenSource.CreateLinkedTokenSource(serverCancellationToken))
        {
            handshakeSource.CancelAfter(HandshakeTimeout);
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = _certificateService.GetCertificate(),
                ClientCertificateRequired = false,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            }, handshakeSource.Token);
        }

        await using var connection = new LengthPrefixedJsonConnection(ssl, leaveOpen: true);
        var sessionId = Guid.NewGuid();
        var challenge = PairingChallenge.Create();
        var session = new ClientSession(sessionId, remoteAddress, connection);
        _sessions[sessionId] = session;
        try
        {
            await SendHelloAsync(session, challenge, serverCancellationToken);
            while (!serverCancellationToken.IsCancellationRequested)
            {
                using var idleSource = CancellationTokenSource.CreateLinkedTokenSource(serverCancellationToken);
                idleSource.CancelAfter(session.ServerId is null
                    ? UnauthenticatedIdleTimeout
                    : AuthenticatedIdleTimeout);
                ProtocolEnvelope? envelope;
                try
                {
                    envelope = await connection.ReadAsync(idleSource.Token);
                }
                catch (OperationCanceledException) when (!serverCancellationToken.IsCancellationRequested)
                {
                    _logger.LogDebug(
                        "关闭来自 {RemoteAddress} 的 ClassCall {AuthenticationState}空闲连接。",
                        remoteAddress,
                        session.ServerId is null ? "未认证" : "已认证");
                    break;
                }

                if (envelope is null)
                {
                    break;
                }

                if (!await HandleEnvelopeAsync(session, challenge, envelope, serverCancellationToken))
                {
                    if (!session.FailureBudget.CanContinue)
                    {
                        _logger.LogWarning(
                            "关闭来自 {RemoteAddress} 的 ClassCall 连接：本会话已连续发生 {FailureCount} 次认证、配对或协议失败。",
                            remoteAddress,
                            session.FailureBudget.ConsecutiveFailures);
                    }

                    break;
                }
            }
        }
        finally
        {
            _sessions.TryRemove(sessionId, out _);
        }
    }

    private async Task SendHelloAsync(
        ClientSession session,
        PairingChallenge challenge,
        CancellationToken cancellationToken)
    {
        var settings = _settingsStore.GetSnapshot();
        var hello = new DeviceHelloDto(
            settings.DeviceId,
            settings.DeviceName,
            settings.Port,
            _certificateService.GetFingerprint(),
            challenge.Id,
            challenge.Salt,
            challenge.Nonce,
            ProtocolConstants.PairingKeyDerivationIterations);
        await session.SendAsync(ProtocolEnvelope.Create(MessageTypes.Hello, hello), cancellationToken);
    }

    private async Task<bool> HandleEnvelopeAsync(
        ClientSession session,
        PairingChallenge challenge,
        ProtocolEnvelope envelope,
        CancellationToken cancellationToken)
    {
        if (envelope.Version != ProtocolConstants.Version)
        {
            await SendErrorAsync(session, envelope.RequestId, ErrorCodes.UnsupportedVersion,
                $"仅支持协议版本 {ProtocolConstants.Version}。", cancellationToken);
            return false;
        }

        if (string.IsNullOrWhiteSpace(envelope.RequestId) || envelope.RequestId.Length > 128)
        {
            await SendErrorAsync(session, envelope.RequestId, ErrorCodes.InvalidRequest,
                "requestId 不能为空且不能超过 128 个字符。", cancellationToken);
            return RegisterSessionFailure(session);
        }

        try
        {
            switch (envelope.Type)
            {
                case MessageTypes.Pair:
                    return await HandlePairAsync(session, challenge, envelope, cancellationToken);
                case MessageTypes.Revoke:
                    return await HandleRevokeAsync(session, envelope, cancellationToken);
                case MessageTypes.Health:
                    return await HandleHealthAsync(session, envelope, cancellationToken);
                case MessageTypes.Announce:
                    return await HandleAnnouncementAsync(session, envelope, cancellationToken);
                default:
                    await SendErrorAsync(session, envelope.RequestId, ErrorCodes.InvalidRequest,
                        $"不支持消息类型 {envelope.Type}。", cancellationToken);
                    return RegisterSessionFailure(session);
            }
        }
        catch (JsonException exception)
        {
            _logger.LogDebug(exception, "ClassCall 收到格式错误的 {Type} 消息。 ", envelope.Type);
            await SendErrorAsync(session, envelope.RequestId, ErrorCodes.InvalidRequest,
                "payload 格式不正确。", cancellationToken);
            return RegisterSessionFailure(session);
        }
    }

    private async Task<bool> HandlePairAsync(
        ClientSession session,
        PairingChallenge challenge,
        ProtocolEnvelope envelope,
        CancellationToken cancellationToken)
    {
        var settings = _settingsStore.GetSnapshot();
        if (!_pairingAttemptLimiter.TryBegin(out var lockedUntil))
        {
            await session.SendAsync(ProtocolEnvelope.Create(MessageTypes.Pair,
                new PairResponseDto(false, null, settings.DeviceId, settings.DeviceName,
                    ErrorCodes.PairingLocked, "配对尝试过多，请稍后再试。", lockedUntil),
                envelope.RequestId), cancellationToken);
            return session.FailureBudget.RecordFailure();
        }

        var request = envelope.GetPayload<PairRequestDto>();
        if (string.IsNullOrWhiteSpace(request.ServerId) || request.ServerId.Length > 128 ||
            request.ServerId.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(request.ServerName) || request.ServerName.Length > 100 ||
            request.ServerName.Any(char.IsControl))
        {
            return await PairingFailedAsync(session, envelope.RequestId, settings,
                "服务器标识或名称无效。", cancellationToken);
        }

        var valid = PairingProof.Verify(
            request.PinProof,
            settings.PairingPin,
            challenge.Id,
            challenge.Salt,
            challenge.Nonce,
            request.ClientNonce,
            request.ServerId,
            settings.DeviceId,
            _certificateService.GetFingerprint(),
            ProtocolConstants.PairingKeyDerivationIterations);
        if (!valid)
        {
            await Task.Delay(250, cancellationToken);
            return await PairingFailedAsync(session, envelope.RequestId, settings,
                "配对证明无效。", cancellationToken);
        }

        var token = PairingProof.GenerateDeviceToken();
        if (!_settingsStore.TryUpsertPairedServer(
            settings.PairingPin,
            request.ServerId,
            request.ServerName.Trim(),
            PairingProof.HashToken(token)))
        {
            var currentSettings = _settingsStore.GetSnapshot();
            await session.SendAsync(ProtocolEnvelope.Create(MessageTypes.Pair,
                new PairResponseDto(false, null, currentSettings.DeviceId, currentSettings.DeviceName,
                    ErrorCodes.PairingFailed, "配对码刚刚已刷新，请使用新配对码重试。"),
                envelope.RequestId), cancellationToken);
            return session.FailureBudget.RecordFailure();
        }

        _pairingAttemptLimiter.RecordSuccess();
        session.ServerId = request.ServerId;
        session.FailureBudget.RecordSuccess();
        await session.SendAsync(ProtocolEnvelope.Create(MessageTypes.Pair,
            new PairResponseDto(true, token, settings.DeviceId, settings.DeviceName),
            envelope.RequestId), cancellationToken);
        _logger.LogInformation("ClassCall 已与办公室服务器 {ServerName} 配对。 ", request.ServerName);
        return true;
    }

    private async Task<bool> PairingFailedAsync(
        ClientSession session,
        string requestId,
        ClassCall.ClassroomPlugin.Models.ClassroomPluginSettings settings,
        string message,
        CancellationToken cancellationToken)
    {
        var lockedUntil = _pairingAttemptLimiter.RecordFailure();
        await session.SendAsync(ProtocolEnvelope.Create(MessageTypes.Pair,
            new PairResponseDto(false, null, settings.DeviceId, settings.DeviceName,
                lockedUntil is null ? ErrorCodes.PairingFailed : ErrorCodes.PairingLocked,
                message,
                lockedUntil), requestId), cancellationToken);
        return session.FailureBudget.RecordFailure();
    }

    private async Task<bool> HandleRevokeAsync(
        ClientSession session,
        ProtocolEnvelope envelope,
        CancellationToken cancellationToken)
    {
        var request = envelope.GetPayload<RevokeRequestDto>();
        if (!Authenticate(session, request.ServerId, request.Token))
        {
            await SendErrorAsync(session, envelope.RequestId, ErrorCodes.Unauthorized,
                "设备令牌无效或已被撤销。", cancellationToken);
            return session.FailureBudget.CanContinue;
        }

        var removed = _settingsStore.RevokePairedServer(request.ServerId);
        var response = new RevokeResponseDto(
            removed,
            removed ? "教室端授权已撤销。" : "该办公室授权已不存在。");
        await session.SendAsync(
            ProtocolEnvelope.Create(MessageTypes.Revoke, response, envelope.RequestId),
            cancellationToken);

        if (removed)
        {
            foreach (var relatedSession in _sessions.Values.Where(candidate =>
                         string.Equals(candidate.ServerId, request.ServerId, StringComparison.Ordinal)))
            {
                relatedSession.ServerId = null;
            }

            _logger.LogInformation("ClassCall 已按办公室请求撤销服务器 {ServerId} 的授权。", request.ServerId);
        }

        return true;
    }

    private async Task<bool> HandleHealthAsync(
        ClientSession session,
        ProtocolEnvelope envelope,
        CancellationToken cancellationToken)
    {
        var request = envelope.GetPayload<HealthRequestDto>();
        if (!Authenticate(session, request.ServerId, request.Token))
        {
            await SendErrorAsync(session, envelope.RequestId, ErrorCodes.Unauthorized,
                "设备令牌无效或已被撤销。", cancellationToken);
            return session.FailureBudget.CanContinue;
        }

        var settings = _settingsStore.GetSnapshot();
        var version = typeof(ClassroomTcpServer).Assembly.GetName().Version?.ToString() ?? "0.0.0.0";
        var health = new DeviceHealthDto(
            settings.DeviceId,
            settings.DeviceName,
            settings.Port,
            NetworkAddressProvider.GetLocalAddresses(),
            version,
            _startedAtUtc,
            DateTimeOffset.UtcNow,
            _notificationProvider.QueueLength,
            _notificationProvider.IsAnnouncing);
        await session.SendAsync(ProtocolEnvelope.Create(MessageTypes.Health, health, envelope.RequestId),
            cancellationToken);
        return true;
    }

    private async Task<bool> HandleAnnouncementAsync(
        ClientSession session,
        ProtocolEnvelope envelope,
        CancellationToken cancellationToken)
    {
        var request = envelope.GetPayload<AnnouncementRequestDto>();
        AnnouncementAckDto ack;
        if (!Authenticate(session, request.ServerId, request.Token))
        {
            ack = new AnnouncementAckDto(
                request.EventId,
                AnnouncementStates.Unauthorized,
                DateTimeOffset.UtcNow,
                "设备令牌无效或已被撤销。 ");
        }
        else
        {
            ack = _notificationProvider.Enqueue(request.ServerId, request, activateImmediately: false);
        }

        try
        {
            await session.SendAsync(ProtocolEnvelope.Create(MessageTypes.Announce, ack, envelope.RequestId),
                cancellationToken);
        }
        finally
        {
            if (ack.State == AnnouncementStates.Accepted)
            {
                _notificationProvider.Activate(request.ServerId, request.EventId);
            }
        }

        return session.FailureBudget.CanContinue;
    }

    private bool Authenticate(ClientSession session, string serverId, string token)
    {
        if (string.IsNullOrWhiteSpace(serverId) || string.IsNullOrWhiteSpace(token) ||
            !_settingsStore.TryAuthenticate(serverId, token))
        {
            session.ServerId = null;
            session.FailureBudget.RecordFailure();
            return false;
        }

        session.ServerId = serverId;
        session.FailureBudget.RecordSuccess();
        return true;
    }

    private static bool RegisterSessionFailure(ClientSession session)
    {
        return session.FailureBudget.RecordFailure();
    }

    private static Task SendErrorAsync(
        ClientSession session,
        string requestId,
        string code,
        string message,
        CancellationToken cancellationToken) =>
        session.SendAsync(ProtocolEnvelope.Create(
            MessageTypes.Error,
            new ErrorDto(code, message),
            string.IsNullOrWhiteSpace(requestId) ? Guid.NewGuid().ToString("N") : requestId),
            cancellationToken);

    private void NotificationProviderOnStatusChanged(object? sender, AnnouncementStatusChangedEventArgs args)
    {
        _ = BroadcastStatusAsync(args);
    }

    private async Task BroadcastStatusAsync(AnnouncementStatusChangedEventArgs args)
    {
        if (_stoppingSource?.IsCancellationRequested != false)
        {
            return;
        }

        var envelope = ProtocolEnvelope.Create(MessageTypes.EventStatus, args.Status);
        var sessions = _sessions.Values
            .Where(session => string.Equals(session.ServerId, args.ServerId, StringComparison.Ordinal))
            .ToArray();
        foreach (var session in sessions)
        {
            try
            {
                await session.SendAsync(envelope, _stoppingSource.Token);
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException or OperationCanceledException)
            {
                _logger.LogDebug(exception, "发送 ClassCall 事件状态失败。 ");
            }
        }
    }

    private sealed record PairingChallenge(string Id, string Salt, string Nonce)
    {
        public static PairingChallenge Create() => new(
            Guid.NewGuid().ToString("N"),
            Base64Url.Encode(RandomNumberGenerator.GetBytes(16)),
            PairingProof.GenerateNonce());
    }

    private sealed class ClientSession(
        Guid id,
        string remoteAddress,
        LengthPrefixedJsonConnection connection) : IAsyncDisposable
    {
        public Guid Id { get; } = id;

        public string RemoteAddress { get; } = remoteAddress;

        public string? ServerId { get; set; }

        public ConnectionFailureBudget FailureBudget { get; } = new();

        public Task SendAsync(ProtocolEnvelope envelope, CancellationToken cancellationToken) =>
            connection.WriteAsync(envelope, cancellationToken).AsTask();

        public ValueTask DisposeAsync() => connection.DisposeAsync();
    }
}
