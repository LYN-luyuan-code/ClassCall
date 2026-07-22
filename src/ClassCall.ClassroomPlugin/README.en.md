# ClassCall Classroom Plugin

ClassCall Classroom is a LAN paging plugin for ClassIsland 2.1.x. It listens for TLS TCP connections on the classroom PC, accepts announcements from the office server, and presents them through ClassIsland Notification V2 in a strict **mask → body** sequence.

For Chinese documentation, see [README.md](README.md). For end-to-end installation instructions, see [Deployment Guide](../../docs/Deployment.en.md).

## Highlights

- Shows the device name, stable device ID, local IPv4 addresses, listening port, and listener status on the settings page.
- Establishes initial trust with a four-digit pairing PIN. The PIN does not expire automatically and requires a confirmation before manual rotation.
- Switches to a random long-lived token after pairing and binds the pairing proof to the actual TLS certificate fingerprint.
- Lets administrators configure mask and body durations, enable ClassIsland TTS independently for each phase, and use either the CI default sound or a local audio file.
- Maps Normal, Important, Urgent, and Immediate priorities to green, blue, yellow, and red effects, with an explicit priority label on the mask.
- Queues announcements by priority. Immediate announcements can interrupt this plugin's current non-immediate announcement, but cannot preempt ClassIsland's built-in notifications.
- Keeps a persistent inbox of at most 256 events for 24-hour deduplication. Access tokens are never written to the inbox. An announcement that had already started is marked interrupted after an abnormal restart instead of being replayed.
- A port conflict does not stop ClassIsland from starting: the settings page reports the state, the error is logged, and the listener retries every 15 seconds.

## Installation and setup

1. In ClassIsland, open **Settings → Plugins → More settings → Install from local file**.
2. Select `ClassCall.ClassroomPlugin.cipx`, then restart ClassIsland.
3. Open **Settings → ClassCall Classroom** and assign a recognizable device name, such as `Class 1`.
4. Note the displayed IP address, port (default `45871`), and four-digit pairing PIN.
5. On the office host itself, open the WebUI administration page and enter those values to pair the classroom.

If the office server cannot connect, make sure both computers are reachable on the same trusted LAN and allow the selected TCP port through the classroom PC's Windows Firewall for **Private** networks. Restart ClassIsland after changing the port.

The PIN never expires by itself. Rotating it prevents future pairing with the old PIN but does not revoke existing office servers. Revoke an existing office entry separately when required. Repeated failures cause a persistent temporary lock; rotating the PIN also clears that lock.

## Notification settings

The settings page controls:

- Mask text and mask duration; the priority indication is always retained.
- Independent TTS switches for the mask and body.
- Body duration.
- Notification sound and a local audio path. If the selected file no longer exists, the plugin falls back to the ClassIsland default sound without suppressing the visual notification.

Voice selection, TTS service, and global notification switches are managed by ClassIsland. The sender identity selected in the office may still be retained in office delivery history or inserted into the body by a template; the classroom plugin displays the final body text it receives.

## Network and security

- Deploy only on a trusted school LAN. Never forward the classroom listener port to the public Internet.
- Initial pairing uses TLS, the four-digit PIN, PBKDF2, and random challenges. After pairing, the classroom stores only the SHA-256 hash of the office's long-lived token, not the plaintext token.
- A connection is closed after its fifth consecutive authentication, pairing, or protocol failure. Unauthenticated idle sessions close after about 15 seconds; authenticated idle sessions close after about five minutes.
- A classroom can revoke any paired office. Normal device removal from the office server also attempts remote revocation first.
- `settings.json`, the device certificate, and `inbox.json` live in the plugin configuration directory supplied by ClassIsland. Do not delete them casually; revoke pairing before a reinstall or migration.

## Build

.NET 8 SDK and ClassIsland Plugin SDK 2.1.0.1 are required:

```powershell
dotnet build src/ClassCall.ClassroomPlugin/ClassCall.ClassroomPlugin.csproj -c Release
```

The package is written to `src/ClassCall.ClassroomPlugin/cipx/ClassCall.ClassroomPlugin.cipx`. On a non-Windows build host without PowerShell 7, add `-p:GenerateHashSummary=false` to skip the SDK checksum-summary script.

## Limitations

- The plugin requires ClassIsland 2.1.x and is not compatible with ClassIsland 1.x.
- Immediate priority affects only this plugin's own queue; it cannot forcibly interrupt built-in ClassIsland notifications.
- Custom audio uses a local absolute path and must be selected again if the file is moved.
