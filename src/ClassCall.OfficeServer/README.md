# ClassCall 办公室服务器

ClassCall 办公室服务器是一个 .NET 8 自包含程序。它在办公室 Windows 主机上提供响应式局域网 WebUI，并通过 TLS TCP 直接连接各教室的 ClassIsland 插件。老师不需要账号：每个浏览器独立选择发送身份或“无身份”，再选择一个或多个班级、模板和事件权重即可叫号。

英文说明见 [README.en.md](README.en.md)。面向管理员的完整安装步骤见 [部署与使用说明](../../docs/部署与使用说明.md)。

## 运行

Windows x64 发布包无需另装 .NET Runtime。解压整个目录后运行：

```powershell
ClassCall.OfficeServer.exe
```

默认监听所有本机 IPv4 接口的 `5274` 端口，并自动打开 `http://127.0.0.1:5274`。常用参数：

```powershell
ClassCall.OfficeServer.exe `
  --port 5274 `
  --listen 0.0.0.0 `
  --data-dir D:\ClassCallData `
  --server-name "教务办公室" `
  --no-browser
```

- `--port`：WebUI 端口，默认 `5274`。
- `--listen`：监听 IP，默认 `0.0.0.0`；使用 `127.0.0.1` 时其他设备无法访问。
- `--data-dir`：SQLite 数据库、服务器身份和加密密钥目录。
- `--server-name`：配对时显示在教室插件中的办公室名称。
- `--no-browser`：启动后不自动打开本机浏览器。

Windows 防火墙只应为“专用网络”放行 WebUI 端口。不要把该端口映射到互联网。

## 使用方式

### 本机管理

只有在办公室主机本机通过 `http://127.0.0.1:5274`（或其他回环地址）访问时，页面才显示管理入口。可在此处：

- 输入教室 IP、端口、四位 PIN，配对并添加任意数量的班级。
- 添加、排序、停用发送身份；这些只是署名选项，不是账号。
- 添加和编辑带动态字段的叫号模板。
- 检查设备在线状态、重新探测、重新配对或安全撤销授权。

正常删除设备会先通过已认证连接撤销教室端授权，再删除办公室保存的 token。教室离线或撤销失败时会保留记录；只有管理员明确确认 `force` 操作后才仅删除办公室记录。

### 老师叫号

老师的手机或电脑连接同一可信局域网，打开服务器页面列出的 LAN 地址，例如 `http://192.168.1.20:5274`。无需注册或登录，可以：

1. 选择发送身份或“无身份”。
2. 搜索并选择一个或多个已配对教室。
3. 使用预置模板、填写变量，或直接输入自定义正文。
4. 选择一般、重要、紧急或立即执行。
5. 发送后在投递记录中查看每个教室的真实回执。

发送接口按来源 IP 限制为每分钟 30 次。多个浏览器会话的身份选择彼此独立。

## 访问边界与密钥

- 教师 WebUI 没有账号系统，只能部署在可信学校局域网；不要使用公网反向代理或端口映射。
- `/api/admin/**` 根据实际 TCP 远端地址强制限制为 loopback，且不信任客户端提供的转发头。
- 首次配对会核对教室 hello 中声明的指纹与实际 TLS 证书指纹；后续连接严格固定该指纹。
- 四位 PIN 只参与首次配对证明。长期 token 使用 ASP.NET Core Data Protection 加密后写入 SQLite，永远不会发送给浏览器。
- Windows 上的数据保护密钥使用当前用户的 DPAPI 保护。迁移到另一台电脑或另一个 Windows 用户时，通常需要重新配对教室。

默认数据目录：

```text
%LOCALAPPDATA%\ClassCall\OfficeServer
```

备份时应复制整个目录，不能只复制 SQLite 数据库；其中的数据库和 `keys` 目录必须配套。关闭程序后再备份可获得一致快照。

## 投递状态与恢复

一次叫号会为每个目标教室分别记录状态。常见正常顺序为：

```text
queued → accepted → maskShown → overlayShown → completed
```

也可能收到 `duplicate`、`interrupted`、`failed`、`expired`、`invalid` 或 `unauthorized`。HTTP 202 只表示服务器已建立投递任务，不表示教室已经显示；应以教室真实回执为准。

服务器重启后会从 SQLite 恢复尚未结束且未过期的投递。事件 `eventId` 是幂等键，同一个事件不会创建两份历史记录。

## HTTP API 摘要

教师接口：

- `GET /api/bootstrap`：服务器、当前会话、身份、设备和模板。
- `POST /api/session`：保存当前浏览器默认身份。
- `POST /api/announcements`：创建叫号，返回 HTTP 202。
- `GET /api/history`、`GET /api/history/{eventId}`：历史和单次投递详情。
- `GET /api/events`：SSE 实时状态流。
- `GET /api/status`、`GET /healthz`：服务状态。

创建叫号示例：

```json
{
  "targetDeviceIds": ["device-row-id"],
  "senderId": "sender-id-or-null",
  "senderDisplayName": null,
  "bodyText": "请张同学到办公室",
  "severity": "important",
  "templateId": "student-place-task",
  "variables": { "学生": "张同学" },
  "eventId": "optional-idempotency-key",
  "expiresInSeconds": 300
}
```

本机管理接口均位于 `/api/admin`，包括 `devices`、`senders`、`templates` 和 `server/status`。一步配对使用 `POST /api/admin/devices/pair`；安全删除设备使用 `DELETE /api/admin/devices/{id}`，仅在远端撤销失败且管理员确认后使用 `?force=true`。

## 构建与发布

需要 .NET 8 SDK、Node.js 20+ 和 npm。先构建 WebUI，再发布服务器：

```powershell
npm ci --prefix src/ClassCall.OfficeWeb
npm run build --prefix src/ClassCall.OfficeWeb

dotnet publish src/ClassCall.OfficeServer/ClassCall.OfficeServer.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true
```

`src/ClassCall.OfficeWeb/dist` 会作为 `wwwroot` 复制到发布产物。也可从项目根目录运行：

```powershell
pwsh ./scripts/verify.ps1
pwsh ./scripts/package-windows.ps1
```

打包脚本会在 `release/` 中生成办公室服务器 ZIP、教室插件 `.cipx`、中英文部署说明和 `SHA256SUMS.txt`。
