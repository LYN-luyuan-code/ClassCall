# ClassCall：ClassIsland 局域网叫号系统

[简体中文](README.md) | [English](README.en.md)

ClassCall 由一个 ClassIsland 教室端插件和一个 Windows 办公室服务器组成。老师不需要账号，在手机或电脑浏览器中选择发送身份、一个或多个班级、叫号模板和事件权重，即可向教室发起叫号。

当前版本为 `0.1.0`，面向 ClassIsland `2.1.x` / .NET 8。

## 系统结构

```text
老师手机/电脑  --HTTP 局域网-->  办公室 Windows 主机
                                         |
                                         +--TLS TCP--> 1 班 ClassIsland 插件
                                         +--TLS TCP--> 2 班 ClassIsland 插件
                                         +--TLS TCP--> 更多班级……
```

浏览器只访问办公室服务器，不会获取教室端长期令牌。设备、发送身份和模板都是动态列表，没有写死 3 个班的上限。

## 主要功能

### 教室端

- 在 ClassIsland 设置页显示本机 IP、端口、设备名称和稳定设备 ID。
- 随机四位数字配对码永不过期；手动刷新需要二次确认，且不影响已完成的配对。
- 首次配对后使用随机长期令牌，后续连接固定 TLS 证书指纹；PIN 连续错误会被限速和临时锁定。
- 严格按 ClassIsland 提醒 V2 的“遮罩 → 正文”顺序展示。
- 遮罩文字可使用 `{severity}`、`{sender}` 和 `{device}`；默认遮罩包含权重和发送身份。
- 遮罩和正文可分别设置显示时长、是否使用 ClassIsland TTS。
- 提示音可使用 ClassIsland 默认声音，也可选择教室电脑上的自定义音频文件。
- 最近事件持久化去重，避免网络重试或异常重启导致重复播放。

### 办公室端

- Windows x64 自包含单文件服务器，目标主机无需另装 .NET Runtime。
- 响应式 React + Fluent UI WebUI，支持多位老师同时使用手机、平板或电脑访问。
- 不创建老师账号；每个浏览器会话独立选择署名，也可使用“无身份客观叫号”。
- 支持多选教室、搜索、在线筛选、预置模板、动态字段和完全自定义正文。
- 一般/重要/紧急/立即执行分别对应绿/蓝/黄/红色提醒特效。
- 记录教室已接收、遮罩已显示、正文已显示、已完成、失败、过期等真实回执。
- SQLite 持久化配置、历史和待投递事件；服务器重启后会恢复未过期任务。
- 设备、发送身份和模板管理只允许在办公室主机本机回环地址访问。

## 快速开始

从 [GitHub Releases](https://github.com/LYN-luyuan-code/ClassCall/releases/latest) 下载最新版安装包。

普通部署者请直接阅读：

- [中文部署与使用说明](docs/部署与使用说明.md)
- [English deployment and user guide](docs/Deployment.en.md)

发布目录中的主要交付物：

- `ClassCall-ClassroomPlugin-0.1.0.cipx`：在每台教室电脑的 ClassIsland 中安装。
- `ClassCall-OfficeServer-0.1.0-win-x64.zip`：解压到办公室 Windows x64 主机后运行。
- `SHA256SUMS.txt`：用于校验上述交付物完整性。

## 相关文档

- [需求与验收基线](docs/需求与验收.md) / [Requirements and acceptance](docs/Requirements-and-Acceptance.en.md)
- [更新日志 / Changelog](CHANGELOG.md)
- [安全政策 / Security policy](SECURITY.md)
- [贡献指南 / Contributing guide](CONTRIBUTING.md)

## 项目结构

```text
src/
  ClassCall.Protocol/              教室与办公室共享的 TLS 帧协议
  ClassCall.ClassroomPlugin/       ClassIsland 2.1 教室端插件
  ClassCall.OfficeServer/          .NET 8 服务器、SQLite 与 API
  ClassCall.OfficeWeb/             React + Fluent UI 响应式网页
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

## 开发与构建

需要 .NET 8 SDK、Node.js 20+ 和 npm。首次运行会从 NuGet 和 npm 下载依赖。

```powershell
pwsh ./scripts/verify.ps1
```

生成 Windows x64 自包含发布包：

```powershell
pwsh ./scripts/package-windows.ps1
```

产物会写入 `release/`。具体行为和验收标准见 [需求与验收基线](docs/需求与验收.md)。

## ClassIsland 接入依据

实现以 ClassIsland 官方仓库和 2.1 插件 SDK 为准：

- [ClassIsland 官方仓库](https://github.com/ClassIsland/ClassIsland)
- [2.1.0.1 仓库内官方示例插件](https://github.com/ClassIsland/ClassIsland/tree/2.1.0.1/ClassIsland.ExamplePlugin)
- [插件开发环境](https://docs.classisland.tech/dev/get-started/development-plugins.html)
- [开始编写插件](https://docs.classisland.tech/dev/plugins/create-project.html)
- [插件入口类](https://docs.classisland.tech/dev/plugins/plugin-base.html)
- [发布与 `.cipx` 打包](https://docs.classisland.tech/dev/plugins/publishing.html)
- [从本地安装插件](https://docs.classisland.tech/app/plugin.html#%E4%BB%8E%E6%9C%AC%E5%9C%B0%E5%AE%89%E8%A3%85)
- [ClassIsland 提醒、TTS 与提醒优先级](https://docs.classisland.tech/app/notifications.html)

ClassIsland 1.x 与 2.x 插件不兼容，本插件不能安装到 1.x。

## 安全与边界

- 教师 WebUI 不要求登录，因此只能部署在可信校园局域网；禁止将办公室或教室端口映射到互联网。
- “立即执行”只打断本插件当前的非立即叫号，不抢占 ClassIsland 自身的上下课等内置提醒。
- 办公室端正常删除设备时会先联系教室端撤销授权；教室离线时不会假装撤销成功。
- “仅删除办公室记录”不会删除教室端的旧授权，之后必须在该教室插件中手动撤销。
- 修改教室插件监听端口后，需要重启 ClassIsland。
- 当前 Windows EXE 未使用商业 Authenticode 证书签名；运行前请核对 `SHA256SUMS.txt`。

## 许可证

本仓库目前未授予开源许可证；除适用法律另有规定外，作者保留全部权利。
