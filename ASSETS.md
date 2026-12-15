# AirView 悦投视觉素材

Windows 桌面端、安卓客户端、手机遥控和安装向导复用本地位图，Windows 应用和安装程序使用 ICO。图形来自生成原画或公开发布的 PNG，未使用 SVG、图标字体或代码绘制图标。下文的 `public/` 指源码目录；安装或解压后，`art/`、`icons/` 和 `lucide/` 均与 `AirView.exe` 同级。

## 品牌与场景

[public/art](public/art/) 下的 7 张 PNG 由 Magpie 图像服务（`openai/gpt-image-2`）生成。尺寸均为原图像素。影片封面和投屏画面仅供演示，软件不附带示例影片。品牌和场景素材中属于本项目的权利按 [LICENSE](LICENSE) 授予；供接收器构建使用的 `AirView.ico` 同时可按 [GPL-3.0-or-later](docs/licenses/GPL-3.0.txt) 使用。

| 原画 | 宽 × 高 | 画面与用途 |
| --- | --- | --- |
| [airview.png](public/art/airview.png) | 1254 × 1254 | 透明底橙色折带，将字母 A 与播放符号结合。用于侧栏、预览说明和「关于」。 |
| [actions.png](public/art/actions.png) | 1254 × 1254 | 透明底四宫格：文件夹、手机传片、链接、遥控器。首页按 2 列 × 2 行取图。 |
| [cast-hero.png](public/art/cast-hero.png) | 2172 × 724 | 手机与显示器同步呈现晚霞雪山，左侧留出首页标题与操作区。 |
| [cast-device.png](public/art/cast-device.png) | 1536 × 1024 | 双屏展示海面日落与帆船，用于「无线投屏」的设备示意。 |
| [cinema.png](public/art/cinema.png) | 1448 × 1086 | 科幻、旅行、动画、自然等 12 张封面，4 列 × 3 行。按影片编号取图，供影音库、传输列表和遥控器复用。 |
| [orbit.png](public/art/orbit.png) | 1672 × 941 | 宇航员面罩映出地球晨光，用于《星际远航》详情和横屏播放预览。 |
| [portrait.png](public/art/portrait.png) | 941 × 1672 | 暮色雪山、湖面与红色皮划艇，展示手机竖屏镜像效果，也用于安装向导的欢迎页与完成页。 |

[AirView.ico](public/art/AirView.ico) 由 `airview.png` 缩放并封装，包含 16、20、24、32、40、48、64、96、128、256 像素的方形图层，用于 Windows 应用和安装程序。

## 外部图标与许可

| 本地目录与逐项来源 | 原始 PNG | 使用范围 | 随附许可 |
| --- | --- | --- | --- |
| [public/lucide](public/lucide/SOURCES.md) · [Everyx333/LucidePNG](https://github.com/Everyx333/LucidePNG) | 256 × 256，白色透明底 | 导航、窗口和工具按钮。部分文件按界面语义改名，同一原图可对应多个名称。 | [LucidePNG](public/lucide/LICENSE.txt) 与 [Lucide](public/lucide/LICENSE-Lucide.txt)：ISC，含部分 Feather 图标的 MIT 声明。 |
| [public/icons](public/icons/SOURCES.md) · [Google Material Icons](https://github.com/google/material-design-icons) | 96 × 96，黑色透明底 | 播放、暂停、上下集、收藏、星标、前后跳转 10 秒及配对码示意。 | [Apache License 2.0](public/icons/LICENSE.txt) |

本版收录 LucidePNG 130 个、Google Material Icons 103 个。两份 `SOURCES.md` 逐项记录上游版本和原图链接。第三方图标不受悦投非商业许可限制。分发时请保留各库的版权和许可文本，可在「设置 → 关于」查看。产品名称及设备外观用于说明使用场景，不代表已获相关品牌的商标许可或官方背书。
