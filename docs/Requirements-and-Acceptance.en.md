# ClassIsland Call System: Requirements and Acceptance Baseline

[简体中文](%E9%9C%80%E6%B1%82%E4%B8%8E%E9%AA%8C%E6%94%B6.md) | [English](Requirements-and-Acceptance.en.md) | [Back to project home](../README.en.md)

This document records the agreed and implemented behavior of version `0.1.0`. It is the acceptance baseline for future changes, testing, and releases. If UI wording conflicts with this document, check the implementation first, then update either the documentation or the code as appropriate.

## 1. Product scope

The system has two components:

1. **Classroom plugin:** installed in ClassIsland 2.1.x. It listens on a LAN port, receives calls from the office server, and presents the mask and body stages through ClassIsland Notification V2.
2. **Office server:** runs on a Windows x64 host, provides a responsive WebUI to phones, tablets, and computers on the LAN, and centrally pairs, connects, and manages classroom devices.

Browsers connect only to the office server and never receive a classroom's long-lived token. The system is designed for a trusted school LAN and must not be exposed directly to the public Internet.

The following are outside the scope of the current release:

- teacher accounts, password login, role permissions, or an account-based audit system;
- cloud relays or calling classrooms across the public Internet;
- ClassIsland 1.x;
- forcibly interrupting ClassIsland's own class, countdown, or other built-in notifications.

## 2. Identity, classrooms, and access boundaries

- Teachers do not register or log in. Each browser session independently chooses who is sending, or may choose the anonymous/objective sender option.
- A browser identity session expires after 30 minutes of inactivity. The sender must be selected again when the session is used afterward.
- The initial deployment may contain Class 1, Class 2, and Class 3, but the classroom list must not be hard-coded. Newly paired classrooms must appear automatically.
- Multiple teachers may use the same office server concurrently from different phones or computers while keeping separate sender identities.
- The teacher page is available on the LAN. Device, sender, and template administration is available only on the office server itself.
- A classroom name is editable. The real identity is a stable device ID, not its display name or an IP address that may change.

## 3. Pairing and device trust

- Every classroom plugin generates a random four-digit pairing PIN.
- The PIN never expires automatically and changes only when the user refreshes it manually.
- Refreshing the PIN requires a confirmation. The old PIN becomes invalid immediately, but existing office-server pairings remain valid.
- Paired servers can be revoked individually in the classroom plugin. The office server can also delete its own device record.
- The PIN is used only to establish initial trust. A random high-entropy long-lived token is used afterward and is bound to the classroom certificate fingerprint.
- Repeated incorrect pairing attempts must be rate-limited by source and temporarily locked to reduce brute-force risk.
- Device deletion should attempt remote revocation first. If the classroom is offline, the office server may remove only its local record, but the UI must clearly state that classroom-side authorization remains active.

## 4. Notification flow and configuration

Every call must run in this strict order:

1. **Mask stage:** show the severity and configurable mask text, together with the matching colored wave/ripple strong-attention effect.
2. **Body stage:** show the complete call text.

Mask requirements:

- Severity must always be identifiable and must not rely on color alone. Text, an icon, and color are provided together.
- The mask template supports `{severity}`, `{sender}`, and `{device}`. The current default is `{severity}叫号提醒 · {sender}`, so showing the sender is explicitly supported. An administrator may customize the template and remove variables that are not needed.
- If a custom mask omits severity text, the plugin must still add a severity indicator.

Sound and TTS requirements:

- The mask and body stages each have their own display duration and ClassIsland TTS toggle.
- Mask TTS reads the rendered mask text. Body TTS reads the complete call body. The current release does not provide a separate arbitrary "speech text" field.
- The alert sound starts with the mask. A blank path uses the ClassIsland default sound; a local custom audio file on the classroom computer may also be selected.
- A TTS or custom-audio failure must not prevent the visual notification from completing.

## 5. Severity and scheduling

| Severity | Protocol value | Effect color | Scheduling behavior |
| --- | --- | --- | --- |
| Normal | `normal` | Green | Regular FIFO |
| Important | `important` | Blue | Before pending normal events |
| Urgent | `urgent` | Yellow | Before pending important and normal events |
| Immediate | `immediate` | Red | Interrupt the plugin's current non-immediate event and run first |

Events at the same severity run in arrival order. Immediate events may interrupt only a non-immediate event owned by this plugin; they must not use private APIs to terminate ClassIsland's built-in notifications.

## 6. Office WebUI

The teacher page must meet these requirements:

- Select a sender on first entry or after session timeout. Keep the current sender visible at the top and allow it to be changed.
- Show dynamic device cards with name, online state, IP, port, and pairing state. Support search, online filtering, single selection, and multi-selection.
- Provide presets, dynamic fields, and fully custom text. Sending is disabled while template fields remain incomplete; raw placeholders must never be sent.
- Preview the final body before sending. Immediate calls require an additional confirmation of both the targets and the body.
- Lock the send button while a request is in progress to prevent duplicate events from double clicks.
- Do not reduce results to a generic "success." Show real states such as sending, accepted by classroom, mask shown, body shown, completed, failed, or expired.
- Remain usable on phones, tablets, 1280×720 and 1920×1080 screens, and Windows at 125%/150% display scaling.

The local administration page on the office host must support adding, editing, and deleting sender identities and templates, and must manage any number of classrooms rather than imposing a three-class limit.

## 7. Protocol and security baseline

- Communication between the office server and classroom plugin uses TLS and validates the classroom certificate fingerprint recorded during pairing.
- Long-lived tokens must not be returned by the teacher WebUI or written to ordinary logs. Credentials stored by the office server must be protected for the current Windows user.
- Teacher input, template fields, and device names are handled as plain text. HTML, XAML, scripts, remote file paths, and remote audio URLs are not accepted.
- Network requests must cap body size, text length, and target count, and must be rate-limited by source IP. Rate-limit errors must be understandable.
- Administration endpoints must validate loopback origin, Host, and Origin together. Forwarded proxy headers must not make a remote request appear local.
- The classroom plugin accepts calls only from paired, non-revoked servers. An old token becomes invalid immediately after revocation.

## 8. Reliability baseline

- Every event has a stable event ID. If retries deliver the same event more than once, it is shown only once.
- Every event has an expiry time. An offline or backlogged classroom must not suddenly play an expired call much later.
- The office outbox is persistent, allowing the server to resume processing unexpired events after a restart.
- Classroom deduplication records are persistent, preventing ClassIsland restarts from replaying events that were already handled.
- Event state moves only forward. A late, older acknowledgement must not overwrite a newer state.
- On a multi-adapter computer, the classroom plugin must not present loopback or obvious virtual-adapter addresses as the recommended IP.
- Port conflicts, damaged certificates, busy databases, offline devices, and rate limiting must produce understandable and actionable errors.
- Disabling the plugin or exiting ClassIsland must stop listeners, timers, and background queues and release the port cleanly.

## 9. Release acceptance checklist

| ID | Scenario | Pass condition |
| --- | --- | --- |
| A01 | Install classroom plugin | ClassIsland 2.1.x installs the `.cipx`; the plugin page shows device name, IP, port, and a four-digit PIN |
| A02 | First pairing | The correct PIN establishes the connection; incorrect attempts are rate-limited, and the browser never receives the long-lived token |
| A03 | Refresh pairing PIN | Confirmation is required; the old PIN stops working while existing pairings continue to connect |
| A04 | Add classrooms dynamically | Pairing a fourth and later classroom automatically adds it to the teacher page without code changes or a fixed device list |
| A05 | Multiple teachers | Two or more browsers can select different senders and work concurrently without identities leaking between sessions |
| A06 | Four severities | Normal, important, urgent, and immediate show green, blue, yellow, and red effects respectively, with text or icon cues as well |
| A07 | Two-stage notification | Every event shows the mask before the body; a custom mask may include the sender, and TTS/sound follow classroom settings |
| A08 | Scheduling and interruption | Higher-severity events follow the priority rules; immediate interrupts a plugin-owned non-immediate event but does not break built-in ClassIsland notifications |
| A09 | Retry and restart | Duplicate events play once; after an office-server or ClassIsland restart, unexpired work recovers and handled events do not replay |
| A10 | Offline and expiry | An offline classroom shows a clear state; only unexpired events are delivered after recovery |
| A11 | Revoke authorization | Revocation in the classroom invalidates the old token immediately; local-only deletion while offline gives a clear risk warning |
| A12 | Responsive UI | No critical button is obscured, horizontally overflowing, or unusable on phones, tablets, or supported Windows sizes/scales |

For deployment steps, ports, and troubleshooting, see the [Deployment and User Guide](Deployment.en.md).
