# 安全问题 / Security policy

当前重点维护 `main` 和最新的社区预览版。旧预览版不会单独回补修复。这里没有承诺固定的响应时限。

## 私下报告

请使用 GitHub 的[私下报告漏洞](https://github.com/kundbd/FileBox-Community/security/advisories/new)功能。若入口不可用，可以创建仅要求维护者开启私密通道的 Issue，先不要贴出漏洞细节。

请提供受影响的版本、Windows 和运行时版本、影响范围、最小复现步骤，以及如何判断修复有效。使用合成数据和独立空目录。请不要发送密码、真凭据、客户文件、含用户名的路径或未清理的日志。

路径逃逸、未经确认的覆盖或删除、意外联网、密码泄露和自动执行包内程序，都值得私下报告。在修复前请避免公开可利用的细节。

## 使用注意

- 归档校验能帮助发现部分损坏，无法证明来源安全。仅运行可信来源的可执行文件，自解压包也一样。
- 处理陌生归档时，选择独立的新目录。保留原件和分卷，先验证结果再清理。不要对同一目录同时运行多个写入程序。
- 只监控可信输入目录。打开外部程序和文档时，其宏、外部链接和网络策略由相应软件管理。
- 当前发布包未签名。请核对发行页和 SHA-256。若来源或校验有疑问，请停止运行。

## English

Maintenance focuses on `main` and the most recent Community preview. Earlier previews do not receive separate fixes. No response time is guaranteed.

[Report a vulnerability privately on GitHub](https://github.com/kundbd/FileBox-Community/security/advisories/new). If unavailable, request a private channel in an issue without disclosing the vulnerability. Include versions, impact, reproduction steps with synthetic inputs, and a way to verify a fix. Omit secrets, personal paths and real user documents.

Treat unexpected file writes, deletion, code execution, disclosure and network traffic as security issues. Verify downloads, retain the originals and use a fresh directory for untrusted input. Checksums alone cannot establish trust. Only run trusted self-extracting programs.
