# ClassCall Office Server

ClassCall Office Server is a self-contained .NET 8 application for a Windows office host. It provides a responsive LAN WebUI and connects directly to each classroom's ClassIsland plugin over TLS TCP. Teachers do not need accounts: each browser independently selects a sender identity or anonymous mode, one or more classrooms, a template, and a priority.

For Chinese documentation, see [README.md](README.md). For administrator-focused installation instructions, see the [Deployment Guide](../../docs/Deployment.en.md).

## Run

The Windows x64 package is self-contained and does not require a separately installed .NET Runtime. Extract the complete directory and run:

```powershell
ClassCall.OfficeServer.exe
```

By default, the server listens on port `5274` on all local IPv4 interfaces and opens `http://127.0.0.1:5274`. Common options:

```powershell
ClassCall.OfficeServer.exe `
  --port 5274 `
  --listen 0.0.0.0 `
  --data-dir D:\ClassCallData `
  --server-name "Academic Affairs Office" `
  --no-browser
```

- `--port`: WebUI port; default `5274`.
- `--listen`: listening IP; default `0.0.0.0`. Other devices cannot connect when set to `127.0.0.1`.
- `--data-dir`: directory for the SQLite database, server identity, and encryption keys.
- `--server-name`: office name shown by the classroom plugin after pairing.
- `--no-browser`: do not open the local browser after startup.

Allow the WebUI port through Windows Firewall only for **Private** networks. Never forward it to the public Internet.

## Operation

### Local administration

The administration entry is visible only when the page is opened on the office host through `http://127.0.0.1:5274` or another loopback address. Local administrators can:

- Pair and add any number of classrooms by entering the classroom IP, port, and four-digit PIN.
- Add, sort, disable, or remove sender identities. These are display-name choices, not user accounts.
- Create and edit announcement templates with dynamic fields.
- Inspect device status, probe or re-pair a device, and safely revoke authorization.

Normal device deletion first revokes the office authorization over an authenticated classroom connection, then removes the locally stored token. If the classroom is offline or revocation fails, the record is retained. A local-only deletion occurs only after an administrator explicitly confirms the force operation.

### Teacher paging

A teacher connects a phone or computer to the same trusted LAN and opens one of the LAN URLs shown by the server, for example `http://192.168.1.20:5274`. No registration or login is required. The teacher can:

1. Select a sender identity or anonymous mode.
2. Search for and select one or more paired classrooms.
3. Use a preset template and fill its variables, or enter a custom body.
4. Choose Normal, Important, Urgent, or Immediate priority.
5. Send and follow the real delivery receipt for every classroom.

Announcement creation is limited to 30 requests per minute per source IP. Sender selection is isolated per browser session.

## Access boundaries and secrets

- The teacher WebUI has no account system and must be deployed only on a trusted school LAN. Do not expose it through public port forwarding or a public reverse proxy.
- `/api/admin/**` is restricted by the actual TCP peer address to loopback clients. Client-supplied forwarding headers are not trusted.
- During initial pairing, the server compares the fingerprint declared in the classroom hello with the actual TLS certificate fingerprint. Every later connection pins that fingerprint.
- The four-digit PIN is used only for the initial pairing proof. The long-lived token is encrypted with ASP.NET Core Data Protection before it is stored in SQLite and is never returned to a browser.
- On Windows, Data Protection keys are protected with DPAPI for the current user. Moving to another computer or Windows account normally requires pairing each classroom again.

Default data directory:

```text
%LOCALAPPDATA%\ClassCall\OfficeServer
```

Back up the entire directory, not only the SQLite database. The database and `keys` directory belong together. Stop the server before copying them to obtain a consistent snapshot.

## Delivery states and recovery

Each target classroom has an independent delivery state. A typical successful sequence is:

```text
queued → accepted → maskShown → overlayShown → completed
```

Other results include `duplicate`, `interrupted`, `failed`, `expired`, `invalid`, and `unauthorized`. HTTP 202 means only that the server created a delivery task; it does not prove that the classroom displayed it. Use classroom receipts as the source of truth.

After a restart, the server recovers unfinished, unexpired deliveries from SQLite. `eventId` is an idempotency key, so resubmitting the same event does not create a second history item.

## HTTP API summary

Teacher endpoints:

- `GET /api/bootstrap`: server, browser session, senders, devices, and templates.
- `POST /api/session`: store the current browser's default sender.
- `POST /api/announcements`: create an announcement; returns HTTP 202.
- `GET /api/history` and `GET /api/history/{eventId}`: history and per-event details.
- `GET /api/events`: SSE live status stream.
- `GET /api/status` and `GET /healthz`: service status.

Example announcement request:

```json
{
  "targetDeviceIds": ["device-row-id"],
  "senderId": "sender-id-or-null",
  "senderDisplayName": null,
  "bodyText": "Please send Alex to the office",
  "severity": "important",
  "templateId": "student-place-task",
  "variables": { "student": "Alex" },
  "eventId": "optional-idempotency-key",
  "expiresInSeconds": 300
}
```

Local administration endpoints are grouped under `/api/admin`, including `devices`, `senders`, `templates`, and `server/status`. Use `POST /api/admin/devices/pair` for one-step pairing. Use `DELETE /api/admin/devices/{id}` for safe removal, and add `?force=true` only after remote revocation has failed and the administrator confirms local-only deletion.

## Build and publish

.NET 8 SDK, Node.js 20+, and npm are required. Build the WebUI before publishing the server:

```powershell
npm ci --prefix src/ClassCall.OfficeWeb
npm run build --prefix src/ClassCall.OfficeWeb

dotnet publish src/ClassCall.OfficeServer/ClassCall.OfficeServer.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true
```

`src/ClassCall.OfficeWeb/dist` is copied into the published application as `wwwroot`. From the repository root, the full workflow is also available through:

```powershell
pwsh ./scripts/verify.ps1
pwsh ./scripts/package-windows.ps1
```

The packaging script writes the office server ZIP, classroom plugin `.cipx`, Chinese and English deployment guides, and `SHA256SUMS.txt` to `release/`.
