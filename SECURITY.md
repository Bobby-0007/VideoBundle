# 安全问题反馈

当前只维护主分支上的最新版本。

如果发现登录信息泄露、文件被写到意外位置等安全问题，请不要在公开讨论中贴出 Cookie、完整日志或可直接利用的细节。请通过 GitHub 仓库的 Security → Advisories 私下提交报告；若该功能不可用，再开一个不含敏感信息的 Issue，请维护者提供私下联系渠道。

报告尽量说明：

- 使用的版本或提交编号
- 复现步骤和出现的问题
- 可能受影响的内容
- 方便联系你的方式

登录 Cookie、抖音 Cookie 与 Token 保存在本机 `%APPDATA%\VideoBundle\settings.json`，写入时使用 Windows DPAPI（CurrentUser）加密，旧版明文仅用于迁移读取，损坏密文会清空并记录错误。提交日志或截图前，请检查 Cookie、视频链接中的登录参数和包含个人用户名的文件路径。

扫码登录使用隔离的临时 Edge profile、动态本机回环端口和精确的 `Origin: http://127.0.0.1:<port>`；不会使用 `--remote-allow-origins=*`。登录结束后会终止 Edge 进程树并删除临时 profile。
