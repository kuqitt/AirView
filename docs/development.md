# 从源码构建悦投

本仓库包含 Windows 和 Android 客户端、配套接收器及应用文档。`public/index.html` 是 Windows 界面的入口，`public/phone/` 是电脑在家庭局域网内提供的手机遥控和传片界面。

## 环境和命令

使用 Windows 11 x64、Node.js 24 或更高版本、Git for Windows、Windows PowerShell、curl.exe 和支持 Zstandard 的 tar.exe。应用使用系统的 .NET Framework 4.x x64 编译器 `csc.exe`，测试需要 Microsoft Edge，运行桌面端需要 WebView2 Runtime。

```powershell
git clone https://github.com/kuqitt/AirView.git
cd AirView
npm.cmd ci
npm.cmd run desktop
.\dist\AirView.exe
```

构建前退出同目录中的悦投，包括托盘实例。首次构建需要联网，预留数 GB 空间。WebView2 SDK 来自 NuGet；UxPlay 固定到源码提交；MSYS2 UCRT64 软件包按 `desktop/receiver/packages.json` 校验 SHA-256，缓存在 `desktop/.cache`。下载或解包失败时先检查代理、磁盘和系统 tar 版本，不要跳过校验。若缓存不完整，关闭程序，把 `desktop/.cache` 改名留作备份后重新构建。

| 命令 | 用途 |
| --- | --- |
| `npm.cmd run check` | TypeScript 静态检查 |
| `npm.cmd run build` / `npm.cmd run watch` | 编译 React 界面或监听变化；只打开 `dist/index.html` 时使用演示数据 |
| `npm.cmd run receiver -- --force` | 从锁定的上游源码重新编译 AirPlay 接收器、应用五个适配补丁，并编译独立 Android 解码器 |
| `npm.cmd run desktop` | 依次构建界面、接收器、更新助手和 WinForms 主程序 |
| `npm.cmd run android -- --test` | 需要 JDK 21；构建、测试并验证本机签名的 Android 10+ APK。追加 `--local` 在已构建的桌面端启用安装码 |
| `npm.cmd run check:casting` | 用 Edge 检查桌面端安装码、配对、用户确认、USB 和 DLNA 交互；使用模拟宿主事件，覆盖深浅主题、窄屏和常规窗口 |
| `npm.cmd run check:android-decoder` | 向实际解码程序传入受控 H.264 与静音 AAC，检查共享内存中的像素、转屏、音频和异常数据处理 |
| `npm.cmd run check:android-session` | 独立 Windows 桌面、临时身份和本机连接，验证 TLS、取消与确认、镜像、转屏、重连、清除配对及临时下载；需要家庭网卡和空闲的 TCP/UDP 7106 |
| `npm.cmd run check:dlna` | 经本机网卡收发 SSDP 和控制请求，验证重新广播、确认、WebView2 实际播放和控制；需要空闲的 TCP 7191 |
| `npm.cmd run check:usb` | 从 GitHub 获取并验证官方组件，再用本机独立模拟设备检查授权状态、断线与取消。也可传 `-- -Archive <官方 ZIP 路径>` |
| `npm.cmd run check:updates` | 以临时密钥和回环 HTTP 测试版本、重定向、无效签名、下载取消、损坏包重试、重启与回退；不需要正式私钥 |
| `npm.cmd run check:airplay` | 在本机临时端口和独立身份下检查两组 mDNS、中文名称、RTSP、主动取码、跨连接配对、三种验证策略及重启 |
| `npm.cmd run check:pairing` | 在独立的 Windows 桌面检查置顶验证码窗口、隐藏主窗口、重新显示、超时和清码；使用模拟事件 |
| `npm.cmd run check:mirror-analysis` | 在内存中生成横竖屏、带黑边的影片、字幕、暗场和静态页面，验证裁边与连续运动判断 |
| `npm.cmd run check:mirror-window` | 在独立 Windows 桌面中向构建好的镜像窗口发送模拟事件和画面，检查标题、全屏、窗口控制、截图范围、遮屏及重连清理 |
| `npm.cmd run review` | 使用 Edge 检查演示界面的图片及布局，生成 `design/index.html` 和 52 张预览 |
| `npm.cmd run receiver:sources` | 按桌面构建实际使用的 MSYS2 运行库收集对应源码，用 Git for Windows 的 gpg/gpgv 验证原始签名 |

多网卡机器上将家庭网卡的 IPv4 地址作为参数传给 `npm.cmd run check:airplay -- <地址>`。该命令需要可用的家庭局域网和允许组播的网卡。真实 iPhone 配对、长时间音画同步、横竖屏、NAS 及第三方视频平台仍需单独用真实设备和你有权播放的内容验证。

## 安卓联调

仅构建桌面端不需要 Java。生成手机测试版需要 JDK 21。首次构建时下载并校验 Android SDK 和 ZXing，测试签名和缓存保存在 `.checks/android-sdk`，不要提交或分享。详见[手机端构建和检查](../android/README.md#构建和检查)。

1. `npm.cmd run desktop` 后运行 `npm.cmd run android -- --test --local`。测试 APK 位于 `android/dist/AirView-Android-debug.apk`，并额外复制到 `dist/phone/AirView-Android.apk`。仅检测到该文件时显示「获取安卓版」。
2. 按[无线镜像指南](guide.md#安卓无线镜像)验证首次安装、配对和取消。分别在电脑拒绝、手机撤销系统共享时确认没有可见画面。继续测横竖切换、媒体声音、重连及关闭接收。USB 另按[有线指南](usb.md)验收。
3. 需要隔离构建时依次使用 `node tools/build.mjs --out=.checks/test-app`、`npm.cmd run receiver -- --out=.checks/test-app` 和 `powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File desktop/build.ps1 -WebRoot .checks/test-app`。`--local` 固定写入 `dist`；隔离联调时仅将验证后的 APK 手动复制到隔离目录下相同位置。

本地测试版与正式版可以并存。请在「悦投测试版」中扫描配对码，避免外部链接启动正式版。测试包仅供本地使用。

## AirPlay 配对回归检查

以上自动检查分别覆盖接收器协议事件和 Windows 窗口。请另用 iPhone 或 iPad 检查以下场景，测试记录和截图中不要保留验证码：

1. 选择「首次连接时验证」并开启接收，用未配对的手机发起镜像。检查手机仍在等待输入时，电脑的四位验证码不会因配对短连接断开而立即消失。
2. 分别在悦投缩到托盘、停在其他页面和播放本地影片时发起配对。确认验证码窗口置顶显示，弹窗本身不会暂停播放或切走当前页面。
3. 在手机上取消旧提示，按[主动显示验证码的步骤](guide.md#airplay-验证码)重试。完成首次配对后停止镜像，再用同一台手机连接，检查是否遵循已选的验证方式。
4. 切换验证方式后重新开启接收。检查「每次连接时验证」会在新连接时要求验证码，「仅允许已配对设备」会阻止未配对设备加入。

## 镜像窗口回归检查

接收器的 `frames.patch` 通过 GStreamer `appsink` 取得解码后的 BGRA 画面。主程序通过 `AIRVIEW_FRAMES` 指定本机共享内存，读取完整的最新一帧。`MirrorAnalysis` 低频采样画面，通过亮度分布、黑边的对称性及稳定时间估计有效画幅，通过多区域连续变化判断是否在播放横向视频。每次镜像结束或输入尺寸改变时重置判断。

`check:mirror-analysis` 只使用合成画面，无需手机。`check:mirror-window` 需要先构建桌面程序，测试从共享内存到镜像窗口的显示与控制。另用 iPhone 或 iPad 验证以下场景。

1. 播放带字幕的横屏视频，分别测试手机实际旋转、手机仍输出竖屏且影片嵌在黑边中两种情况。留意字幕出现和消失时的裁边、切回竖屏的窗口比例，以及短暂黑场时的稳定性。
2. 在「智能观影」下打开静态横屏页面，再播放横向视频。对照「横屏即全屏」和「仅跟随画幅」。按 `Esc` 后检查手动选择是否得到保留。
3. 检查镜像标题、窗口缩放、小窗、置顶、滚轮音量、静音、旋转和画幅重置。用不含个人内容的画面核对截图范围，再检查遮屏、恢复、断开、重新连接及播放屏幕选择。

## 安装器与应用内更新

普通开发调试直接运行 `dist\AirView.exe` 即可。要试用中文安装向导，请从 [GitHub Releases](https://github.com/kuqitt/AirView/releases/latest) 下载对应版本的 Windows 安装器，按[安装指南](guide.md#下载与安装)核对 SHA-256。安装器未进行 Windows Authenticode 签名。

安装器只为当前用户安装，默认位置为 `%LOCALAPPDATA%\Programs\AirView`，可改为当前用户有写入权限的本地目录。安装后可从开始菜单打开悦投，也可选建桌面快捷方式；通过 Windows「设置 → 应用 → 已安装的应用」卸载。安装版和免安装版共用 ZIP 更新流程，应用内更新会验证 `latest.json` 的签名及 ZIP 的 SHA-256，无需重新运行安装器。

## 代码在哪里

| 路径 | 职责 |
| --- | --- |
| `src/` | React + TypeScript 桌面 UI。`main.tsx` 管理路由和状态，`native.ts` 与桌面宿主通信，`deck.ts` 和 `DeckPlayer.tsx` 管理实际播放 |
| `public/` | 桌面应用位图、图标及局域网手机遥控资源；第三方来源见 [ASSETS.md](../ASSETS.md) |
| `desktop/AirView.cs` | WinForms、WebView2、本地资源映射、窗口及消息边界 |
| `desktop/AirPlayReceiver.cs`、`desktop/receiver/` | 启停独立 UxPlay 子进程、读取事件，以及接收器下载、补丁、编译与 DLL 打包 |
| `android/`、`src/Android.tsx`、`desktop/Android*.cs`、`desktop/receiver/android.c` | 安卓手机共享、电脑配对和授权、局域网传输、独立音视频解码与镜像窗口对接 |
| `desktop/UsbMirror.cs` | 按需安装 USB 组件、校验、授权设备选择和镜像进程管理 |
| `desktop/Mirror*.cs` | 共享内存读取、画幅与运动判断、镜像窗口及工具栏 |
| `desktop/DlnaReceiver.cs`、`PhoneHub.cs`、`MediaLibrary.cs` | 视频投放、临时手机会话与传输、文件索引和本地媒体读取 |
| `desktop/Update*.cs` | 更新状态、清单下载与验签，以及程序退出后的文件替换、启动确认和回退 |
| `installer/AirView.iss` | 中文安装向导、安装位置、快捷方式和卸载规则 |
| `tools/` | 桌面应用构建、接收器编译及本地回归检查 |

开发构建使用仓库公钥验证官方更新。调试修改后的程序时，可在「设置 → 关于」关闭启动检查，避免误用官方更新覆盖本地改动。接收器可独立重建，详见[依赖与许可](../THIRD_PARTY.md)。

## 生成真实界面截图

构建桌面程序后，可在 PowerShell 运行以下命令。截图模式使用单独的预览资料目录，不要加入 `--receive`。发布前仍需人工检查图片是否包含个人数据。

```powershell
foreach ($page in 'home','cast','transfer','library') {
    $out = Join-Path $PWD "docs\images\$page.png"
    Start-Process -FilePath .\dist\AirView.exe -ArgumentList @('--screenshot', ('"'+$out+'"'), ('#'+$page)) -WindowStyle Hidden -Wait
}
```

[贡献指南](../CONTRIBUTING.md) · [使用指南](guide.md)
