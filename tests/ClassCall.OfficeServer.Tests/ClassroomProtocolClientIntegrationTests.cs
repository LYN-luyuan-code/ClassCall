using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ClassCall.OfficeServer.Devices;
using ClassCall.OfficeServer.Models;
using ClassCall.OfficeServer.Options;
using ClassCall.Protocol;
using ClassCall.Protocol.Dtos;
using ClassCall.Protocol.Security;
using ClassCall.Protocol.Transport;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClassCall.OfficeServer.Tests;

public sealed class ClassroomProtocolClientIntegrationTests
{
    private const string DeviceId = "classroom-device-01";
    private const string DeviceName = "1班";
    private const string ServerId = "office-server-01";
    private const string ServerName = "教务办公室";
    private const string Pin = "0427";
    private const string AccessToken = "test-device-access-token";

    [Fact]
    public async Task PairProbeAndDeliver_CompleteTheTlsProtocolAndReceiptChain()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var classroom = new MockTlsClassroomServer();
        var client = CreateClient();
        var unpairedDevice = CreateDevice(classroom.Port);

        var pairingServer = classroom.RunConnectionAsync(async (connection, cancellationToken) =>
        {
            var challenge = await SendHelloAsync(classroom, connection, cancellationToken);
            var requestEnvelope = await ReadRequiredAsync(connection, cancellationToken);
            Assert.Equal(ProtocolConstants.Version, requestEnvelope.Version);
            Assert.Equal(MessageTypes.Pair, requestEnvelope.Type);

            var request = requestEnvelope.GetPayload<PairRequestDto>();
            Assert.Equal(ServerId, request.ServerId);
            Assert.Equal(ServerName, request.ServerName);
            Assert.True(PairingProof.Verify(
                request.PinProof,
                Pin,
                challenge.ChallengeId,
                challenge.ChallengeSalt,
                challenge.ChallengeNonce,
                request.ClientNonce,
                request.ServerId,
                DeviceId,
                classroom.Fingerprint,
                challenge.Pbkdf2Iterations));

            await connection.WriteAsync(
                ProtocolEnvelope.Create(
                    MessageTypes.Pair,
                    new PairResponseDto(true, AccessToken, DeviceId, DeviceName),
                    requestEnvelope.RequestId),
                cancellationToken);
        }, timeout.Token);

        var paired = await client.PairAsync(
            unpairedDevice,
            Pin,
            ServerId,
            ServerName,
            timeout.Token);
        await pairingServer;

        Assert.Equal(DeviceId, paired.DeviceId);
        Assert.Equal(DeviceName, paired.DeviceName);
        Assert.Equal(AccessToken, paired.AccessToken);
        Assert.Equal(classroom.Fingerprint, paired.CertificateFingerprint);

        var pairedDevice = unpairedDevice with
        {
            RemoteDeviceId = paired.DeviceId,
            Name = paired.DeviceName,
            CertificateFingerprint = paired.CertificateFingerprint,
            IsPaired = true
        };
        var checkedAt = DateTimeOffset.UtcNow;
        var healthServer = classroom.RunConnectionAsync(async (connection, cancellationToken) =>
        {
            await SendHelloAsync(classroom, connection, cancellationToken);
            var requestEnvelope = await ReadRequiredAsync(connection, cancellationToken);
            Assert.Equal(MessageTypes.Health, requestEnvelope.Type);
            var request = requestEnvelope.GetPayload<HealthRequestDto>();
            Assert.Equal(ServerId, request.ServerId);
            Assert.Equal(AccessToken, request.Token);

            await connection.WriteAsync(
                ProtocolEnvelope.Create(
                    MessageTypes.Health,
                    new DeviceHealthDto(
                        DeviceId,
                        DeviceName,
                        classroom.Port,
                        ["127.0.0.1"],
                        "1.0.0-test",
                        checkedAt.AddMinutes(-1),
                        checkedAt,
                        0,
                        false),
                    requestEnvelope.RequestId),
                cancellationToken);
        }, timeout.Token);

        var health = await client.ProbeAsync(pairedDevice, ServerId, AccessToken, timeout.Token);
        await healthServer;

        Assert.Equal(DeviceId, health.DeviceId);
        Assert.Equal(DeviceName, health.DeviceName);
        Assert.Equal(["127.0.0.1"], health.IpAddresses);
        Assert.Equal("1.0.0-test", health.PluginVersion);

        var now = DateTimeOffset.UtcNow;
        var announcement = new AnnouncementRecord(
            "event-integration-01",
            "sender-01",
            "王老师",
            "请张同学到办公室领取材料",
            AnnouncementSeverity.Urgent,
            "template-01",
            new Dictionary<string, string> { ["学生"] = "张同学" },
            now,
            now.AddMinutes(5),
            "browser-session-01",
            now);
        var observedStatuses = new List<(string State, string? Message)>();
        var announcementServer = classroom.RunConnectionAsync(async (connection, cancellationToken) =>
        {
            await SendHelloAsync(classroom, connection, cancellationToken);
            var requestEnvelope = await ReadRequiredAsync(connection, cancellationToken);
            Assert.Equal(MessageTypes.Announce, requestEnvelope.Type);
            var request = requestEnvelope.GetPayload<AnnouncementRequestDto>();
            Assert.Equal(ServerId, request.ServerId);
            Assert.Equal(AccessToken, request.Token);
            Assert.Equal(announcement.EventId, request.EventId);
            Assert.Equal(announcement.BodyText, request.Body);
            Assert.Equal(announcement.SenderDisplayName, request.SenderName);
            Assert.Equal(CallSeverity.Urgent, request.Severity);
            Assert.Equal(announcement.ExpiresAtUtc, request.ExpiresAtUtc);

            await connection.WriteAsync(
                ProtocolEnvelope.Create(
                    MessageTypes.Announce,
                    new AnnouncementAckDto(request.EventId, AnnouncementStates.Accepted, now, "已进入队列"),
                    requestEnvelope.RequestId),
                cancellationToken);

            // An event from another delivery may share the connection; the client must ignore it.
            await connection.WriteAsync(
                ProtocolEnvelope.Create(
                    MessageTypes.EventStatus,
                    new AnnouncementEventStatusDto("another-event", AnnouncementStates.Completed, now)),
                cancellationToken);

            foreach (var (state, message) in new[]
                     {
                         (AnnouncementStates.MaskShown, "遮罩已显示"),
                         (AnnouncementStates.OverlayShown, "正文已显示"),
                         (AnnouncementStates.Completed, "提醒已完成")
                     })
            {
                await connection.WriteAsync(
                    ProtocolEnvelope.Create(
                        MessageTypes.EventStatus,
                        new AnnouncementEventStatusDto(request.EventId, state, DateTimeOffset.UtcNow, message)),
                    cancellationToken);
            }
        }, timeout.Token);

        await client.DeliverAsync(
            pairedDevice,
            announcement,
            ServerId,
            AccessToken,
            (state, message, _, _) =>
            {
                observedStatuses.Add((state, message));
                return Task.CompletedTask;
            },
            timeout.Token);
        await announcementServer;

        Assert.Equal(
            [
                AnnouncementStates.Accepted,
                AnnouncementStates.MaskShown,
                AnnouncementStates.OverlayShown,
                AnnouncementStates.Completed
            ],
            observedStatuses.Select(status => status.State));
        Assert.Equal("提醒已完成", observedStatuses[^1].Message);
    }

    [Fact]
    public async Task Revoke_SendsThePinnedTokenAndRequiresAPositiveResponse()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var classroom = new MockTlsClassroomServer();
        var client = CreateClient();
        var device = CreateDevice(classroom.Port) with
        {
            RemoteDeviceId = DeviceId,
            CertificateFingerprint = classroom.Fingerprint,
            IsPaired = true
        };

        var serverTask = classroom.RunConnectionAsync(async (connection, cancellationToken) =>
        {
            await SendHelloAsync(classroom, connection, cancellationToken);
            var envelope = await ReadRequiredAsync(connection, cancellationToken);
            Assert.Equal(MessageTypes.Revoke, envelope.Type);
            var request = envelope.GetPayload<RevokeRequestDto>();
            Assert.Equal(ServerId, request.ServerId);
            Assert.Equal(AccessToken, request.Token);
            await connection.WriteAsync(
                ProtocolEnvelope.Create(
                    MessageTypes.Revoke,
                    new RevokeResponseDto(true, "已撤销"),
                    envelope.RequestId),
                cancellationToken);
        }, timeout.Token);

        await client.RevokeAsync(device, ServerId, AccessToken, timeout.Token);
        await serverTask;
    }

    [Fact]
    public async Task Probe_RejectsAClassroomWhoseCertificateDoesNotMatchThePinnedFingerprint()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var classroom = new MockTlsClassroomServer();
        var client = CreateClient();
        var wrongFingerprint = classroom.Fingerprint[..^1]
                               + (classroom.Fingerprint[^1] == '0' ? '1' : '0');
        var device = CreateDevice(classroom.Port) with
        {
            RemoteDeviceId = DeviceId,
            CertificateFingerprint = wrongFingerprint,
            IsPaired = true
        };

        var serverTask = classroom.RunConnectionAsync(async (connection, cancellationToken) =>
        {
            await SendHelloAsync(classroom, connection, cancellationToken);
        }, timeout.Token);

        var tlsException = await Assert.ThrowsAsync<ClassroomProtocolException>(() =>
            client.ProbeAsync(device, ServerId, AccessToken, timeout.Token));
        Assert.Equal("tlsAuthenticationFailed", tlsException.Code);

        // Depending on the TLS implementation, the peer observes either a failed handshake,
        // a failed hello write, or a clean close after the client rejects the certificate.
        try
        {
            await serverTask;
        }
        catch (Exception exception) when (exception is AuthenticationException or IOException)
        {
        }
    }

    [Theory]
    [InlineData("427")]
    [InlineData("04270")]
    [InlineData("12a4")]
    public async Task Pair_RejectsAnythingOtherThanExactlyFourDigitsBeforeConnecting(string invalidPin)
    {
        var client = CreateClient();
        var exception = await Assert.ThrowsAsync<ClassroomProtocolException>(() =>
            client.PairAsync(CreateDevice(1), invalidPin, ServerId, ServerName));

        Assert.Equal("invalidPin", exception.Code);
    }

    private static ClassroomProtocolClient CreateClient() =>
        new(
            Microsoft.Extensions.Options.Options.Create(new OfficeServerOptions
            {
                DeviceConnectTimeoutSeconds = 2,
                DeviceResponseTimeoutSeconds = 2,
                TerminalReceiptTimeoutSeconds = 10
            }),
            NullLogger<ClassroomProtocolClient>.Instance);

    private static DeviceRecord CreateDevice(int port)
    {
        var now = DateTimeOffset.UtcNow;
        return new DeviceRecord(
            "local-device-record",
            null,
            DeviceName,
            IPAddress.Loopback.ToString(),
            port,
            null,
            null,
            false,
            false,
            null,
            null,
            0,
            now,
            now);
    }

    private static async Task<HelloChallenge> SendHelloAsync(
        MockTlsClassroomServer classroom,
        LengthPrefixedJsonConnection connection,
        CancellationToken cancellationToken)
    {
        var challenge = new HelloChallenge(
            Guid.NewGuid().ToString("N"),
            PairingProof.GenerateNonce(),
            PairingProof.GenerateNonce(),
            10_000);
        var hello = new DeviceHelloDto(
            DeviceId,
            DeviceName,
            classroom.Port,
            classroom.Fingerprint,
            challenge.ChallengeId,
            challenge.ChallengeSalt,
            challenge.ChallengeNonce,
            challenge.Pbkdf2Iterations);
        await connection.WriteAsync(
            ProtocolEnvelope.Create(MessageTypes.Hello, hello),
            cancellationToken);
        return challenge;
    }

    private static async Task<ProtocolEnvelope> ReadRequiredAsync(
        LengthPrefixedJsonConnection connection,
        CancellationToken cancellationToken) =>
        await connection.ReadAsync(cancellationToken)
        ?? throw new EndOfStreamException("Office client closed the test connection.");

    private sealed record HelloChallenge(
        string ChallengeId,
        string ChallengeSalt,
        string ChallengeNonce,
        int Pbkdf2Iterations);

    private sealed class MockTlsClassroomServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;

        public MockTlsClassroomServer()
        {
            Certificate = CreateCertificate();
            Fingerprint = Convert.ToHexString(SHA256.HashData(Certificate.RawData)).ToLowerInvariant();
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        }

        public X509Certificate2 Certificate { get; }
        public string Fingerprint { get; }
        public int Port { get; }

        public async Task RunConnectionAsync(
            Func<LengthPrefixedJsonConnection, CancellationToken, Task> handler,
            CancellationToken cancellationToken)
        {
            using var tcpClient = await _listener.AcceptTcpClientAsync(cancellationToken);
            await using var ssl = new SslStream(tcpClient.GetStream(), leaveInnerStreamOpen: false);
            await ssl.AuthenticateAsServerAsync(
                new SslServerAuthenticationOptions
                {
                    ServerCertificate = Certificate,
                    ClientCertificateRequired = false,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                },
                cancellationToken);
            await using var connection = new LengthPrefixedJsonConnection(ssl, leaveOpen: true);
            await handler(connection, cancellationToken);
        }

        public ValueTask DisposeAsync()
        {
            _listener.Stop();
            Certificate.Dispose();
            return ValueTask.CompletedTask;
        }

        private static X509Certificate2 CreateCertificate()
        {
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest(
                "CN=ClassCall Integration Test Classroom",
                rsa,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(
                new X509BasicConstraintsExtension(false, false, 0, false));
            request.CertificateExtensions.Add(
                new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, false));
            request.CertificateExtensions.Add(
                new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
            using var generated = request.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddMinutes(-1),
                DateTimeOffset.UtcNow.AddDays(1));
#pragma warning disable SYSLIB0057 // .NET 8 has no X509CertificateLoader API yet.
            return new X509Certificate2(
                generated.Export(X509ContentType.Pkcs12),
                (string?)null,
                X509KeyStorageFlags.Exportable);
#pragma warning restore SYSLIB0057
        }
    }
}
