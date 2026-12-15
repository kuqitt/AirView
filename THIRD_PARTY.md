# 第三方组件与对应源码

以下说明对应 AirView 悦投 **1.2.0 · Windows x64**。独立主程序的 [非商业许可](LICENSE) 不改变下列组件的授权，也不限制单独使用、修改或分发 GPL 接收器。原作者和贡献者保留各自权利。本文中的包内路径从解压后的 `AirView.exe` 所在目录算起。

## 获取对应源码

| 需要的内容 | 位置 |
| --- | --- |
| 悦投主程序、构建工具、文档 | [v1.2.0 代码](https://github.com/kuqitt/AirView/tree/v1.2.0) · [源码 ZIP](https://github.com/kuqitt/AirView/archive/refs/tags/v1.2.0.zip) |
| UxPlay 上游源码、修改、构建材料 | [Windows 便携包](https://github.com/kuqitt/AirView/releases/download/v1.2.0/AirView-1.2.0-Win11-x64.zip) 内的 `receiver/source/`，包括原始 `uxplay.zip`、五个补丁、图标、资源文件、软件包清单及构建脚本。 |
| 接收器运行库源码、MSYS2 打包脚本和补丁 | [同版接收器依赖源码包](https://github.com/kuqitt/AirView/releases/download/v1.2.0/AirView-1.2.0-receiver-sources.zip)，或按 `receiver/licenses/packages.json` 中每项的 `sourceUrl` 从 [MSYS2](https://repo.msys2.org/mingw/sources/) 单独下载。 |

**普通用户只需下载安装包或 Windows 便携包。** 如果要核对某个 DLL，在 `receiver/licenses/packages.json` 搜索它的文件名。`files` 列出实际分发文件，`version`、`license` 是 MSYS2 的包元数据，`url` 和 `sha` 对应原始二进制软件包及其 SHA-256，`sourceUrl` 对应源码包。多个二进制包可能来自同一源码；此版 98 个运行包对应 95 个源码包。不同版本请使用各自[发布页](https://github.com/kuqitt/AirView/releases)的附件和清单。如果某份源码无法下载，请在[项目问题区](https://github.com/kuqitt/AirView/issues)注明版本与包名。

## 独立 AirPlay 接收器

`receiver/AirView 悦投.exe` 基于 [FDH2/UxPlay 1.74 Experimental](https://github.com/FDH2/UxPlay/tree/5f22d59de902a3ce41c24ad76780ae5b97a53ce1)，按 [GNU GPLv3](docs/licenses/GPL-3.0.txt) 分发。桌面程序以命令行启动独立进程，通过标准输入、输出交换控制命令和状态事件，通过 Windows 本机共享内存读取解码后的镜像画面。接收器可独立编译、替换，不要求使用悦投的发布签名。

kuqitt 在 2026-12-13 和 2026-12-14 修改了以下部分。

- `events.patch` 处理 Windows 生命周期、播放事件和本地配对。`network.patch` 指定局域网发现使用的网卡。`geometry.patch` 上报画面尺寸。
- `pairing.patch` 处理首次配对的跨连接验证码、手动显示和过期失效。
- `frames.patch` 在 Windows 上增加可选的共享内存视频输出、画面错误事件和本机音量控制。

对 `uxplay.cpp`、`renderers/` 的修改及自有接收器构建文件采用 GPL-3.0-or-later。对 `lib/` 下 LGPL 文件的修改沿用 [LGPL-2.1-or-later](docs/licenses/LGPL-2.1.txt)。构建使用的 `AirView.ico` 也可按 GPL-3.0-or-later 使用。

上游作者及来源见 [UxPlay README](https://github.com/FDH2/UxPlay/blob/5f22d59de902a3ce41c24ad76780ae5b97a53ce1/README.md) 和各源码文件，包括 RPiPlay、ShairPlay、PlayFair、AirplayServer、内置 mDNS 和 llhttp。后者采用 MIT 许可，Copyright Fedor Indutny, 2018。随包保留 `receiver/UxPlay-LICENSE.txt`、`receiver/llhttp-LICENSE.txt` 及上游源文件中的声明。

在 Windows x64 安装 Node.js 24 或更高版本、Git、curl 和支持 Zstandard 的 bsdtar 后，可在仓库根目录运行 `npm run receiver`。仅有便携包时，在解压目录中运行：

```powershell
Set-Location receiver/source
node compile.mjs --force
```

构建脚本会准备已锁定的 MSYS2 工具和库，校验下载包、解开 UxPlay 原始源码、应用补丁后生成 `dist/receiver/`。要复用已附的 UxPlay 源码，将 `uxplay.zip` 放到相对于 `receiver/source/` 的 `../.cache/receiver/` 目录。重建媒体库时，请解开相应 `.src.tar.zst`，参照其中的 `PKGBUILD` 和 [MSYS2 构建指南](https://www.msys2.org/dev/building-packages/) 在 UCRT64 环境构建。

## 安卓镜像组件

Windows 包内的 `phone/AirView-Android.apk` 与官网、GitHub 提供的同版安卓安装包完全相同。安卓版源码和构建脚本见[同版源码中的 android 目录](https://github.com/kuqitt/AirView/tree/v1.2.0/android)。

- `receiver/AndroidPlayer.exe` 是独立的 [GPL-3.0-or-later](docs/licenses/GPL-3.0.txt) 解码程序。它通过管道接收已批准的音视频，复用下方的 GStreamer 和 FFmpeg 运行库，通过本机共享内存输出画面。源码和构建脚本为 `receiver/source/android.c`、`receiver/source/android.mjs`。在仓库运行 `npm run receiver`，或在便携包的 `receiver/source` 中运行 `node android.mjs` 重建。允许按 GPL 条款修改和替换。
- 悦投 Android 客户端使用 [ZXing core 3.5.3](https://github.com/zxing/zxing/tree/zxing-3.5.3/core) 在手机本地解码二维码。ZXing 和通知所用 Google Material Icons 位图按 Apache-2.0 许可提供。APK 的 `assets/` 中附有 `NOTICE.txt`、`Apache-2.0.txt` 和悦投自有代码许可。
- USB 镜像按用户操作从 [Genymobile 官方发行页](https://github.com/Genymobile/scrcpy/releases/tag/v5.1) 下载独立的 scrcpy 5.1 Windows x64 工具包，未随悦投分发。scrcpy 采用 [Apache-2.0](https://github.com/Genymobile/scrcpy/blob/v5.1/LICENSE)，ADB、媒体库等按各自上游许可使用。详见 [USB 组件说明](docs/usb.md)。

## 媒体运行库

| 组件 | 此版所用许可和来源 |
| --- | --- |
| [GStreamer](https://gstreamer.freedesktop.org/) 1.28.10、gst-libav 与插件 | MSYS2 包标注 LGPL-2.1-or-later。插件调用的外部库另有各自条款。 |
| [FFmpeg](https://ffmpeg.org/) 9.1-2 | 此版 MSYS2 构建标注 **GPL-3.0-or-later**。包括 `avcodec`、`avfilter`、`avformat`、`avutil`、`swresample` 和 `swscale`。 |
| [OpenSSL](https://openssl-library.org/) 4.1.1、GLib、libplist、GCC 运行库等 | OpenSSL 为 Apache-2.0；GLib 和 libplist 库使用 LGPL；GCC 运行库附带 GCC Runtime Library Exception。各文件以其原始声明为准。 |
| libass、libtheora、libvorbis、libvpx、opencore-amr、zimg、p11-kit | 另附 [媒体组件声明](docs/licenses/media-notices.txt) 和 [p11-kit 声明](docs/licenses/p11-kit.txt)，来自相应版本的 MSYS2 源码包。 |

其他许可证及版权、专利声明见 `receiver/licenses/`，包括 GPL 2.0、3.0 和 LGPL 2.0、2.1、3.0。使用者可按适用许可替换动态链接库、修改接收器并调试这些修改；悦投自有许可不限制这些权利。上述开源许可本身不代表任何编解码专利、商标或媒体内容授权。

This software is based in part on the work of the Independent JPEG Group.

This software is based in part on the work of the FreeType Team. Portions of this software are copyright © 1996–2026 The FreeType Project (https://freetype.org). All rights reserved.

## 桌面界面和图标

| 组件 | 许可与随包文件 |
| --- | --- |
| [React、React DOM](https://github.com/facebook/react) 19.3.1、Scheduler 0.28.0 | MIT，见 `ThirdPartyNotices.txt`。 |
| [qrcode](https://github.com/soldair/node-qrcode) 1.5.4、[dijkstrajs](https://github.com/tcort/dijkstrajs) 1.0.3 | MIT，见 `ThirdPartyNotices.txt`。 |
| [hls.js](https://github.com/video-dev/hls.js) 1.7.5 | Apache-2.0，见 `ThirdPartyNotices.txt` 和 `icons/LICENSE.txt` 中的 Apache 许可全文。预构建模块还包含 [DASH、vtt.js、eventemitter3、url-toolkit 和 SVTA 等声明](docs/licenses/hls-notices.txt)。 |
| [Microsoft.Web.WebView2 SDK](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4370.26) | Core、WinForms、Loader 文件按 SDK 随附的 `WebView2-LICENSE.txt` 和 `WebView2-NOTICE.txt` 分发。另由系统提供的 WebView2 Runtime 和 .NET Framework 适用微软各自的条款。 |
| LucidePNG、Lucide、Feather 和 Google Material Icons | ISC、MIT 和 Apache-2.0。原始 PNG 与逐项来源见 [视觉素材记录](ASSETS.md)，解压目录下的 `lucide/` 和 `icons/` 保留许可与来源清单。 |

Windows 安装向导使用 [Inno Setup 7.1.1](https://github.com/jrsoftware/issrc/releases/tag/is-7_1_1) 及其随附的[简体中文翻译](https://github.com/jrsoftware/issrc/blob/is-7_1_1/Files/Languages/ChineseSimplified.isl)。版权与使用条款见 [Inno Setup License](https://github.com/jrsoftware/issrc/blob/is-7_1_1/license.txt)。

构建、测试工具的版本和许可可从 [npm 锁定清单](https://github.com/kuqitt/AirView/blob/v1.2.0/package-lock.json) 及各工具的发行包中查阅。重新分发时，请按所使用组件的条款保留声明并提供匹配的对应源码。
