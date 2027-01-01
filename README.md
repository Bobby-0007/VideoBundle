<div align="center">

<img src="./doc/images/hero.svg" width="100%" alt="VideoBundle：把视频变成 AI 能读懂的图文套件">

# VideoBundle

**粘贴一个视频链接，得到一份 AI 能读懂的图文套件：逐句旁白、时间码、原声切片和关键画面。**

[快速开始](#快速开始) · [适合哪些视频](#适合哪些视频) · [输出什么](#输出什么) · [从源码构建](#从源码构建) · [许可证](#许可证)

</div>

## 演示视频

<div align="center">
<video src="https://github.com/user-attachments/assets/c05f6161-c829-4935-b615-d112cd8725db" controls muted width="100%"></video>
</div>

*从一条视频链接，到 AI 能读懂的图文套件（86 秒）。如果播放器未加载，可[直接下载 MP4](<./doc/media/videobundle-promo-v9f-1080p.mp4>)。*

## 它解决什么问题

很多视频工具把内容压成一段摘要。但教程、配置演示和工作流视频真正有价值的部分，往往在摘要里最先被丢掉：

- 这句话是在第几分钟说的；
- 说话时画面里是哪个菜单、节点、参数或文件；
- 先做什么，后做什么；
- 哪些信息来自旁白，哪些只能从画面确认；
- AI 不确定时，应该回到原视频的哪个时间点继续看。

VideoBundle 把这些证据留在同一条时间线上。它不只给出“视频大概说了什么”，而是整理出一份能定位、核对、继续执行的工作资料。

## 实际界面

![VideoBundle 主界面：粘贴 B 站或抖音链接，读取视频信息并选择解析模式](./doc/images/screenshot-main.png)

*粘贴链接，读取信息，选择「解析文件」「解析文件 + 视频」或「只要视频」。*

![VideoBundle 读取抖音视频：粘贴抖音链接后读取标题、作者、时长与清晰度](./doc/images/screenshot-douyin.png)

*读取抖音视频示例；抖音扫码登录在「设置」里通过 Edge 小窗完成。*

## 适合哪些视频

- **软件与工作流教程**：有明确步骤、界面操作、节点连接或参数配置的视频，例如本地生图、视频生成、模型部署。
- **配置与排障演示**：涉及命令、配置文件、报错处理和验证方法的视频。
- **长视频与系列课程**：需要完整上下文，不想依赖平台简介或简短摘要的内容。
- **知识讲解与访谈**：有清晰旁白，希望按时间点回查原话和画面的视频。

不太适合没有旁白的纯音乐、纯风景，以及只需要一句简介的短视频——没有可转写的语音时，文字时间线会不完整。

## 输出什么

解析完成后，输出目录里是一套可以直接交给 AI 阅读的文件：

```text
AI套件_BVxxxxxxxxxx/
├── bundle.md              # 主阅读入口：简介、逐句时间线、关键画面引用
├── manifest.json          # 句子、截图、音频的对应关系
├── sentences.json         # 完整识别文字与起止时间
├── frames/                # 关键画面截图
├── audio/                 # 每句旁白对应的原声切片
├── 复刻任务书.md         # 可选：按视频逐步复刻的任务书
└── video.mp4              # 可选：解析文件 + 视频时保留
```

`bundle.md` 里的时间线把文字、画面和声音对在一起，例如：

```text
00:12 [00:12–00:19] 先打开设置，选择清晰度，再粘贴链接。
00:14 → frames/frame_014.jpg
```

AI 可以先读 `bundle.md`；遇到术语、参数或操作不确定的地方，再看对应截图、听 `audio/seg_...m4a`，或者回到原视频确认。

**可选能力：**

- **解析文件**：生成文字、截图和逐句音频，不保留原视频。
- **解析文件 + 视频**：额外保留 `video.mp4`，方便回看。
- **生成复刻任务书**：在保留原视频的基础上，生成 `复刻任务书.md`，把步骤、参数、顺序和验证要求整理成 AI 可执行的复刻入口。
- **只要视频**：只下载视频文件，不生成文字和截图。

## 快速开始

### 使用 Windows 发布包

1. 从项目的 [Releases 页面](https://github.com/Bobby-0007/VideoBundle/releases/latest) 下载 `VideoBundle-win-x64.zip`。
2. **完整解压**到普通文件夹，不要只复制 `VideoBundle.exe`。
3. 双击 `VideoBundle.exe`。
4. 粘贴 B 站或抖音视频链接，点击「读取」。
5. 选择「只要视频」直接下载，或选择「解析文件」「解析文件 + 视频」后点击「开始解析」。

发布包自带 FFmpeg、语音识别引擎 CrispASR v0.8.61 和 Cohere Transcribe 2 Nano 模型（约 271 MB）。语音识别在本机离线运行，不需要另装 Python、另下模型或改设备设置。

第一次生成文字、截图和复刻任务书时：

1. 粘贴链接并点击「读取」；
2. 选择「解析文件 + 视频」；
3. 需要逐步复刻说明时勾选「生成复刻任务书」；
4. 点击「开始解析」。

程序会调用包内的 `asr\crispasr.exe` 和 `asr\cohere-transcribe-2-nano-q4_k.gguf` 识别音轨，再切出逐句音频、抓取关键画面并写入资料包。`asr` 文件夹中的 `crispasr.exe`、`openblas.dll`、`cohere-transcribe-2-nano-q4_k.gguf` 缺一不可。

未登录 B 站时一般只能读取 480P；需要 1080P、高码率或 4K 时，在「设置」里扫码登录。抖音登录同样在设置里完成，需要本机安装 Microsoft Edge。

### 命令行

```powershell
.\VideoBundle.exe bundle "https://www.bilibili.com/video/BVxxxxxxxxxx/" "D:\VideoBundle" --guide
```

抖音链接也可以直接传入：

```powershell
.\VideoBundle.exe bundle "https://www.douyin.com/video/7000000000000000000" "D:\VideoBundle"
```

加 `--guide` 会保留原视频并额外生成复刻任务书；本程序不调用模型、不自动执行、不验证复刻结果，需交给外部 AI 或人工处理；不加时只生成基础解析文件。

## 系统要求与语音识别

- 面向 **Windows 10 / 11 x64**，界面使用 WPF。
- 发布包自带 FFmpeg 9.0.2、CrispASR v0.8.61 Windows x64 CPU 版和 Cohere Transcribe 2 Nano（GGUF Q4_K，283,641,920 字节）。
- B 站视频下载由独立的 `engine\VideoBundle.Downloader.exe` 完成；当前固定为 [nilaoda/BBDown](https://github.com/nilaoda/BBDown) 1.6.3（MIT License，核查时上游最新 Release）的未修改可执行文件，重命名后随发布包分发，不包含对 BBDown 源码的修改。站点接口变化可能导致下载失败；许可证见 `licenses/BBDown-LICENSE.txt`，来源说明见 [NOTICE.md](NOTICE.md)。
- 语音识别引擎为 [CrispStrobe/CrispASR](https://github.com/CrispStrobe/CrispASR) v0.8.61（MIT License），以未修改的上游 Windows x64 CPU 二进制随包分发；许可证见 `licenses\CrispASR-LICENSE.txt`。
- 语音识别模型来自 Hugging Face [cstr/cohere-transcribe-2.0-nano-GGUF](https://huggingface.co/cstr/cohere-transcribe-2.0-nano-GGUF) 的 `cohere-transcribe-2-nano-q4_k.gguf`（Cohere Transcribe 2 Nano，Apache-2.0，约 271 MB，文件 SHA-256 `8371A9B6F043166D2775094DE78BF070F949959ABB5739BE247C5300B8DEB3B6`）；许可证见 `licenses\Cohere-Transcribe-2-NANO-LICENSE.txt`，完整来源与第三方组件见 [NOTICE.md](NOTICE.md)。
- 语音识别固定使用 CrispASR 的 `cohere_v2` 后端和中文（`-l zh`），CPU-only；不提供模型选择、设备选择、GPU 加速或回退逻辑，也不启用 VAD、说话人分离或热词。抓帧采用基于字幕、场景切换与画面去重的启发式规则，不保证覆盖所有关键动作。
- 识别由独立进程完成，内存和耗时随 CPU、音频长度变化；30 秒 16 kHz 单声道样本在本机实测约 0.9 秒，长音频请预留足够时间和内存。
- Windows ARM64、32 位系统、macOS 和 Linux 不在支持范围内。

### 常见恢复方式

- 提示发布包不完整或语音识别启动失败：确认 `asr\crispasr.exe`、`asr\openblas.dll`、`asr\cohere-transcribe-2-nano-q4_k.gguf` 存在且未被杀毒软件隔离；重新完整解压发布包，不要只移动 `VideoBundle.exe`。
- 提示找不到 FFmpeg：确认 `tools\ffmpeg\bin\ffmpeg.exe` 存在；从源码运行时先执行 `tools\fetch-ffmpeg.ps1`。
- 需要重新获取语音识别文件：在仓库根目录运行 `tools\fetch-asr.ps1`，默认下载到 `src\VideoBundle\asr`。
- 日志停在「获取aid...」并返回 `412, Precondition Failed`：通常是 B 站风控拦截了不带 Cookie 的页面请求。当前版本会先把 `b23.tv` 等短链还原成完整地址；若仍提示 412，在「设置」里重新扫码登录 B 站或更新 Cookie。

## 仓库结构

目录参考 Microsoft PowerToys 的根目录布局整理：

```text
.
├── .github/workflows/   # CI：测试、拉取固定依赖、打包与发布
├── doc/images/          # README 主视觉、界面截图与视频封面
├── doc/media/           # README 演示视频
├── licenses/            # 第三方许可证全文
├── src/VideoBundle/     # WPF 主程序；asr/、engine/、tools/ffmpeg/ 为运行时目录
├── tests/               # 离线测试
├── tools/               # 获取依赖、测试、发布校验、源码清理
├── CONTRIBUTING.md
├── NOTICE.md            # 第三方组件来源、版本与许可证声明
├── SECURITY.md
├── LICENSE
└── README.md
```

## 从源码构建

需要 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)。在仓库根目录执行：

```powershell
.\tools\fetch-ffmpeg.ps1
.\tools\fetch-asr.ps1
dotnet publish src/VideoBundle/VideoBundle.csproj `
  -c Release `
  -r win-x64 `
  --self-contained true `
  -o dist/VideoBundle
```

`fetch-ffmpeg.ps1` 下载带 GPL 的 FFmpeg 9.0.2 共享构建；`fetch-asr.ps1` 下载并校验固定版本的 CrispASR 与 Cohere Transcribe 2 Nano 模型。源码仓库不提交这些大文件，发布包需要整包分发。GitHub Actions 在 Windows runner 先运行离线测试，再获取 FFmpeg 和语音识别文件，构建 self-contained x64 发布包，并检查运行文件、许可证、README 图片引用和隐私文件；版本标签构建通过后生成 Release 压缩包。

### 自动化测试与源码清理

测试只使用 PowerShell 与临时目录，不访问真实用户配置、不下载模型：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\test.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\verify-release.ps1 -ReleaseDir .\dist\VideoBundle
```

离线测试覆盖 PowerShell 语法、5 个 .NET 单元测试（设置加密/解密、抓帧分层、链接过滤等）、源码清理隔离测试、发布包必选文件/二进制头/模型头校验，以及缺失文件和隐私文件负例。它们不覆盖 GUI、真实平台下载或实际音频推理。

公开源码前可先预览清理，再将生成物移入仓库外的备份。工具保留源码下载组件和已下载的 ASR 运行时/模型，只移动构建目录、缓存、调试文件及源码旁的 FFmpeg：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\clean-source.ps1 -WhatIf
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\clean-source.ps1
```

清理结果会返回 `BackupDir`；其中的 `cleanup-manifest.json` 逐项记录原路径与备份路径，恢复时按记录移回。清理后如果 FFmpeg 或 ASR 文件被移动，重新运行对应的 `fetch-*.ps1`。不要将含本机路径或登录信息的诊断报告、设置备份、构建缓存加入公开仓库。

## 平台、登录与隐私

- B 站和抖音链接均可读取；部分内容需要平台登录或会员权限。
- 抖音扫码登录需要 Microsoft Edge。
- 设置文件位于 `%APPDATA%\VideoBundle\settings.json`，可能包含 Cookie，请勿提交到仓库或发送给他人。
- 视频下载和生成资料默认放在 Windows「视频」目录下的 `VideoBundle` 文件夹。
- 日志可能包含视频链接、电脑路径和错误信息；分享前请检查内容。

## 许可证

VideoBundle 自身使用 MIT 许可证，见 [LICENSE](LICENSE)。发布包包含独立进程运行的 GPL-enabled FFmpeg、nilaoda/BBDown 1.6.3（MIT，B 站下载引擎）、CrispASR（MIT）与 Cohere Transcribe 2 Nano 模型（Apache-2.0）；版本、来源和许可证见 [NOTICE.md](NOTICE.md) 与 `licenses/`。

Bilibili、抖音及相关标识属于各自权利人，本项目与这些平台没有隶属或背书关系。
