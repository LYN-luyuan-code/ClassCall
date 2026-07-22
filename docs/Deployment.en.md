# ClassCall Deployment and User Guide

[简体中文](%E9%83%A8%E7%BD%B2%E4%B8%8E%E4%BD%BF%E7%94%A8%E8%AF%B4%E6%98%8E.md) | [English](Deployment.en.md) | [Project home](../README.en.md)

Follow this guide in order: prepare the network, install the office server, install the classroom plugin, pair classrooms, and then let teachers send calls. You can begin with three classrooms and add more later without reinstalling the office server.

## 1. Before deployment

### Devices and software

- One Windows 10/11 x64 office PC that remains powered on while ClassCall is in use.
- A Windows PC running ClassIsland `2.1.x` in every classroom. ClassIsland 1.x is not compatible with this plugin.
- The office PC, classroom PCs, and teacher phones/computers must be mutually reachable on the school LAN.

### Default ports

| Purpose | Default port | Direction |
| --- | ---: | --- |
| Office WebUI | TCP `5274` | Teacher phones/computers → office PC |
| Classroom ClassCall plugin | TCP `45871` | Office PC → classroom PC |

Use DHCP reservations for the office and classroom PCs when possible so their IP addresses do not change.

> [!WARNING]
> The teacher WebUI has no accounts or passwords. Deploy it only on a trusted school LAN. Never forward `5274`, `45871`, or custom ClassCall ports to the Internet.

## 2. Verify the release files

Obtain these files from `release/`:

- `ClassCall-OfficeServer-0.1.0-win-x64.zip`
- `ClassCall-ClassroomPlugin-0.1.0.cipx`
- `SHA256SUMS.txt`

Calculate their hashes in PowerShell:

```powershell
Get-FileHash .\ClassCall-OfficeServer-0.1.0-win-x64.zip -Algorithm SHA256
Get-FileHash .\ClassCall-ClassroomPlugin-0.1.0.cipx -Algorithm SHA256
Get-Content .\SHA256SUMS.txt
```

Each calculated value must exactly match its line in `SHA256SUMS.txt`. The current Windows executable is not signed with a commercial Authenticode certificate, so SmartScreen may report an unknown publisher. Continue only if the files came from a trusted source and the hashes match.

## 3. Install the office server

1. Extract `ClassCall-OfficeServer-0.1.0-win-x64.zip` and keep the extracted directory structure intact.
2. Move the extracted folder to a stable location on the office PC.
3. Double-click `ClassCall.OfficeServer.exe`.
4. If Windows Firewall prompts, allow access only on **Private networks**.
5. The server opens `http://127.0.0.1:5274` by default. The **Local administration** section is visible at this local address.
6. In **Server information**, note the LAN URL for teachers, for example `http://192.168.1.20:5274`.

Keep the server console window open. Closing it stops the WebUI, device monitoring, and message delivery. This version does not automatically install itself as a Windows service.

If Windows does not show a firewall prompt, run this in an elevated PowerShell window:

```powershell
New-NetFirewallRule -DisplayName "ClassCall Office WebUI" -Direction Inbound -Action Allow -Protocol TCP -LocalPort 5274 -Profile Private
```

### Optional command-line arguments

```powershell
.\ClassCall.OfficeServer.exe --port 5274 --listen 0.0.0.0 --server-name "Student Office"
```

| Argument | Description |
| --- | --- |
| `--no-browser` | Do not open a browser automatically |
| `--port 5274` | Change the WebUI port |
| `--listen 0.0.0.0` | Change the listen address; `127.0.0.1` disables access from other devices |
| `--data-dir D:\ClassCallData` | Change the database and key directory |
| `--server-name Name` | Change the office name displayed in classroom plugin settings |

## 4. Office data and backup

The default data directory is:

```text
%LOCALAPPDATA%\ClassCall\OfficeServer
```

It contains the SQLite database, server identity, and encryption keys protected for the current Windows user.

- Stop the office server before taking a backup.
- Back up the entire `OfficeServer` directory, not only `classcall.db`.
- The backup is primarily intended for restoration on the same Windows PC under the same Windows user.
- After changing PCs, reinstalling Windows, or changing users, the old token data may not decrypt. Re-pair every classroom on the new host.

## 5. Install each classroom plugin

1. In ClassIsland, open **Settings → Plugins**.
2. Open **More settings** and choose **Install from local file**.
3. Select `ClassCall-ClassroomPlugin-0.1.0.cipx`.
4. Restart ClassIsland after installation.
5. Open **Settings → ClassCall Classroom**.
6. Set an easy-to-recognize device name, such as `Class 1`, `Class 2`, or `Class 3`.
7. Note an available IP address, the port (default `45871`), and the four-digit pairing PIN shown on the page.

The four-digit PIN never expires automatically. It changes only after **Refresh pairing PIN** and a second confirmation. Refreshing it does not revoke an office server that is already paired.

If the office PC cannot reach the classroom, run this in an elevated PowerShell window on the classroom PC:

```powershell
New-NetFirewallRule -DisplayName "ClassCall Classroom" -Direction Inbound -Action Allow -Protocol TCP -LocalPort 45871 -Profile Private
```

After changing the plugin port, update the firewall rule and restart ClassIsland.

## 6. Pair classrooms

Pairing and administration must be performed on the office PC through `http://127.0.0.1:5274`:

1. Open **Local administration → Pair a new classroom**.
2. Enter the classroom name, classroom IP, port, and current four-digit PIN.
3. Select **Pair and add**.
4. After pairing, the office server appears under **Paired offices** in the classroom plugin.
5. Repeat for the remaining classrooms.

The PIN is used only to establish initial trust. Later connections use a random long-lived token and a pinned TLS certificate fingerprint. Teacher browsers never receive that token.

## 7. Configure sender identities and templates

On **Local administration** on the office PC:

- Add common names under **Sender identities**, such as “Ms. Wang” or “Mr. Li.” These are labels, not accounts; they have no passwords or permission levels.
- Define dynamic template fields with braces under **Call templates**, for example:

```text
{teacher} asks {student} to go to {place} for {task}
```

ClassCall includes several common templates and always supports fully custom text. Changes appear on teacher pages automatically.

## 8. Send a call as a teacher

1. Connect a phone or computer to the same LAN and open the LAN URL shown by the server, such as `http://192.168.1.20:5274`.
2. Choose the current sender identity or **Objective call without identity**. No registration or login is required.
3. Select one or more classrooms. Use search and online filtering when the list grows.
4. Choose a template and complete every required field, or enter custom text.
5. Choose a severity:

| Severity | Color | Behavior |
| --- | --- | --- |
| Normal | Green | Normal FIFO playback |
| Important | Blue | Ahead of Normal |
| Urgent | Yellow | Ahead of Normal and Important |
| Immediate | Red | Interrupts the current non-immediate ClassCall item and plays first |

6. Review the final text, sender identity, and target classrooms, then send. **Immediate** requires one more confirmation.
7. Open **Delivery history** to view real receipts such as accepted, mask shown, body shown, completed, or failed.

Identity selection is independent in each browser. After 30 minutes without activity, the browser asks for an identity again. Multiple teachers may use the server concurrently; calls for one classroom are queued by severity and arrival order on that classroom PC.

## 9. Classroom notification settings

The ClassCall page in ClassIsland settings provides:

- **Mask text:** supports `{severity}`, `{sender}`, and `{device}`. The default is `{severity}叫号提醒 · {sender}`, so the current mask can show the sender identity.
- **Severity label:** if custom mask text omits `{severity}`, the plugin automatically prefixes the severity text.
- **Mask stage:** configurable duration and ClassIsland TTS toggle. TTS reads the rendered mask text.
- **Body stage:** configurable duration and ClassIsland TTS toggle. TTS reads the full call body.
- **Sound:** optionally plays when the mask begins. An empty custom path uses the ClassIsland default notification sound.

The TTS service, voice, and global switch are controlled by ClassIsland notification settings. Visual notification continues if TTS or audio playback fails. A custom sound setting stores a local path; it does not copy the audio file.

## 10. Add more classrooms

1. Install the same `.cipx` in the new classroom.
2. Set a new device name.
3. Enter its IP, port, and four-digit PIN on Local administration on the office PC.

There is no three-classroom limit. A paired classroom appears on teacher pages automatically.

## 11. Revoke, remove, and replace an office host

- **Normal revoke/removal:** the office server first asks the authenticated classroom plugin to delete its authorization, then clears the local record and token.
- **Classroom offline:** the local record is retained and the operation reports an error. The server does not claim that remote revocation succeeded.
- **Forget office record only:** use only after explicit administrator confirmation. It does not contact the classroom and may leave the old authorization there.
- After using local-only removal, manually revoke the old server under **Paired offices** in that classroom's plugin settings.
- When replacing the office PC or Windows user, re-pair every classroom on the new host. Do not copy only the database to bypass pairing.

## 12. Troubleshooting

### The page opens but Local administration is missing

This is an intentional security restriction. Open `http://127.0.0.1:5274` on the office PC itself. Access through a LAN IP provides only calling and delivery history.

### Other devices cannot open the WebUI

1. Confirm that the office server console is still running.
2. Use the LAN IP shown by the server, not `127.0.0.1`.
3. Ensure Windows classifies the school network as Private and the TCP `5274` firewall rule is enabled.
4. Check that Wi-Fi client isolation or guest-network isolation is disabled.

### A classroom remains offline or pairing times out

Check the classroom IP, confirm ClassIsland is running, verify the port, and check the Private-network firewall rule. From the office PC, run:

```powershell
Test-NetConnection 192.168.1.31 -Port 45871
```

Replace the example IP with the address shown by the classroom plugin.

### The four-digit PIN is correct but pairing still fails

Repeated wrong attempts cause a temporary lock. Wait until the displayed lock time has passed. If the classroom PIN was refreshed, use the new PIN.

### The server reports too many requests or HTTP 429

The office server rate-limits calls per source IP. Wait one minute and check whether a browser or automation script is submitting repeatedly.

### Sent does not mean displayed

The office server first accepts the item into its queue. Classroom receipts arrive later. Treat **Mask shown**, **Body shown**, or **Completed** as the display result.

### Why does Immediate not cover ClassIsland schedule notifications?

The plugin uses only the public ClassIsland notification API. Immediate interrupts the current non-immediate ClassCall item, but it does not force-stop built-in ClassIsland notifications.

### TTS is silent

Check the TTS provider, voice, and global switch in ClassIsland notification settings, then check the ClassCall TTS toggle for the relevant stage.

### A custom sound stopped working after the file was moved

The plugin stores a local file path. Select the file again after moving it, and keep it in a stable folder.
