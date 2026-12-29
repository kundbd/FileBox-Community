# 参与文件盒子

可以用中文或英文提交 Issue 和 Pull Request。修正一条翻译、附上能复现错误的小样本生成步骤，都是有用的贡献。

## 从问题开始

1. 查找[已有 Issue](https://github.com/kundbd/FileBox-Community/issues)。安全问题请看 [SECURITY.md](SECURITY.md)。
2. 说明版本、Windows 版本、文件格式、操作步骤、预期和实际结果。界面问题请加上主题和显示缩放。
3. 用无个人信息的文件构造最小例子。分享日志前，移除文件名、路径、设备名、凭据和密码。请勿上传业务文档或不明程序。

## 修改与验证

按[构建指南](docs/BUILD.md)从 `main` 建一个主题分支。一个 PR 尽量只解决一类问题。

- 文件操作先写能复现错误的测试，再验证成功、冲突、取消、占用与异常恢复。新格式请用另一个实现交叉读取。
- 保持本地功能可断网运行。不加遥测、远程配置、广告、账号或商业用量判断。
- 修改界面时同时维护三份 `src/UnZipTool.App/Localization/Strings.*.xaml`。检查格式占位符、键盘操作、深浅配色和不同缩放。
- 不提交编译输出、真实用户数据、签名材料、缓存或第三方安装包。新增依赖要说明必要性，更新锁文件、第三方声明以及受影响的打包清单。
- 提交前运行 Debug 和 Release 测试。说明运行过哪些命令，哪些环境没有验证。不要用删除断言、跳过失败用例或硬编码结果掩盖错误。

提交者应有权贡献相应内容。原创贡献按项目 [MIT 许可](LICENSE)分发，引用第三方材料时保留原许可和出处。

## English

Issues and pull requests in English are welcome. Start with the [build guide](docs/BUILD.md) and a branch from `main`. Include a small synthetic example, a regression test, commands and actual results. Tell reviewers what remains untested.

Keep local features offline. Check cancellation and conflicting output paths. Update all three translations for UI changes. Include licenses for dependencies, and contribute only material you can distribute. Original contributions use MIT. Please use [private reporting](SECURITY.md) for vulnerabilities.
