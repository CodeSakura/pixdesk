<p align="center">
  <img src="Assets/PixDesk.png" width="108" height="108" alt="PixDesk">
</p>

<h1 align="center">PixDesk</h1>

<p align="center">
  <strong>一张插画，横屏看全景，竖屏留住人物。</strong><br>
  在 Windows 上管理壁纸，为每块屏幕单独取景、定时换图。
</p>

<p align="center">
  <img alt="Windows x64" src="https://img.shields.io/badge/Windows-x64-6554C0?style=flat-square">
  <img alt=".NET 9 · WPF" src="https://img.shields.io/badge/.NET%209-WPF-51468C?style=flat-square">
  <img alt="PixDesk 0.11.0" src="https://img.shields.io/badge/PixDesk-0.11.0-8063C9?style=flat-square">
</p>

<p align="center">
  <strong>简体中文</strong> · <a href="README.en.md">English</a>
</p>

<p align="center">
  <a href="#快速开始">快速开始</a> ·
  <a href="#图库与轮换">图库与轮换</a> ·
  <a href="#ai-扩图">AI 扩图</a> ·
  <a href="GUIDE.zh-CN.md">详细指南</a>
</p>

<img src="docs/images/workspace.png" width="100%" alt="PixDesk 三屏工作区，左侧显示横图上的人物取景框，右侧预览 1440 × 2560 竖屏壁纸">

<p align="center"><sub>示例使用内置插画和模拟三屏布局。白框是竖屏取景范围，右侧是应用效果。</sub></p>

## 快速开始

在 Windows x64 上安装 [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)，打开 PowerShell 运行以下命令。导入图片、智能取景和轮换都不需要另装扩图模型。

```powershell
git clone https://github.com/CodeSakura/pixdesk.git
cd pixdesk
dotnet run
```

1. **选图**　拖入图片或文件夹，或粘贴 Pixiv 公开作品链接。粘贴画师主页会下载该画师可访问的全部投稿，首次体验建议从单个作品开始。
2. **取景**　在右侧选一块屏幕。PixDesk 在本地定位动漫人物，未识别到人物时会参考色彩和边缘。拖动白框调整位置，滚轮缩放。
3. **应用**　确认预览后点「应用到显示器」，其他屏幕保持不变。想保留整张画面，可以选「完整显示」或另存为 PNG。

开启「记住构图」后，手动调整会自动保存。下一次智能轮换时，PixDesk 优先使用这张图在该屏幕上的构图。点「智能取景」可清除这次手动调整。

## 图库与轮换

<table>
  <tr>
    <td width="57%" valign="top"><img src="docs/images/library.png" width="100%" alt="按作品分组的图库，显示封面、画师和喜爱数量"></td>
    <td width="43%" valign="top"><img src="docs/images/schedule.png" width="100%" alt="竖屏设置为每 15 分钟随机轮换喜爱的图片"></td>
  </tr>
  <tr>
    <td><strong>按作品找图</strong><br>搜索画师、标题、作品编号或标签，双击套图查看单张。</td>
    <td><strong>每块屏幕独立设置</strong><br>例如竖屏每 15 分钟换一张收藏，主屏固定不动。</td>
  </tr>
</table>

- **轻量收藏**　按 `F` 切换喜爱。收藏、标签和取景跟随本地路径保存，无需复制原图。
- **删除与恢复**　按 `Del` 从图库移除单张，可在「最近删除」恢复。整套删除会处理实际文件，包括已收藏的原图，可选择 Windows 回收站或永久删除。
- **远程隐私**　在 Windows 图片库下放置 `PixDesk\privacy.jpg`，并开启「远程隐私壁纸」。检测到 Windows 远程桌面或 UU 被控端的 NVIDIA 编码会话时，所有屏幕切换到指定图片，暂停轮换。断开 15 秒后恢复。需保持 PixDesk 运行，软件编码可能漏检。连接前可开启「始终保护」。

## AI 扩图

一张 1440 × 2160 的竖图放到 1440 × 2560 的屏幕上，上下还差 400 像素。居中放置时，PixDesk 会在上、下各补 200 像素。灰色区域标出需要生成的部分。

<p align="center"><img src="docs/images/expand.png" width="90%" alt="Illustrious XL 2.0 扩图预览，灰色区域标出上下需要补画的部分"></p>

**本地生成**可选 SDXL Inpainting 或 Illustrious XL 2.0，需兼容的 NVIDIA 显卡。**云端生成**会将画布发送到你配置的服务。生成后可拖动滑块对比接缝，再决定保存或撤销。保存图库 PNG 时，程序会逐像素校验原图区域。

## 开发与文档

```powershell
dotnet run -- --check --ui --timer
dotnet publish -c Release -o ../release
```

自检使用独立示例图库，不更改桌面壁纸。发布版需安装 .NET 9 桌面运行时。

[使用与安装指南](GUIDE.zh-CN.md) · [性能测试](PERFORMANCE.md) · [反馈问题](https://github.com/CodeSakura/pixdesk/issues)

人物定位使用 [deepghs 动漫头部检测模型](https://huggingface.co/deepghs/anime_head_detection) 和 [ONNX Runtime](https://onnxruntime.ai/)。下载和使用插画时，请遵守平台规则和画师授权。
