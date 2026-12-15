<p align="center">
  <img src="public/art/airview.png" width="84" alt="AirView 悦投标志">
</p>
<h1 align="center">AirView 悦投</h1>
<p align="center"><strong>用家里的 Windows 电脑，看 iPhone、iPad 和安卓手机上的视频。</strong></p>
<p align="center">Windows 11 x64　·　安装版和免安装版　·　iPhone 无需安装配套 App　·　非商业使用</p>
<p align="center">
  <a href="https://cdn.tangsj.com/open/AirView-1.2.0-Setup-x64.exe"><strong>下载 Windows 安装版</strong></a>　·　<a href="https://cdn.tangsj.com/open/AirView-1.2.0-Android.apk"><strong>下载安卓版 APK</strong></a>　·　<a href="https://airview.cooskin.cc/">官网</a>　·　<a href="docs/guide.md">使用指南</a>
</p>

![悦投 Windows 桌面版首页：开始投屏、打开文件、手机传片、链接播放和手机遥控](docs/images/home.png)

## 第一次投屏

[苹果 AirPlay 与验证码](docs/guide.md#airplay-验证码) · [安卓扫码](docs/guide.md#安卓无线镜像) · [USB 有线](docs/usb.md) · [视频 App 投放](docs/guide.md#看长片传视频和遥控)

电脑插网线，手机连接同一路由器的主 Wi-Fi。使用安卓手机可以直接看[安卓连接步骤](#安卓手机怎么投)。iPhone 和 iPad 使用系统自带的屏幕镜像。

1. **电脑**：运行 `AirView-1.2.0-Setup-x64.exe`，安装后从开始菜单打开「AirView 悦投」，点「开始投屏」。Windows 若弹出网络访问提示，请只在可信的家庭网络上允许。
2. **手机**：连接同一路由器的主 Wi-Fi。电脑可以插网线。在 iPhone 或 iPad 打开控制中心，轻点「屏幕镜像」→「AirView 客厅」。
3. **连接**：若手机提示输入「AirPlay 密码」，请填电脑置顶窗口里的**四位验证码**。试播一段相册里的有声视频，结束时在手机上点「停止镜像」。

> **手机要密码，电脑没显示？** 先取消手机上的旧提示。使用「首次连接时验证」时，在电脑「无线投屏 → iPhone / iPad」开启接收，点「显示验证码」，再在手机上重新选择「AirView 客厅」。无需输入手机解锁密码或 Wi-Fi 密码。[查看配对步骤](docs/guide.md#airplay-验证码)

## 在电脑上看横屏视频

在手机上点视频的全屏按钮。有些 App 仍会发来竖屏画面，横向影片夹在两大片黑边之间。悦投会在本机识别稳定的黑边，按影片的实际比例调整窗口。默认的**智能观影**会在识别到持续播放的横向视频后自动全屏。

双击画面或按 `F` 随时全屏，按 `Esc` 退出。按 `P` 切换小窗，`M` 静音，滚轮调节镜像音量。字幕被裁掉时，把画面比例切到「原始比例」。想自己决定何时全屏，可在「设置 → 画面 → 观影模式」选择「仅跟随画幅」。[画幅设置与全部快捷键](docs/guide.md#镜像窗口与智能观影)

镜像会同步手机上的其他操作。想一边看电影一边回消息，可以把视频传到电脑，传完后就能锁屏或离开 Wi-Fi。支持 DLNA 的视频 App 也可以直接试试 TV 按钮。

## 选个合适的播放方式

**把红果短剧放上电脑大屏，竖屏也能舒服追。** 在红果播放器里找 TV 投屏入口，支持 DLNA 的节目可以试试「视频投放」。没有 TV 按钮时，用手机镜像同步观看。红果短剧投屏后能否免广告，取决于平台规则、片源和账号权益。悦投本身不屏蔽广告。

| 你想看什么 | 在悦投里打开 | 播放时手机能做什么 |
| :-- | :-- | :-- |
| 相册、竖屏短视频或演示 | **无线投屏 → iPhone / iPad** | 实时控制内容，切换 App 和通知也会显示在大屏上 |
| 视频 App 里的节目或直播 | **无线投屏 → 视频投放** | 在 App 内选 TV，电脑确认；锁屏与换集取决于平台 |
| 手机上的视频文件 | **手机传片 → 开启手机连接** | 扫码、核对数字、传完即可锁屏，也能当遥控器 |
| 电脑或 NAS 里的片库 | **影音库 → 添加目录** | 电脑独立播放，支持字幕、续播、播放清单和晚安定时 |

<p align="center">
  <a href="docs/images/cast.png"><img src="docs/images/cast.png" width="49%" alt="iPhone 与 iPad 无线投屏"></a>
  <a href="docs/images/transfer.png"><img src="docs/images/transfer.png" width="49%" alt="扫码连接手机与双向传片"></a>
</p>

**兼容范围**：受内容保护的正片可能黑屏或无声；优先使用平台官方客户端。并非所有 TV 按钮都支持 DLNA。如果相册播放正常、正片却没有画面，可参照[排障手册](docs/troubleshooting.md)区分网络、格式和平台限制。

## 安卓手机怎么投

电脑插网线也能镜像，不需要 Windows「无线显示器」。可以从[官网直接下载悦投安卓版](https://cdn.tangsj.com/open/AirView-1.2.0-Android.apk)，也可以在电脑上扫码安装。

![安卓镜像页，可选择无线配对、获取安卓版或 USB 有线](docs/images/android.png)

| 场景 | 操作 |
| :-- | :-- |
| 同步整个屏幕，Android 10 及以上 | 在「无线投屏 → Android」点「获取安卓版」，用手机浏览器扫码安装。电脑点「已安装，去配对」，用悦投安卓版扫新的配对码。电脑允许后在手机确认共享。[详细步骤](docs/guide.md#安卓无线镜像) |
| 只想看一部影片 | 选「视频投放」，从兼容 App 的 TV 列表选电脑。手机上的普通视频文件也可用「扫码传片」，传完即可锁屏。两种方式均无需安装悦投安卓版。 |
| Wi-Fi 不稳定，或没有路由器 | 选「USB 有线」，按提示下载组件并授权数据线连接，无需安装手机 App。[USB 连接与快捷键](docs/usb.md) |

## 下载与更新

官网安装包支持直接下载。GitHub 连接不稳定时，可在「设置 → 关于 → 在线更新 → 更改来源」中填写 `https://cdn.tangsj.com/open/latest.json`，再检查更新。

| 平台 | 下载 v1.2.0 | SHA-256 校验值 |
| :-- | :-- | :-- |
| **安装版（推荐）** | [官网 EXE](https://cdn.tangsj.com/open/AirView-1.2.0-Setup-x64.exe) · [GitHub EXE](https://github.com/kuqitt/AirView/releases/download/v1.2.0/AirView-1.2.0-Setup-x64.exe) | [官网](https://cdn.tangsj.com/open/AirView-1.2.0-Setup-x64.exe.sha256) · [GitHub](https://github.com/kuqitt/AirView/releases/download/v1.2.0/AirView-1.2.0-Setup-x64.exe.sha256) |
| 免安装版 | [官网 ZIP](https://cdn.tangsj.com/open/AirView-1.2.0-Win11-x64.zip) · [GitHub ZIP](https://github.com/kuqitt/AirView/releases/download/v1.2.0/AirView-1.2.0-Win11-x64.zip) | [ZIP 校验值](https://cdn.tangsj.com/open/AirView-1.2.0-Win11-x64.zip.sha256) |
| Android 10 及以上 | [官网 APK](https://cdn.tangsj.com/open/AirView-1.2.0-Android.apk) · [GitHub APK](https://github.com/kuqitt/AirView/releases/download/v1.2.0/AirView-1.2.0-Android.apk) | [APK 校验值](https://cdn.tangsj.com/open/AirView-1.2.0-Android.apk.sha256) |

仅旧版 `0.1.0-test` 安卓用户需要先卸载测试包，再安装正式版并重新配对。之后可用相同签名的新版 APK 覆盖安装。

中文向导仅为当前用户安装。可自选安装位置，分别勾选桌面和开始菜单快捷方式。要卸载，打开 Windows「设置 → 应用 → 已安装的应用」，找到「AirView 悦投」。[安装与卸载说明](docs/guide.md#下载与安装)

免安装版请完整解压，保留 DLL、`receiver` 和界面资源，再打开 `AirView.exe`。两版都需要 [Microsoft Edge WebView2](https://developer.microsoft.com/microsoft-edge/webview2/)。[最新发布页](https://github.com/kuqitt/AirView/releases/latest) 中的 `receiver-sources` 和 `Source code` 供开发者使用。

点击窗口左下角版本号，或打开 **设置 → 关于 → 在线更新**。两版都通过 ZIP 在线更新，无需登录。悦投会验证更新清单的签名和 ZIP 的 SHA-256，确认重启后才安装。镜像与遥控走局域网；手机网页使用 HTTP，请只在可信网络中连接。

**Windows 匿名使用统计默认关闭。** 不参与也能使用全部功能，随时可在「设置 → 投屏与隐私」中更改选择。安卓版不上报启动和在线状态。[查看桌面端发送的内容](docs/privacy.md#匿名使用统计)

[官网下载与隐私选择](docs/privacy.md#官网访问统计)和 Windows 匿名使用统计相互独立。

## 文档导航

| 使用悦投 | 参与开发 |
| :-- | :-- |
| [安装、投屏、遥控和卸载](docs/guide.md) | [本地构建与项目结构](docs/development.md) |
| [找不到设备、黑屏或更新失败](docs/troubleshooting.md) | [安卓应用构建与联调](android/README.md#构建和检查) |
| [安卓 USB 连接](docs/usb.md) | [镜像窗口回归检查](docs/development.md#镜像窗口回归检查) |
| [隐私、联网与本地数据](docs/privacy.md) | [参与贡献](CONTRIBUTING.md) · [私下报告安全问题](SECURITY.md) |
| [版本记录](CHANGELOG.md) · [反馈问题](https://github.com/kuqitt/AirView/issues/new/choose) | [许可范围](docs/license.md) · [第三方组件](THIRD_PARTY.md) · [图片与图标](ASSETS.md) |

<details>
<summary><strong>从源码构建 Windows 桌面版</strong></summary>

在 Windows 11 x64 上准备 Node.js 24+、Git、支持 Zstandard 的系统 tar、curl、PowerShell 和 .NET Framework 4.x 编译器。关闭从当前目录启动的悦投后运行：

```powershell
git clone https://github.com/kuqitt/AirView.git
cd AirView
npm.cmd ci
npm.cmd run desktop
.\dist\AirView.exe
```

首次构建会下载锁定的 UxPlay、MSYS2 和 WebView2 组件。直接打开 `dist/index.html` 只能查看设计预览。测试安卓无线镜像时，另用 JDK 21 执行 `npm.cmd run android -- --test --local`，在本地启用安装码。详见[开发文档](docs/development.md)和[安卓版说明](android/README.md)。

</details>

## 许可与致谢

悦投自有桌面主程序及安卓版按 [PolyForm Noncommercial 1.0.0](LICENSE) 公开源码，**仅限非商业用途**。该许可限制商业使用，不属于 OSI 定义的开源许可。需要其他授权可通过 [项目联系入口](https://github.com/kuqitt/AirView/issues/new) 留下不含隐私的需求说明。

独立接收器基于 [UxPlay](https://github.com/FDH2/UxPlay)，修改按对应文件的 GPL 或 LGPL 许可提供。感谢 GStreamer、FFmpeg、MSYS2、WebView2、React、hls.js、qrcode、Lucide 和 Material Icons 的贡献者。第三方代码、运行库和素材保留各自的许可与权利。
