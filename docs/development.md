# 从源码构建悦投 1.0.0

使用 Windows 11 x64、Node.js 24、Git for Windows、PowerShell、curl.exe、支持 Zstandard 的 tar.exe 和 .NET Framework 4.x。运行需要 WebView2 Runtime。首次编译接收器需要联网，预留数 GB 磁盘空间。

```powershell
git clone --branch v1.0.0 https://github.com/kuqitt/AirView.git
cd AirView
npm.cmd ci
npm.cmd run desktop
.\dist\AirView.exe
```

修改界面后可运行 `npm.cmd run build` 和 `npm.cmd run review`。接收器和更新功能分别使用 `npm.cmd run check:airplay`、`npm.cmd run check:updates` 验证。详见[依赖与许可](../THIRD_PARTY.md)。
