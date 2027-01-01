# Contributing

感谢愿意改进 VideoBundle。提交 Issue 或 Pull Request 前请先看以下几点。

## 开发环境

- Windows 10/11 x64
- .NET 8 SDK
- FFmpeg 与 ASR 运行时/模型（`tools/fetch-ffmpeg.ps1`、`tools/fetch-asr.ps1` 下载）

## 本地构建

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\test.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\fetch-ffmpeg.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\fetch-asr.ps1
dotnet restore src/VideoBundle/VideoBundle.csproj
dotnet build src/VideoBundle/VideoBundle.csproj -c Release
```

## 提交规范

- 一个 PR 只处理一个主题，附上问题描述与验证步骤
- 不提交个人 Cookie、账号信息、`%APPDATA%\VideoBundle\settings.json`、构建产物（`bin/`、`obj/`）或带隐私的截图
- 修改第三方依赖或新增依赖时，同步更新 `NOTICE.md` 与 `licenses/`
- 涉及 B 站/抖音接口变化时，请在 PR 描述中写明测试链接、现象与日志（去掉 Cookie 与签名）

## 代码风格

- 使用 C# / WPF 当前项目风格，保持现有命名
- 用户可见文本使用中文
- 错误处理要让用户看到原因，不要静默吞掉异常
