# ClassCall 更新日志 / Changelog

[简体中文](#简体中文) | [English](#english) | [中文首页](README.md) | [English home](README.en.md)

本文件记录 ClassCall 每个版本对使用者可见的重要变化。英文内容位于同一版本的中文内容之后。

This file records notable user-visible changes in each ClassCall release. The English entry follows the Chinese entry for the same version.

## 简体中文

### 0.1.0 - 2026-07-22

初始发行版本。

#### 新增

- 提供适用于 ClassIsland 2.1.x 的教室端插件，以及 Windows x64 办公室服务器。
- 教室端支持可编辑设备名称、稳定设备 ID、本机 IP 与端口展示，以及四位永久配对码。
- 配对码手动刷新需要二次确认；已配对服务器可逐个撤销，配对成功后使用长期令牌和 TLS 证书指纹固定。
- 实现“遮罩提醒 → 正文提醒”两阶段流程，支持 ClassIsland TTS、默认或本地自定义提示音。
- 提供一般、重要、紧急、立即执行四种权重，以及绿、蓝、黄、红色波浪/涟漪强提醒特效。
- 办公室 WebUI 无需教师账号；每个浏览器可独立选择发送身份或无身份客观叫号。
- 支持动态增加班级、多选目标、搜索和在线筛选、预置模板、动态字段以及完全自定义正文。
- 提供真实投递回执、SQLite 持久化待发送队列、事件过期控制和教室端持久化去重。
- 管理功能限制为办公室主机本机访问，并为配对、叫号和管理接口增加输入校验及限速。
- 提供 Windows x64 自包含发布包、ClassIsland `.cipx` 安装包、SHA-256 校验文件及中英文部署文档。

## English

### 0.1.0 - 2026-07-22

Initial release.

#### Added

- Added a classroom plugin for ClassIsland 2.1.x and a Windows x64 office server.
- Added an editable classroom name, stable device ID, local IP and port display, and a persistent four-digit pairing PIN.
- Pairing-PIN refresh requires confirmation. Paired servers can be revoked individually, and successful pairing switches to a long-lived token with TLS certificate fingerprint pinning.
- Added the two-stage **Mask → Body** notification flow with ClassIsland TTS and either the default or a local custom alert sound.
- Added Normal, Important, Urgent, and Immediate severities with green, blue, yellow, and red wave/ripple strong-attention effects.
- Added an account-free office WebUI where each browser independently selects a sender identity or an objective call without identity.
- Added dynamic classroom expansion, target multi-select, search and online filtering, presets, dynamic fields, and fully custom message text.
- Added real delivery receipts, a persistent SQLite outbox, event expiry, and persistent classroom-side deduplication.
- Restricted administration to local access on the office host and added validation and rate limiting to pairing, calling, and administration endpoints.
- Added a self-contained Windows x64 package, ClassIsland `.cipx` package, SHA-256 checksums, and Chinese and English deployment guides.
