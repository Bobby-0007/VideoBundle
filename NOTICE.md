# Third-Party Notices

VideoBundle is licensed under the MIT License (see [LICENSE](LICENSE)). This
project also uses the following third-party software.

## BBDown

- Project: [nilaoda/BBDown](https://github.com/nilaoda/BBDown)
- Version: 1.6.3
- License: MIT License, Copyright (c) 2020 nilaoda
- Full license text: [licenses/BBDown-LICENSE.txt](licenses/BBDown-LICENSE.txt)
- How it is used: Bilibili download engine. The unmodified BBDown executable
  distributed by the upstream project is bundled as
  `src/VideoBundle/engine/VideoBundle.Downloader.exe` and invoked as a separate
  process. The file was renamed for bundling convenience; its original product
  metadata still identifies it as BBDown.

## QRCoder

- Project: [codebude/QRCoder](https://github.com/codebude/QRCoder)
- Version: 1.6.0 (NuGet package `QRCoder`)
- License: MIT License, Copyright (c) 2013-2025 Raffael Herrmann and
  Copyright (c) 2024-2025 Shane Krueger
- Full license text: [licenses/QRCoder-LICENSE.txt](licenses/QRCoder-LICENSE.txt)
- How it is used: generates the Bilibili login QR code bitmap at runtime.

## FFmpeg (redistributed in Windows release packages)

- Project: [FFmpeg](https://ffmpeg.org/)
- Build: FFmpeg 9.0.2 essentials build from [GyanD](https://www.gyan.dev/ffmpeg/builds/)
- Archive: `https://github.com/GyanD/codexffmpeg/releases/download/9.0.2/ffmpeg-9.0.2-essentials_build.zip`
- Archive SHA-256: `60f467265b1e312373dbcd92200c2618a74850f98d3d078e94296bb3fa2047ba`
- License: the selected build reports GPL-enabled configuration; the full GPLv3 text is [licenses/FFmpeg-GPLv3.txt](licenses/FFmpeg-GPLv3.txt), with build details in [licenses/FFMPEG-NOTICE.txt](licenses/FFMPEG-NOTICE.txt) and [FFmpeg legal information](https://ffmpeg.org/legal.html).
- Corresponding source: [FFmpeg 9.0.2 source release](https://ffmpeg.org/releases/ffmpeg-9.0.2.tar.xz); build scripts and upstream source: [GyanD/codexffmpeg](https://github.com/GyanD/codexffmpeg), [FFmpeg/FFmpeg](https://github.com/FFmpeg/FFmpeg).
- How it is used: started as a separate process for media probing, muxing, audio extraction, frame capture, scene detection, and audio slicing.

The source repository does not commit the binary. `tools/fetch-ffmpeg.ps1` retrieves the pinned archive; the Windows release workflow runs it before publishing.

## CrispASR

- Project: [CrispStrobe/CrispASR](https://github.com/CrispStrobe/CrispASR)
- Version: v0.8.61 (Windows x86_64 CPU build)
- License: MIT License, Copyright (c) 2023-2026 The ggml authors and
  Copyright (c) 2020-present Silero Team
- Full license text: [licenses/CrispASR-LICENSE.txt](licenses/CrispASR-LICENSE.txt)
- Third-party components: [licenses/CrispASR-THIRD_PARTY_NOTICES.txt](licenses/CrispASR-THIRD_PARTY_NOTICES.txt)
- How it is used: bundled local speech recognition engine
  (`asr/crispasr.exe`, `asr/openblas.dll`) invoked as a separate process with
  the `cohere_v2` backend. The release archive contains the unmodified upstream
  Windows x86_64 CPU binaries; its archive SHA-256 is
  `35DCB2920A5B0F8F2F9C4F70245BAA3BA02B3AD67658E6415273898BB9AE7DEE`.

## Cohere Transcribe 2 Nano (GGUF Q4_K)

- Model: [cstr/cohere-transcribe-2.0-nano-GGUF](https://huggingface.co/cstr/cohere-transcribe-2.0-nano-GGUF)
  (`cohere-transcribe-2-nano-q4_k.gguf`)
- Model family: Cohere Transcribe 2 Nano (`cohere-transcribe-v2`)
- License: Apache License 2.0; full text in
  [licenses/Cohere-Transcribe-2-NANO-LICENSE.txt](licenses/Cohere-Transcribe-2-NANO-LICENSE.txt)
- File SHA-256: `8371A9B6F043166D2775094DE78BF070F949959ABB5739BE247C5300B8DEB3B6`
- How it is used: bundled speech recognition model
  (`asr/cohere-transcribe-2-nano-q4_k.gguf`, about 271 MB), loaded by CrispASR
  in a separate process.

The source repository does not commit the ASR binaries or model. `tools/fetch-asr.ps1` retrieves the pinned CrispASR archive and GGUF model; the Windows release workflow runs it before publishing.

## External dependencies (not redistributed)

These tools are not included in this repository. Users install or configure them separately; their own licenses apply.
- **Microsoft Edge** — opens the Douyin web login window for QR-code sign-in.

## Trademarks

Bilibili, Douyin, and their logos are trademarks of their respective owners.
This project is an independent utility and is not affiliated with or endorsed
by Bilibili, Douyin, or the BBDown project.
