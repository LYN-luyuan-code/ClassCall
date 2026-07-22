using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClassCall.OfficeServer.Data;
using ClassCall.OfficeServer.Devices;
using ClassCall.OfficeServer.Events;
using ClassCall.OfficeServer.Models;
using ClassCall.OfficeServer.Options;
using ClassCall.OfficeServer.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.FileProviders;
using System.Threading.RateLimiting;

var selectedWebRoot = FindWebRoot();
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    WebRootPath = selectedWebRoot
});
builder.Configuration.AddEnvironmentVariables("CLASSCALL_");
builder.Configuration.AddInMemoryCollection(ParseConvenienceArguments(args));

var startupOptions = builder.Configuration
    .GetSection(OfficeServerOptions.SectionName)
    .Get<OfficeServerOptions>() ?? new OfficeServerOptions();
if (startupOptions.Port is < 1 or > 65535)
{
    throw new InvalidOperationException("OfficeServer:Port 必须在 1 到 65535 之间。");
}

builder.WebHost.ConfigureKestrel(server =>
    server.Listen(startupOptions.ResolveListenAddress(), startupOptions.Port));

builder.Services
    .AddOptions<OfficeServerOptions>()
    .Bind(builder.Configuration.GetSection(OfficeServerOptions.SectionName))
    .Validate(options => options.Port is >= 1 and <= 65535, "端口必须在 1 到 65535 之间。")
    .Validate(options => options.MaxAnnouncementLength is >= 1 and <= 10_000, "正文长度上限无效。")
    .ValidateOnStart();
builder.Services.Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.PropertyNameCaseInsensitive = true;
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
});
builder.Services.AddDistributedMemoryCache();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("announcements", context => RateLimitPartition.GetFixedWindowLimiter(
        GetRemoteAddressKey(context),
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 30,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
});
builder.Services.AddSession(options =>
{
    options.Cookie.Name = "ClassCall.Session";
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.IdleTimeout = TimeSpan.FromHours(8);
});

var dataDirectory = startupOptions.ResolveDataDirectory(builder.Environment.ContentRootPath);
Directory.CreateDirectory(dataDirectory);
var keyDirectory = Path.Combine(dataDirectory, "keys");
Directory.CreateDirectory(keyDirectory);
var dataProtection = builder.Services.AddDataProtection()
    .SetApplicationName("ClassCall.OfficeServer")
    .PersistKeysToFileSystem(new DirectoryInfo(keyDirectory));
if (OperatingSystem.IsWindows())
{
    dataProtection.ProtectKeysWithDpapi();
}

builder.Services.AddSingleton<OfficeStore>();
builder.Services.AddSingleton<DeviceSecretProtector>();
builder.Services.AddSingleton<ServerEventHub>();
builder.Services.AddSingleton<ServerIdentityProvider>();
builder.Services.AddSingleton<NetworkAddressService>();
builder.Services.AddSingleton<OfficeServerOptionsAccessor>();
builder.Services.AddSingleton<ClassroomProtocolClient>();
builder.Services.AddSingleton<DeviceManagementService>();
builder.Services.AddSingleton<AnnouncementDispatchQueue>();
builder.Services.AddSingleton<AnnouncementService>();
builder.Services.AddHostedService<DeviceMonitorService>();
builder.Services.AddHostedService<AnnouncementDispatcherService>();
builder.Services.AddHostedService<BrowserLauncherService>();

var app = builder.Build();
await app.Services.GetRequiredService<OfficeStore>().InitializeAsync();

app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    var exception = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    var (status, error) = exception switch
    {
        AnnouncementValidationException validation =>
            (StatusCodes.Status400BadRequest, new ApiError(validation.Code, validation.Message, validation.Details)),
        ClassroomProtocolException protocol =>
            (StatusCodes.Status502BadGateway, new ApiError(protocol.Code ?? "deviceProtocolError", protocol.Message)),
        BadHttpRequestException badRequest =>
            (badRequest.StatusCode, new ApiError(
                badRequest.StatusCode == StatusCodes.Status413PayloadTooLarge ? "payloadTooLarge" : "badRequest",
                badRequest.StatusCode == StatusCodes.Status413PayloadTooLarge ? "请求体过大。" : badRequest.Message)),
        SocketException or AuthenticationException or IOException =>
            (StatusCodes.Status502BadGateway, new ApiError("deviceConnectionFailed", DeviceManagementService.FriendlyError(exception!))),
        CryptographicException =>
            (StatusCodes.Status409Conflict, new ApiError(
                "deviceSecretUnavailable",
                "无法读取本机保存的设备密钥。可保留记录稍后恢复，或确认后仅删除办公室记录。")),
        SqliteException { SqliteErrorCode: 5 or 6 } =>
            (StatusCodes.Status503ServiceUnavailable, new ApiError("databaseBusy", "数据库正忙，请稍后重试。")),
        SqliteException { SqliteErrorCode: 19 } =>
            (StatusCodes.Status409Conflict, new ApiError("conflict", "数据与现有记录冲突，请检查名称或设备地址。")),
        _ => (StatusCodes.Status500InternalServerError, new ApiError("internalError", "服务器处理请求时发生错误。"))
    };
    context.Response.StatusCode = status;
    await context.Response.WriteAsJsonAsync(error);
}));
app.UseSession();
app.UseRateLimiter();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/healthz", () => Results.Ok(new { status = "ok", checkedAtUtc = DateTimeOffset.UtcNow }));

var api = app.MapGroup("/api");

api.MapGet("/bootstrap", async (
    HttpContext context,
    OfficeStore store,
    ServerIdentityProvider identity,
    NetworkAddressService network,
    OfficeServerOptionsAccessor options,
    CancellationToken cancellationToken) =>
{
    EnsureBrowserSession(context);
    var devices = (await store.GetDevicesAsync(cancellationToken)).Select(device => device.ToPublicDto()).ToArray();
    var senders = await store.GetSendersAsync(cancellationToken: cancellationToken);
    var templates = await store.GetTemplatesAsync(cancellationToken: cancellationToken);
    var serverId = await identity.GetServerIdAsync(cancellationToken);
    return Results.Ok(new BootstrapResponse(
        AdminRequestGuard.IsAllowed(context),
        new
        {
            id = serverId,
            name = identity.ServerName,
            version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0",
            port = options.Value.Port,
            lanUrls = network.GetLanUrls(),
            startedAt = network.StartedAt
        },
        new { id = context.Session.Id, senderId = context.Session.GetString("senderId") },
        senders,
        devices,
        templates));
});

api.MapPost("/session", async (SetSessionRequest request, HttpContext context, OfficeStore store, CancellationToken cancellationToken) =>
{
    EnsureBrowserSession(context);
    if (string.IsNullOrWhiteSpace(request.SenderId))
    {
        context.Session.Remove("senderId");
    }
    else
    {
        var sender = await store.GetSenderAsync(request.SenderId, cancellationToken);
        if (sender is null || !sender.IsEnabled)
        {
            return Results.BadRequest(new ApiError("invalidSender", "选择的发送身份不存在或已停用。"));
        }
        context.Session.SetString("senderId", sender.Id);
    }
    await context.Session.CommitAsync(cancellationToken);
    return Results.Ok(new { sessionId = context.Session.Id, senderId = context.Session.GetString("senderId") });
});

api.MapPost("/announcements", async (
    CreateAnnouncementRequest request,
    HttpContext context,
    AnnouncementService announcements,
    CancellationToken cancellationToken) =>
{
    EnsureBrowserSession(context);
    var result = await announcements.CreateAsync(request, context.Session.Id, cancellationToken);
    return Results.Accepted($"/api/history/{Uri.EscapeDataString(result.EventId)}", new
    {
        result.EventId,
        result.Status,
        result.Message,
        deliveries = result.Targets
    });
})
    .WithMetadata(new RequestSizeLimitAttribute(32 * 1024))
    .RequireRateLimiting("announcements");

api.MapGet("/history", async (int? limit, OfficeStore store, CancellationToken cancellationToken) =>
{
    var items = await store.GetHistoryAsync(limit ?? 100, cancellationToken);
    return Results.Ok(new { items = items.Select(ToHistoryDto).ToArray() });
});

api.MapGet("/history/{eventId}", async (string eventId, OfficeStore store, CancellationToken cancellationToken) =>
{
    var item = await store.GetAnnouncementAsync(eventId, cancellationToken);
    return item is null ? Results.NotFound(new ApiError("notFound", "事件不存在。")) : Results.Ok(ToHistoryDto(item));
});

api.MapGet("/status", (NetworkAddressService network, OfficeServerOptionsAccessor options) => Results.Ok(new
{
    status = "running",
    port = options.Value.Port,
    lanUrls = network.GetLanUrls(),
    startedAt = network.StartedAt
}));

api.MapGet("/events", async (HttpContext context, ServerEventHub eventHub) =>
{
    context.Response.StatusCode = StatusCodes.Status200OK;
    context.Response.ContentType = "text/event-stream";
    context.Response.Headers.CacheControl = "no-cache, no-store";
    context.Response.Headers.Append("X-Accel-Buffering", "no");
    await context.Response.WriteAsync("retry: 3000\nevent: connected\ndata: {}\n\n", context.RequestAborted);
    await context.Response.Body.FlushAsync(context.RequestAborted);
    using var subscription = eventHub.Subscribe();
    try
    {
        await foreach (var item in subscription.Reader.ReadAllAsync(context.RequestAborted))
        {
            var json = JsonSerializer.Serialize(item, ModelJson.Options);
            await context.Response.WriteAsync($"event: {item.Type}\ndata: {json}\n\n", context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
        }
    }
    catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
    {
        // Browser closed the event stream.
    }
});

var admin = api.MapGroup("/admin");
admin.AddEndpointFilter(async (invocationContext, next) =>
{
    if (AdminRequestGuard.GetError(invocationContext.HttpContext) is { } adminError)
    {
        return Results.Json(
            adminError,
            statusCode: StatusCodes.Status403Forbidden);
    }
    return await next(invocationContext);
});

admin.MapGet("/server/status", async (
    OfficeStore store,
    ServerIdentityProvider identity,
    NetworkAddressService network,
    OfficeServerOptionsAccessor options,
    IWebHostEnvironment environment,
    CancellationToken cancellationToken) => Results.Ok(new
{
    status = "running",
    serverId = await identity.GetServerIdAsync(cancellationToken),
    serverName = identity.ServerName,
    listenAddress = options.Value.ListenAddress,
    port = options.Value.Port,
    lanUrls = network.GetLanUrls(),
    startedAt = network.StartedAt,
    databasePath = store.DatabasePath,
    webRootPath = environment.WebRootPath,
    version = Assembly.GetExecutingAssembly().GetName().Version?.ToString()
}));

admin.MapGet("/devices", async (OfficeStore store, CancellationToken cancellationToken) =>
    Results.Ok((await store.GetDevicesAsync(cancellationToken)).Select(ToAdminDeviceDto)));

admin.MapPost("/devices", async (AddDeviceRequest request, OfficeStore store, ServerEventHub events, CancellationToken cancellationToken) =>
{
    var error = ValidateDevice(request.Name, request.Host, request.Port);
    if (error is not null) return error;
    var created = await store.AddDeviceAsync(request with { Name = request.Name.Trim(), Host = request.Host.Trim() }, cancellationToken);
    events.Publish("deviceChanged", created.ToPublicDto());
    return Results.Created($"/api/admin/devices/{created.Id}", ToAdminDeviceDto(created));
});

admin.MapPost("/devices/pair", async (
    QuickPairDeviceRequest request,
    OfficeStore store,
    DeviceManagementService management,
    CancellationToken cancellationToken) =>
{
    var normalizedHost = (request.Host ?? string.Empty).Trim();
    var name = string.IsNullOrWhiteSpace(request.Name)
        ? normalizedHost
        : request.Name.Trim();
    var error = ValidateDevice(name, normalizedHost, request.Port);
    if (error is not null) return error;
    if (!ClassCall.Protocol.Security.PairingProof.IsValidPin(request.Pin))
    {
        return Results.BadRequest(new ApiError("invalidPin", "配对码必须是四位数字。"));
    }
    var device = (await store.GetDevicesAsync(cancellationToken)).FirstOrDefault(
        item => item.Port == request.Port && string.Equals(item.Host, normalizedHost, StringComparison.OrdinalIgnoreCase));
    var createdForAttempt = device is null;
    device ??= await store.AddDeviceAsync(new AddDeviceRequest(name, normalizedHost, request.Port), cancellationToken);
    DeviceRecord paired;
    try
    {
        paired = await management.PairAsync(
            device,
            request.Pin,
            cancellationToken,
            useRemoteDeviceName: string.IsNullOrWhiteSpace(request.Name));
    }
    catch
    {
        if (createdForAttempt)
        {
            await store.DeleteDeviceAsync(device.Id, CancellationToken.None);
        }
        throw;
    }
    if (!string.IsNullOrWhiteSpace(request.Name) && !string.Equals(paired.Name, name, StringComparison.Ordinal))
    {
        paired = (await store.UpdateDeviceAsync(paired.Id, new UpdateDeviceRequest(name, null, null, null), cancellationToken))!;
    }
    return Results.Ok(ToAdminDeviceDto(paired));
});

admin.MapPut("/devices/{id}", async (
    string id,
    UpdateDeviceRequest request,
    OfficeStore store,
    ServerEventHub events,
    CancellationToken cancellationToken) =>
{
    var current = await store.GetDeviceAsync(id, cancellationToken);
    if (current is null) return Results.NotFound(new ApiError("notFound", "设备不存在。"));
    var name = string.IsNullOrWhiteSpace(request.Name) ? current.Name : request.Name.Trim();
    var host = string.IsNullOrWhiteSpace(request.Host) ? current.Host : request.Host.Trim();
    var port = request.Port ?? current.Port;
    var error = ValidateDevice(name, host, port);
    if (error is not null) return error;
    var updated = (await store.UpdateDeviceAsync(id, request, cancellationToken))!;
    events.Publish("deviceChanged", updated.ToPublicDto());
    return Results.Ok(ToAdminDeviceDto(updated));
});

admin.MapDelete("/devices/{id}", async (
    string id,
    bool? force,
    OfficeStore store,
    DeviceManagementService management,
    ServerEventHub events,
    CancellationToken cancellationToken) =>
{
    var device = await store.GetDeviceAsync(id, cancellationToken);
    if (device is null) return Results.NotFound(new ApiError("notFound", "设备不存在。"));
    if (force == true)
    {
        await management.ForgetLocalAsync(device, cancellationToken);
    }
    else
    {
        await management.RevokeAsync(device, cancellationToken);
    }
    await store.DeleteDeviceAsync(id, cancellationToken);
    events.Publish("deviceDeleted", new { id });
    return Results.NoContent();
});

admin.MapPost("/devices/{id}/pair", async (
    string id,
    PairDeviceRequest request,
    OfficeStore store,
    DeviceManagementService management,
    CancellationToken cancellationToken) =>
{
    var device = await store.GetDeviceAsync(id, cancellationToken);
    if (device is null) return Results.NotFound(new ApiError("notFound", "设备不存在。"));
    var paired = await management.PairAsync(device, request.Pin, cancellationToken);
    return Results.Ok(ToAdminDeviceDto(paired));
});

admin.MapPost("/devices/{id}/probe", async (
    string id,
    OfficeStore store,
    DeviceManagementService management,
    CancellationToken cancellationToken) =>
{
    var device = await store.GetDeviceAsync(id, cancellationToken);
    if (device is null) return Results.NotFound(new ApiError("notFound", "设备不存在。"));
    var updated = await management.ProbeAsync(device, cancellationToken);
    return Results.Ok(ToAdminDeviceDto(updated));
});

admin.MapPost("/devices/{id}/revoke", async (
    string id,
    bool? force,
    OfficeStore store,
    DeviceManagementService management,
    CancellationToken cancellationToken) =>
{
    var device = await store.GetDeviceAsync(id, cancellationToken);
    if (device is null) return Results.NotFound(new ApiError("notFound", "设备不存在。"));
    var remotelyRevoked = force != true;
    if (force == true)
    {
        await management.ForgetLocalAsync(device, cancellationToken);
    }
    else
    {
        await management.RevokeAsync(device, cancellationToken);
    }
    return Results.Ok(new { id, revoked = true, remotelyRevoked });
});

admin.MapPost("/devices/{id}/forget-local", async (
    string id,
    OfficeStore store,
    DeviceManagementService management,
    CancellationToken cancellationToken) =>
{
    var device = await store.GetDeviceAsync(id, cancellationToken);
    if (device is null) return Results.NotFound(new ApiError("notFound", "设备不存在。"));
    await management.ForgetLocalAsync(device, cancellationToken);
    return Results.Ok(new { id, forgottenLocally = true, warning = "未联系教室端，教室端可能仍保留原配对。" });
});

admin.MapGet("/senders", async (OfficeStore store, CancellationToken cancellationToken) =>
    Results.Ok(await store.GetSendersAsync(true, cancellationToken)));
admin.MapPost("/senders", async (UpsertSenderRequest request, OfficeStore store, ServerEventHub events, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.DisplayName) || request.DisplayName.Trim().Length > 80)
        return Results.BadRequest(new ApiError("invalidSender", "身份名称长度必须为 1 到 80 个字符。"));
    var sender = await store.UpsertSenderAsync(null, request, cancellationToken);
    events.Publish("senderChanged", sender);
    return Results.Created($"/api/admin/senders/{sender.Id}", sender);
});
admin.MapPut("/senders/{id}", async (string id, UpsertSenderRequest request, OfficeStore store, ServerEventHub events, CancellationToken cancellationToken) =>
{
    if (await store.GetSenderAsync(id, cancellationToken) is null)
        return Results.NotFound(new ApiError("notFound", "发送身份不存在。"));
    if (string.IsNullOrWhiteSpace(request.DisplayName) || request.DisplayName.Trim().Length > 80)
        return Results.BadRequest(new ApiError("invalidSender", "身份名称长度必须为 1 到 80 个字符。"));
    var sender = await store.UpsertSenderAsync(id, request, cancellationToken);
    events.Publish("senderChanged", sender);
    return Results.Ok(sender);
});
admin.MapDelete("/senders/{id}", async (string id, OfficeStore store, ServerEventHub events, CancellationToken cancellationToken) =>
{
    if (!await store.DeleteSenderAsync(id, cancellationToken))
        return Results.NotFound(new ApiError("notFound", "发送身份不存在。"));
    events.Publish("senderDeleted", new { id });
    return Results.NoContent();
});

admin.MapGet("/templates", async (OfficeStore store, CancellationToken cancellationToken) =>
    Results.Ok(await store.GetTemplatesAsync(true, cancellationToken)));
admin.MapPost("/templates", async (UpsertTemplateRequest request, OfficeStore store, ServerEventHub events, CancellationToken cancellationToken) =>
{
    var error = ValidateTemplate(request);
    if (error is not null) return error;
    var template = await store.UpsertTemplateAsync(null, request, cancellationToken);
    events.Publish("templateChanged", template);
    return Results.Created($"/api/admin/templates/{template.Id}", template);
});
admin.MapPut("/templates/{id}", async (string id, UpsertTemplateRequest request, OfficeStore store, ServerEventHub events, CancellationToken cancellationToken) =>
{
    if (await store.GetTemplateAsync(id, cancellationToken) is null)
        return Results.NotFound(new ApiError("notFound", "模板不存在。"));
    var error = ValidateTemplate(request);
    if (error is not null) return error;
    var template = await store.UpsertTemplateAsync(id, request, cancellationToken);
    events.Publish("templateChanged", template);
    return Results.Ok(template);
});
admin.MapDelete("/templates/{id}", async (string id, OfficeStore store, ServerEventHub events, CancellationToken cancellationToken) =>
{
    if (!await store.DeleteTemplateAsync(id, cancellationToken))
        return Results.NotFound(new ApiError("notFound", "模板不存在。"));
    events.Publish("templateDeleted", new { id });
    return Results.NoContent();
});

app.Map("/api/{**path}", () => Results.NotFound(new ApiError("notFound", "API 不存在。")));
app.MapFallbackToFile("index.html");

await app.RunAsync();

static Dictionary<string, string?> ParseConvenienceArguments(string[] arguments)
{
    var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
    for (var index = 0; index < arguments.Length; index++)
    {
        var argument = arguments[index];
        if (argument == "--no-browser")
        {
            values["NoBrowser"] = "true";
            continue;
        }
        if (index + 1 >= arguments.Length) continue;
        switch (argument)
        {
            case "--port": values[$"{OfficeServerOptions.SectionName}:Port"] = arguments[++index]; break;
            case "--listen": values[$"{OfficeServerOptions.SectionName}:ListenAddress"] = arguments[++index]; break;
            case "--data-dir": values[$"{OfficeServerOptions.SectionName}:DataDirectory"] = arguments[++index]; break;
            case "--server-name": values[$"{OfficeServerOptions.SectionName}:ServerName"] = arguments[++index]; break;
        }
    }
    return values;
}

static string? FindWebRoot()
{
    var candidates = new[]
    {
        Path.Combine(AppContext.BaseDirectory, "wwwroot"),
        Path.Combine(Directory.GetCurrentDirectory(), "wwwroot"),
        Path.Combine(Directory.GetCurrentDirectory(), "src", "ClassCall.OfficeWeb", "dist"),
        Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "ClassCall.OfficeWeb", "dist"))
    };
    return candidates.FirstOrDefault(Directory.Exists);
}

static void EnsureBrowserSession(HttpContext context)
{
    if (!context.Session.Keys.Contains("created"))
    {
        context.Session.SetString("created", DateTimeOffset.UtcNow.ToString("O"));
    }
}

static string GetRemoteAddressKey(HttpContext context)
{
    var address = context.Connection.RemoteIpAddress;
    if (address?.IsIPv4MappedToIPv6 == true)
    {
        address = address.MapToIPv4();
    }
    return address?.ToString() ?? "unknown";
}

static IResult? ValidateDevice(string? name, string? host, int port)
{
    if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 80)
        return Results.BadRequest(new ApiError("invalidName", "设备名称长度必须为 1 到 80 个字符。"));
    if (string.IsNullOrWhiteSpace(host) || host.Trim().Length > 255 ||
        host.Contains("://", StringComparison.Ordinal) || host.IndexOfAny(['/', '\\', ' ', '\t', '\r', '\n']) >= 0)
        return Results.BadRequest(new ApiError("invalidHost", "设备地址必须是 IP 或主机名，不能包含协议、路径或空格。"));
    if (port is < 1 or > 65535)
        return Results.BadRequest(new ApiError("invalidPort", "端口必须在 1 到 65535 之间。"));
    return null;
}

static IResult? ValidateTemplate(UpsertTemplateRequest request)
{
    if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 80)
        return Results.BadRequest(new ApiError("invalidTemplateName", "模板名称长度必须为 1 到 80 个字符。"));
    if (string.IsNullOrWhiteSpace(request.Pattern) || request.Pattern.Trim().Length > 2000)
        return Results.BadRequest(new ApiError("invalidTemplatePattern", "模板正文长度必须为 1 到 2000 个字符。"));
    try
    {
        _ = string.IsNullOrWhiteSpace(request.DefaultSeverity)
            ? AnnouncementSeverity.Normal
            : AnnouncementSeverityExtensions.ParseWireValue(request.DefaultSeverity);
    }
    catch (ArgumentException)
    {
        return Results.BadRequest(new ApiError("invalidSeverity", "默认权重无效。"));
    }
    if (request.Variables is { Count: > 32 } || request.Variables?.Any(variable =>
            string.IsNullOrWhiteSpace(variable) || variable.Trim().Length > 80 || variable.Any(char.IsControl)) == true)
    {
        return Results.BadRequest(new ApiError("invalidTemplateVariables", "模板变量最多 32 个，每个变量名长度为 1 到 80 个字符。"));
    }
    if (request.Variables?.Select(variable => variable.Trim()).Distinct(StringComparer.Ordinal).Count() != request.Variables?.Count)
    {
        return Results.BadRequest(new ApiError("duplicateTemplateVariable", "模板变量名不能重复。"));
    }
    return null;
}

static object ToAdminDeviceDto(DeviceRecord device) => new
{
    device.Id,
    device.RemoteDeviceId,
    device.Name,
    device.Host,
    device.Port,
    device.CertificateFingerprint,
    device.IsPaired,
    device.IsOnline,
    device.LastSeenUtc,
    device.LastError,
    device.SortOrder,
    device.CreatedUtc,
    device.UpdatedUtc
};

static object ToHistoryDto(AnnouncementHistoryItem item)
{
    var announcement = item.Announcement;
    string[] failureStates = ["interrupted", "failed", "rejected", "expired", "invalid", "unauthorized"];
    string[] terminalStates = ["completed", .. failureStates];
    var allTerminal = item.Targets.Count > 0 && item.Targets.All(target => terminalStates.Contains(target.Status, StringComparer.Ordinal));
    var aggregate = item.Targets.Count > 0 && item.Targets.All(target => target.Status == "completed") ? "completed"
        : allTerminal && item.Targets.All(target => failureStates.Contains(target.Status, StringComparer.Ordinal)) ? "failed"
        : allTerminal || item.Targets.Any(target => failureStates.Contains(target.Status, StringComparer.Ordinal)) ? "partialFailure"
        : item.Targets.Any(target => target.Status is "maskShown" or "overlayShown") ? "displaying"
        : item.Targets.Any(target => target.Status is "accepted" or "duplicate") ? "accepted"
        : "pending";
    return new
    {
        eventId = announcement.EventId,
        createdAt = announcement.CreatedUtc,
        sentAt = announcement.IssuedAtUtc,
        expiresAt = announcement.ExpiresAtUtc,
        senderId = announcement.SenderId,
        senderName = announcement.SenderDisplayName,
        severity = announcement.Severity.ToWireValue(),
        bodyText = announcement.BodyText,
        templateId = announcement.TemplateId,
        variables = announcement.Variables,
        status = aggregate,
        targets = item.Targets,
        deliveries = item.Targets
    };
}

public sealed class OfficeServerOptionsAccessor(Microsoft.Extensions.Options.IOptions<OfficeServerOptions> options)
{
    public OfficeServerOptions Value => options.Value;
}

public partial class Program;
