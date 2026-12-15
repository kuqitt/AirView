# 一起改进悦投

在 [Issues](https://github.com/kuqitt/AirView/issues) 搜索相似问题。报告时请写明悦投、Windows、手机系统和视频 App 版本，入口、重现步骤和预期结果。区分相册镜像、正片和 TV 按钮；不必提供真实个人影片或账号。安全问题请走[私密报告](SECURITY.md)。

1. 阅读[许可说明](docs/license.md)。Windows 主程序与安卓客户端的自有代码采用 PolyForm Noncommercial 1.0.0；独立接收器和第三方组件遵循原有许可。提交前请确认有权按目标文件适用的许可贡献内容。
2. 从 `main` 建立分支。按[开发文档](docs/development.md)安装工具和构建。提交应聚焦一个问题，避免混入格式化、下载包、密钥、设备身份或个人路径。
3. 界面修改运行 `npm.cmd run build` 和 `npm.cmd run review`，附去除隐私的截图。使用有来源与许可的 PNG/ICO，或生成并整理的位图，更新 [ASSETS.md](ASSETS.md)。请勿用 SVG、图标字体或代码绘制项目图标。
4. 涉及 AirPlay 时运行 `npm.cmd run check:airplay`；修改安卓客户端时运行 `npm.cmd run android -- --test`，联调可参照[安卓联调步骤](docs/development.md#安卓联调)。修改应用内更新时运行 `npm.cmd run check:updates`。写明是否做过真机测试。如果更换第三方依赖，同步锁文件、许可和对应源码获取方式。
5. 提交 Pull Request，说明原来怎样复现、改后用户能看到什么、验证了什么以及还有哪些限制。不要在公开记录中粘贴验证码、二维码、密钥或带鉴权参数的分享链接。
