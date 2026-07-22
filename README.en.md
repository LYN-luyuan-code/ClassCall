# ClassCall: LAN Calling for ClassIsland

[简体中文](README.md) | [English](README.en.md)

ClassCall consists of a ClassIsland classroom plugin and a Windows office server. Teachers do not need accounts. From a phone or desktop browser, they choose a sender identity, one or more classrooms, a message template, and a severity, then send the call to the selected rooms.

Current version: `0.1.0`. Target platform: ClassIsland `2.1.x` and .NET 8.

## Architecture

```text
Teacher phones/PCs  --LAN HTTP-->  Office Windows host
                                          |
                                          +--TLS TCP--> Classroom 1 ClassIsland plugin
                                          +--TLS TCP--> Classroom 2 ClassIsland plugin
                                          +--TLS TCP--> More classrooms...
```

Browsers communicate only with the office server and never receive classroom access tokens. Devices, sender identities, and templates are dynamic lists; the product is not limited to three classrooms.

## Highlights

### Classroom plugin

- Shows the local IP addresses, listening port, editable device name, and stable device ID in ClassIsland settings.
- Uses a random four-digit pairing PIN that never expires automatically. Manual refresh requires confirmation and does not revoke existing pairings.
- Switches to a random long-lived token after pairing and pins the classroom TLS certificate fingerprint for later connections. Repeated wrong PIN attempts are rate-limited and temporarily locked.
- Displays every call through ClassIsland Notification V2 in strict **Mask → Body** order.
- The mask supports `{severity}`, `{sender}`, and `{device}`. The default mask includes both severity and sender identity.
- Mask and body durations and ClassIsland TTS toggles are configured independently.
- Uses either the ClassIsland default notification sound or a local custom audio file.
- Persists recent event IDs to prevent duplicate playback after network retries or abnormal restarts.

### Office server

- Self-contained, single-file Windows x64 server; the target PC does not need a separate .NET Runtime.
- Responsive React + Fluent UI WebUI for concurrent access from phones, tablets, and desktop browsers.
- No teacher accounts. Each browser session independently selects a sender identity or **Objective call without identity**.
- Supports classroom multi-select, search, online filtering, preset templates, dynamic fields, and fully custom text.
- Maps Normal / Important / Urgent / Immediate to green / blue / yellow / red classroom effects.
- Records real classroom receipts such as accepted, mask shown, body shown, completed, failed, and expired.
- Persists configuration, history, and the delivery outbox in SQLite, and recovers unexpired work after a server restart.
- Restricts device, sender, and template administration to loopback requests made on the office host itself.

## Getting started

Download the latest packages from [GitHub Releases](https://github.com/LYN-luyuan-code/ClassCall/releases/latest).

Deployment guides for non-developers:

- [中文部署与使用说明](docs/部署与使用说明.md)
- [English deployment and user guide](docs/Deployment.en.md)

Main files under `release/`:

- `ClassCall-ClassroomPlugin-0.1.0.cipx` — install in ClassIsland on each classroom PC.
- `ClassCall-OfficeServer-0.1.0-win-x64.zip` — extract and run on the office Windows x64 host.
- `SHA256SUMS.txt` — verify the integrity of both deliverables.

## Docs

- [需求与验收基线](docs/需求与验收.md) / [Requirements and acceptance](docs/Requirements-and-Acceptance.en.md)
- [Changelog / 更新日志](CHANGELOG.md)
- [Security policy / 安全政策](SECURITY.md)
- [Contributing guide / 贡献指南](CONTRIBUTING.md)

## Repository layout

```text
src/
  ClassCall.Protocol/              Shared framed TLS protocol
  ClassCall.ClassroomPlugin/       ClassIsland 2.1 classroom plugin
  ClassCall.OfficeServer/          .NET 8 server, SQLite, and API
  ClassCall.OfficeWeb/             Responsive React + Fluent UI WebUI
tests/
  ClassCall.Protocol.Tests/
  ClassCall.OfficeServer.Tests/
docs/
  需求与验收.md
  Requirements-and-Acceptance.en.md
  部署与使用说明.md
  Deployment.en.md
scripts/
  verify.ps1
  package-windows.ps1
```

## Development and build

Requirements: .NET 8 SDK, Node.js 20+, and npm. The first run downloads packages from NuGet and npm.

```powershell
pwsh ./scripts/verify.ps1
```

Create the self-contained Windows x64 release:

```powershell
pwsh ./scripts/package-windows.ps1
```

Artifacts are written to `release/`. See [Requirements and acceptance](docs/Requirements-and-Acceptance.en.md) for the behavior baseline.

## ClassIsland integration references

The implementation targets the official ClassIsland repository and the 2.1 plugin SDK:

- [Official ClassIsland repository](https://github.com/ClassIsland/ClassIsland)
- [Official example plugin in tag 2.1.0.1](https://github.com/ClassIsland/ClassIsland/tree/2.1.0.1/ClassIsland.ExamplePlugin)
- [Plugin development environment](https://docs.classisland.tech/dev/get-started/development-plugins.html)
- [Creating a plugin](https://docs.classisland.tech/dev/plugins/create-project.html)
- [Plugin entry class](https://docs.classisland.tech/dev/plugins/plugin-base.html)
- [Publishing and `.cipx` packaging](https://docs.classisland.tech/dev/plugins/publishing.html)
- [Installing a local plugin](https://docs.classisland.tech/app/plugin.html#%E4%BB%8E%E6%9C%AC%E5%9C%B0%E5%AE%89%E8%A3%85)
- [ClassIsland notifications, TTS, and priority](https://docs.classisland.tech/app/notifications.html)

ClassIsland 1.x and 2.x plugins are incompatible. This plugin cannot be installed on ClassIsland 1.x.

## Security and boundaries

- The teacher WebUI has no login and must be deployed only on a trusted school LAN. Never expose the office or classroom ports to the Internet.
- **Immediate** interrupts only the current non-immediate ClassCall notification. It does not preempt ClassIsland's built-in class or schedule notifications.
- Normal device removal first asks the classroom plugin to revoke the office authorization. An offline classroom is not reported as successfully revoked.
- **Forget office record only** leaves the old authorization on the classroom; an administrator must later revoke it from that classroom's plugin settings.
- Changing the classroom listening port requires restarting ClassIsland.
- The current Windows executable is not signed with a commercial Authenticode certificate. Verify `SHA256SUMS.txt` before running it.

## License

No open-source license is currently granted. All rights are reserved except where applicable law provides otherwise.
