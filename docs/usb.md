# Android USB 有线镜像

电脑用网线、手机没有 Wi-Fi，也能用数据线把手机画面放到电脑上。首次下载 USB 组件需要联网。之后不依赖 Windows「无线显示器」、同一路由器或悦投 Android 客户端。

## 第一次连接

1. 电脑打开「无线投屏 → Android → USB 有线」，点「下载 USB 组件」（约 11 MB）。
2. 手机打开「设置 → 开发者选项 → USB 调试」。如果没有开发者选项，通常可以在「关于手机」中连续点按版本号七次。各品牌入口不同，可参考 [Android 开发者选项](https://developer.android.com/studio/debug/dev-options?hl=zh-cn)。
3. 用支持数据传输的 USB 线连接手机和电脑，解锁手机，点悦投里的「刷新设备」。在手机上核对并允许这台电脑的 USB 调试请求。
4. 再点「刷新设备」，在目标手机旁点「开始 USB 镜像」。如果有多台同型号手机，先只接想投屏的那台。连接后出现独立的「AirView 悦投 · USB 镜像」窗口。

在手机上播放、暂停和切换 App。电脑上按 `F11` 切换全屏，按左 `Alt + Q`、关闭窗口或在悦投点击「停止镜像」结束。本模式只显示画面和播放声音，不启用电脑反控或剪贴板同步。调试授权本身权限更大，只授权自己的电脑；用完可在手机关闭 USB 调试或撤销调试授权。

## 常见情况

| 现象 | 处理 |
|---|---|
| 手机充电但设备列表为空 | 更换数据线和电脑 USB 口，手机选择「文件传输」后刷新。若 Windows 未识别 Android 调试设备，安装[手机厂商的 USB 驱动](https://developer.android.com/studio/run/oem-usb?hl=zh-cn)。 |
| 显示「待手机授权」或「已离线」 | 保持手机解锁，重新插线、允许调试，再点「刷新设备」。拔线重插后要重新选中设备。 |
| 电脑有画面但没声音 | USB 视频需要 Android 5.0 及以上，声音需要 Android 11 及以上。Android 11 启动镜像时必须解锁。先用手机相册中的有声视频验证，再检查 Windows 音量和输出设备。受保护的节目可能黑屏或无声。 |
| 下载失败、校验失败 | 确认网络能访问 GitHub Releases 并有可用磁盘空间，再次点击下载。损坏的组件会在使用前被拦截。 |
| 提示 ADB 不兼容 | 请先更新手机助手或 Android 开发工具，再刷新。悦投不会主动关闭其他应用的 ADB 服务。 |

## 组件及隐私

只有用户点击下载后，悦投才从 [Genymobile 官方发行页](https://github.com/Genymobile/scrcpy/releases/tag/v5.1) 获取 Windows x64 版 scrcpy 5.1。运行文件和上游 `LICENSE.txt` 保存在 `%LOCALAPPDATA%\AirView\USB\scrcpy-win64-v5.1`。下载文件校验 [官方 SHA-256](https://github.com/Genymobile/scrcpy/blob/v5.1/doc/windows.md)，启动前重新校验本地运行文件。组件独立遵循[上游许可](https://github.com/Genymobile/scrcpy/blob/v5.1/LICENSE)。

刷新时仅列出本机 ADB 识别的 USB 设备，过滤模拟器和无线调试设备。手机序列号留在本机，不返回给网页界面。选择设备后才启动 scrcpy，它通过 USB 发送临时镜像服务到这台手机。镜像不经过云端，悦投不会在手机上安装常驻 App。结束镜像只关闭本次窗口，ADB 后台服务可能继续运行，供其他工具使用。

## 开发验证

在项目根目录执行 `powershell.exe -NoProfile -STA -ExecutionPolicy RemoteSigned -File tools/check-usb.ps1`。默认测试从 GitHub 下载并验证安装、损坏和修复；传入 `-Archive <官方 ZIP 文件路径>` 可离线验证其余流程。测试以独立临时目录、回环端口和模拟 ADB 设备响应运行真实 `adb.exe` 与 `scrcpy.exe`，不连接真实手机。真机验收还需确认手机授权、转屏、声音、拔线、重连以及关闭悦投后的镜像窗口回收。
