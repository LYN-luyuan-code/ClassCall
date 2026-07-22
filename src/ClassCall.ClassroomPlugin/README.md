# ClassCall 教室端插件

ClassCall 教室端是面向 ClassIsland 2.1.x 的局域网叫号插件。它在教室电脑上监听 TLS TCP 连接，接收办公室服务器发送的叫号，并通过 ClassIsland 提醒 V2 按“遮罩 → 正文”的顺序显示。

英文说明见 [README.en.md](README.en.md)。完整部署流程见项目根目录的 [部署与使用说明](../../docs/部署与使用说明.md)。

## 主要功能

- 在设置页显示设备名称、稳定设备 ID、本机 IPv4 地址、监听端口和服务状态。
- 使用四位数字配对码建立首次信任；配对码不会自动过期，手动刷新前必须二次确认。
- 配对后改用随机长期令牌，并将配对证明绑定到实际 TLS 证书指纹，防止配对过程被转接到其他设备。
- 遮罩和正文可分别设置显示时长、分别启用 ClassIsland TTS；提示音可使用 CI 默认声音或本机自定义音频。
- 一般、重要、紧急、立即执行分别使用绿色、蓝色、黄色、红色提醒特效，并在遮罩中明确显示权重。
- 按权重排队；“立即执行”可打断本插件当前的非立即叫号，但不会抢占 ClassIsland 自身的上下课提醒。
- 持久 inbox 最多保留 256 条、24 小时内去重。access token 不会写入 inbox；已经开始显示的提醒在异常重启后标记为中断，不会重复播放。
- 监听端口冲突不会阻止 ClassIsland 启动：设置页会显示状态，日志会记录原因，插件每 15 秒自动重试。

## 安装与配置

1. 在 ClassIsland 中进入“设置 → 插件 → 更多设置 → 从本地安装”。
2. 选择 `ClassCall.ClassroomPlugin.cipx`，安装完成后重启 ClassIsland。
3. 进入“设置 → ClassCall 教室端”，把设备名称改为易识别的班级名称，例如 `1班`。
4. 记下页面显示的 IP、端口（默认 `45871`）和四位配对码。
5. 在办公室主机本机打开 WebUI 管理页，输入这些信息完成配对。

如果办公室端无法连接，请确认两台电脑处于互通的可信局域网，并在教室 Windows 防火墙的“专用网络”中放行所用 TCP 端口。修改端口后需要重启 ClassIsland。

四位配对码永不过期。刷新配对码只会阻止以后使用旧码配对，不会撤销已有办公室授权；如需断开已有办公室，请在“已配对办公室”中单独撤销。连续输错会触发持久化临时锁定；刷新配对码会同时解除该锁定。

## 提醒设置

设置页可配置：

- 遮罩文字和遮罩显示时长；权重提示始终保留。
- 遮罩 TTS 和正文 TTS，两者互相独立。
- 正文显示时长。
- 提示音开关和本机音频路径；文件失效时自动回退到 ClassIsland 默认提示音，不影响视觉提醒。

TTS 的声音、服务和全局开关由 ClassIsland 的提醒设置控制。办公室端选择的发送身份仍可保留在办公室投递记录或正文模板中；教室端只负责显示最终正文。

## 网络与安全

- 仅用于可信校园局域网，不要把教室监听端口映射到互联网。
- 首次配对使用 TLS、四位 PIN、PBKDF2 和随机挑战；成功后保存办公室长期 token 的 SHA-256 哈希，不保存明文 token。
- 每条连接在连续第 5 次认证、配对或协议失败后关闭；未认证空闲连接约 15 秒关闭，已认证空闲连接约 5 分钟关闭。
- 教室端可随时撤销某个办公室授权；办公室端正常删除设备时也会先远程撤销授权。
- `settings.json`、设备证书和 `inbox.json` 位于 ClassIsland 为插件提供的配置目录，请勿随意删除。重装或迁移前应先在办公室端撤销配对。

## 构建

需要 .NET 8 SDK 和 ClassIsland Plugin SDK 2.1.0.1：

```powershell
dotnet build src/ClassCall.ClassroomPlugin/ClassCall.ClassroomPlugin.csproj -c Release
```

产物位于 `src/ClassCall.ClassroomPlugin/cipx/ClassCall.ClassroomPlugin.cipx`。没有 PowerShell 7 的非 Windows 构建机可加 `-p:GenerateHashSummary=false` 跳过 SDK 的校验摘要脚本。

## 已知边界

- 本插件需要 ClassIsland 2.1.x，不能安装到 ClassIsland 1.x。
- “立即执行”只影响本插件自己的队列，不能强制中断 ClassIsland 内置提醒。
- 自定义音频使用本机绝对路径；移动文件后需要重新选择。
