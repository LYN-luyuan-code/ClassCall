# 参与 ClassCall / Contributing to ClassCall

[简体中文](#简体中文) | [English](#english) | [中文首页](README.md) | [English home](README.en.md)

## 简体中文

感谢你关注 ClassCall。提交问题、文档建议或代码前，请先阅读本指南和[安全政策](SECURITY.md)。

### 许可证与提交授权

本仓库目前未授予开源许可证，作者保留全部权利。本指南只说明协作流程，不授予复制、修改、分发或派生本仓库内容的许可。

- Bug 报告和不包含敏感信息的功能建议可以通过仓库 Issue 提交。
- 准备代码或大篇幅文档改动前，请先联系仓库所有者，确认该贡献会被接收，并取得适用贡献条款和必要的书面授权。
- 不要提交无权提供的代码、素材、学校内部资料、个人信息、商业机密或许可证不兼容的第三方内容。
- 提交者应能够说明其提交内容的来源和权利状态；维护者可能要求单独的授权或贡献协议。

未经明确授权的拉取请求可能会在不评审代码内容的情况下关闭。

### 开发环境

基础工具：

- Git；
- .NET 8 SDK（仓库 `global.json` 基线为 `8.0.100`，并采用 `latestFeature` 滚动规则）；
- Node.js 20 或更高版本及 npm；
- PowerShell 7（命令为 `pwsh`）；
- 进行完整教室端人工验收时，需要 Windows 和 ClassIsland 2.1.x。

首次还原依赖：

```powershell
npm ci --prefix src/ClassCall.OfficeWeb
dotnet restore ClassCall.sln
```

不要提交本机数据目录、密钥、数据库、日志、`node_modules/`、临时构建目录或未经要求的发布产物。

### 构建与测试

从仓库根目录运行完整验证：

```powershell
pwsh ./scripts/verify.ps1
```

该脚本会依次安装并构建 WebUI、还原 .NET 依赖、运行协议和办公室端测试，再编译教室插件与办公室服务器。

需要单独检查时可运行：

```powershell
npm run typecheck --prefix src/ClassCall.OfficeWeb
npm run build --prefix src/ClassCall.OfficeWeb
dotnet test tests/ClassCall.Protocol.Tests/ClassCall.Protocol.Tests.csproj -c Release
dotnet test tests/ClassCall.OfficeServer.Tests/ClassCall.OfficeServer.Tests.csproj -c Release
```

生成正式 Windows x64 包会执行完整验证并重建 `release/` 中的交付物：

```powershell
pwsh ./scripts/package-windows.ps1
```

仅为开发或普通拉取请求验证时，不需要提交 `release/` 目录；只有维护者准备发行版时才应重新打包。

### 修改原则

- 一个改动解决一个明确问题，避免混入无关重构或整仓格式化。
- 为协议、队列、鉴权、限速、持久化或输入校验的行为变化补充自动化测试。
- 保持 C# 可空引用检查和 TypeScript 类型检查通过；不要静默吞掉异常或在日志中输出令牌、PIN 和个人信息。
- 保持教室与办公室协议向后兼容；确需破坏性变更时，先说明迁移和回滚方案。
- UI 变更应验证手机、键盘操作、1280×720、1920×1080 和 Windows 125%/150% 缩放。
- 用户可见行为发生变化时，同步更新中英文 README、部署说明、需求与验收基线和本更新日志中的适用部分。
- 新增或升级依赖时说明理由，提交对应锁定文件，并检查安全公告与许可证兼容性。

安全漏洞不要使用公开 Issue 或普通拉取请求报告，请遵循[安全政策](SECURITY.md)。

### 提交信息规范

提交信息使用简洁的命令式标题，推荐采用以下前缀：

- `feat:` 新功能；
- `fix:` Bug 修复；
- `docs:` 仅文档；
- `test:` 测试；
- `refactor:` 不改变外部行为的重构；
- `build:` 构建、依赖或打包；
- `chore:` 其他维护工作。

例如：

```text
fix: prevent duplicate classroom delivery after restart
docs: clarify pairing PIN refresh behavior
```

标题使用中文或英文均可，但应说明“做了什么”；需要正文时重点解释“为什么”和兼容性影响。每个提交保持单一逻辑目的，不要提交密钥或个人信息。

### 拉取请求清单

取得维护者授权并准备拉取请求后，请确认：

- [ ] 已关联或说明要解决的问题和范围；
- [ ] 已描述用户可见变化、风险和回滚方式；
- [ ] 已运行 `pwsh ./scripts/verify.ps1`，或明确列出未运行的检查及原因；
- [ ] 已为新行为补充测试；
- [ ] 已同步适用的中英文文档；
- [ ] 未包含敏感数据、无关生成文件或不明来源内容；
- [ ] 涉及 UI 时已说明验证过的尺寸、缩放和输入方式。

## English

Thank you for your interest in ClassCall. Before opening an issue, suggesting documentation changes, or preparing code, read this guide and the [Security Policy](SECURITY.md).

### License and contribution authorization

This repository currently grants no open-source license. All rights are reserved. This guide describes a collaboration workflow only; it does not grant permission to copy, modify, distribute, or create derivative works from repository content.

- Bug reports and feature suggestions that contain no sensitive information may be submitted through repository issues.
- Before preparing code or substantial documentation changes, contact the repository owner to confirm that the contribution will be accepted and to obtain the applicable contribution terms and any required written authorization.
- Do not submit code or assets you have no right to provide, internal school material, personal information, trade secrets, or third-party content with incompatible terms.
- Contributors must be able to explain the source and rights status of submitted material. The maintainer may require separate authorization or a contribution agreement.

Pull requests prepared without explicit authorization may be closed without a code review.

### Development environment

Base tools:

- Git;
- .NET 8 SDK (the repository baseline in `global.json` is `8.0.100` and uses the `latestFeature` roll-forward policy);
- Node.js 20 or later and npm;
- PowerShell 7 (`pwsh`);
- Windows and ClassIsland 2.1.x for full manual acceptance of the classroom plugin.

Restore dependencies for the first time:

```powershell
npm ci --prefix src/ClassCall.OfficeWeb
dotnet restore ClassCall.sln
```

Do not commit local data directories, keys, databases, logs, `node_modules/`, temporary build directories, or unrequested release artifacts.

### Build and test

Run the complete verification from the repository root:

```powershell
pwsh ./scripts/verify.ps1
```

The script installs and builds the WebUI, restores .NET dependencies, runs protocol and office-server tests, and then builds the classroom plugin and office server.

For focused checks, run:

```powershell
npm run typecheck --prefix src/ClassCall.OfficeWeb
npm run build --prefix src/ClassCall.OfficeWeb
dotnet test tests/ClassCall.Protocol.Tests/ClassCall.Protocol.Tests.csproj -c Release
dotnet test tests/ClassCall.OfficeServer.Tests/ClassCall.OfficeServer.Tests.csproj -c Release
```

Creating the official Windows x64 packages runs the full verification and rebuilds the deliverables under `release/`:

```powershell
pwsh ./scripts/package-windows.ps1
```

Ordinary development and pull-request verification do not require committing the `release/` directory. It should be repackaged only by a maintainer preparing a release.

### Change principles

- Keep each change focused on one defined problem; avoid unrelated refactors or repository-wide formatting.
- Add automated tests for behavioral changes to the protocol, queues, authorization, rate limiting, persistence, or input validation.
- Keep C# nullable-reference checks and TypeScript type checks passing. Do not silently swallow exceptions or log tokens, PINs, or personal information.
- Preserve classroom/office protocol compatibility. If a breaking change is necessary, explain migration and rollback first.
- Validate UI changes on phones, with keyboard input, at 1280×720 and 1920×1080, and at 125%/150% Windows display scaling.
- When user-visible behavior changes, update the applicable Chinese and English READMEs, deployment guides, requirements baseline, and this changelog.
- Explain new or upgraded dependencies, commit the relevant lock file, and review security advisories and license compatibility.

Do not report security vulnerabilities through a public issue or ordinary pull request. Follow the [Security Policy](SECURITY.md).

### Commit-message convention

Use a concise imperative subject. The following prefixes are recommended:

- `feat:` new functionality;
- `fix:` bug fix;
- `docs:` documentation only;
- `test:` tests;
- `refactor:` restructuring without external behavior changes;
- `build:` build, dependency, or packaging changes;
- `chore:` other maintenance work.

Examples:

```text
fix: prevent duplicate classroom delivery after restart
docs: clarify pairing PIN refresh behavior
```

The subject may be in Chinese or English, but it should state what changed. When a body is needed, focus on why and on compatibility effects. Keep each commit to one logical purpose, and never commit secrets or personal information.

### Pull-request checklist

After receiving maintainer authorization and preparing a pull request, confirm that:

- [ ] the problem and intended scope are linked or explained;
- [ ] user-visible behavior, risks, and rollback are described;
- [ ] `pwsh ./scripts/verify.ps1` has passed, or skipped checks and reasons are listed;
- [ ] tests cover new behavior;
- [ ] applicable Chinese and English documentation is updated;
- [ ] no sensitive data, unrelated generated files, or material of unknown origin is included;
- [ ] UI changes list the tested sizes, scaling factors, and input methods.
