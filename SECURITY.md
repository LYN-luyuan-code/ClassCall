# ClassCall 安全政策 / Security Policy

[简体中文](#简体中文) | [English](#english) | [中文首页](README.md) | [English home](README.en.md)

## 简体中文

### 支持版本

安全修复只提供给最新公开版本。当前最新版本为 `0.1.0`。

| 版本 | 安全支持 |
| --- | --- |
| 最新公开版本 | 支持 |
| 更早版本、开发快照和自行修改的构建 | 不支持 |

升级前请阅读[更新日志](CHANGELOG.md)，并从可信来源获取发布文件、核对 `SHA256SUMS.txt`。当前 Windows 可执行文件没有商业 Authenticode 签名。

### 私密报告漏洞

请勿在公开 Issue、讨论区、提交信息、日志附件或社交媒体中披露尚未修复的漏洞细节、令牌、配对码、设备 ID、内网地址或师生信息。

推荐报告流程：

1. 如果仓库的 **Security** 页面提供 **Report a vulnerability**，请使用 GitHub 私密漏洞报告。这是首选渠道。
2. 如果该入口不可用，请通过仓库所有者在 GitHub 资料页或仓库说明中公布的私密联系方式报告。
3. 如果完全找不到私密渠道，可以创建一个不含漏洞细节的简短 Issue，仅请求维护者提供私密联系方式。请勿附上复现步骤或利用代码。

报告中请尽量包含：

- 受影响的 ClassCall 版本、ClassIsland 版本和组件；
- 部署拓扑及必要的操作系统信息；
- 最小复现步骤、预期行为与实际行为；
- 可造成的影响及所需攻击前提；
- 已脱敏的日志、截图或概念验证；
- 已知的缓解措施或修复建议。

维护者会在条件允许时尽快确认报告、评估影响并协调修复与披露，但当前不承诺固定响应时限。研究过程中请只使用自己拥有或已获明确授权的环境，不要访问他人数据、影响学校正常教学或扩大漏洞影响。

ClassIsland 本体或其他第三方依赖中、且无法由 ClassCall 修复的问题，应同时依照相应上游项目的安全政策报告。

### 可信局域网边界

ClassCall 当前按可信校园局域网设计，不是面向互联网的多租户服务：

- 教师 WebUI 不设账号和密码，身份选择只代表叫号署名，不是身份认证。
- 禁止把办公室 WebUI 端口或教室插件端口映射、反向代理或直接暴露到公网。
- 建议用防火墙将办公室 WebUI 限制在可信校园网段，并将每个教室插件端口只允许办公室服务器访问。
- 教师浏览器到办公室服务器当前使用局域网 HTTP；TLS 教室协议和证书指纹固定不能替代局域网隔离。
- 管理页面及管理 API 只允许办公室主机回环访问，不应通过代理开放给远程设备。
- 四位配对码永久有效直到手动刷新，应避免拍照外传。刷新 PIN 不会撤销已有配对；怀疑长期令牌泄露时，必须在教室端撤销对应服务器。
- “仅删除办公室记录”不会撤销教室端授权。教室离线时强制删除后，仍需回到教室插件设置中完成撤销。
- 不要公开办公室数据目录、数据库、密钥文件、完整日志或未经脱敏的截图；备份也应按敏感数据保护。
- 教师和管理员只能填写纯文本及教室电脑上的本地提示音路径，不应使用来自不可信来源的脚本、标记或远程文件。

更多部署防护与撤销步骤见[部署与使用说明](docs/部署与使用说明.md)。

### 协调披露

在修复版本可供受影响部署者升级前，请与维护者协调公开时间。发布后可在不包含有效密钥、个人信息或可直接攻击学校设备的细节前提下公开技术说明。

## English

### Supported versions

Security fixes are provided only for the latest public release. The current latest release is `0.1.0`.

| Version | Security support |
| --- | --- |
| Latest public release | Supported |
| Older releases, development snapshots, and locally modified builds | Not supported |

Before upgrading, read the [changelog](CHANGELOG.md), obtain release files from a trusted source, and verify `SHA256SUMS.txt`. The current Windows executable does not have a commercial Authenticode signature.

### Report a vulnerability privately

Do not disclose unpatched vulnerability details, tokens, pairing PINs, device IDs, internal addresses, or teacher/student information in public issues, discussions, commit messages, log attachments, or social media.

Preferred reporting process:

1. If **Report a vulnerability** is available on the repository's **Security** page, use GitHub private vulnerability reporting. This is the preferred channel.
2. If it is unavailable, use a private contact method published by the repository owner on their GitHub profile or in the repository description.
3. If no private channel can be found, open a short issue that contains no vulnerability details and asks the maintainer for private contact information. Do not attach reproduction steps or exploit code.

Please include as much of the following as possible:

- affected ClassCall version, ClassIsland version, and component;
- deployment topology and relevant operating-system information;
- minimal reproduction steps, expected behavior, and actual behavior;
- impact and required attack preconditions;
- redacted logs, screenshots, or proof of concept;
- known mitigations or suggested fixes.

The maintainer will acknowledge reports, assess impact, and coordinate fixes and disclosure as soon as circumstances permit, but no fixed response-time commitment is currently offered. Test only in environments you own or are explicitly authorized to use. Do not access other people's data, disrupt normal school operations, or expand the impact of a vulnerability.

Issues in ClassIsland itself or another third-party dependency that cannot be fixed in ClassCall should also be reported under the relevant upstream project's security policy.

### Trusted-LAN boundary

ClassCall is currently designed for a trusted school LAN, not as an Internet-facing multi-tenant service:

- The teacher WebUI has no accounts or passwords. Sender selection is only a call signature, not authentication.
- Never port-forward, reverse-proxy, or directly expose the office WebUI or classroom plugin port to the public Internet.
- Use firewall rules to restrict the office WebUI to trusted school subnets and, where practical, allow only the office server to reach each classroom plugin port.
- Teacher browsers currently use LAN HTTP to reach the office server. Classroom-protocol TLS and certificate pinning do not replace LAN isolation.
- The administration page and API are loopback-only on the office host and must not be published to remote devices through a proxy.
- A four-digit PIN remains valid until manually refreshed and should not be photographed or shared. Refreshing the PIN does not revoke existing pairings; if a long-lived token may be compromised, revoke that server in the classroom plugin.
- **Forget office record only** does not revoke classroom-side authorization. After forcing local deletion while the classroom is offline, revocation must still be completed in the classroom plugin settings.
- Do not publish the office data directory, databases, key files, full logs, or unredacted screenshots. Protect backups as sensitive data as well.
- Teacher and administrator input must remain plain text, and alert sounds must be local files on the classroom PC. Do not use scripts, markup, or remote files from untrusted sources.

See the [Deployment and User Guide](docs/Deployment.en.md) for deployment hardening and revocation procedures.

### Coordinated disclosure

Coordinate public disclosure with the maintainer until a fixed release is available for affected deployments. After release, technical details may be published only if they exclude active secrets, personal information, and material that would directly enable attacks on school devices.
