<p align="center">
  <img src="Assets/PixDesk.png" width="108" height="108" alt="PixDesk">
</p>

<h1 align="center">PixDesk</h1>

<p align="center">
  <strong>One illustration. A wide view on one screen and a portrait on the next.</strong><br>
  Frame wallpapers for each Windows monitor and give each screen its own rotation.
</p>

<p align="center">
  <img alt="Windows x64" src="https://img.shields.io/badge/Windows-x64-6554C0?style=flat-square">
  <img alt=".NET 9 · WPF" src="https://img.shields.io/badge/.NET%209-WPF-51468C?style=flat-square">
  <img alt="PixDesk 0.11.0" src="https://img.shields.io/badge/PixDesk-0.11.0-8063C9?style=flat-square">
</p>

<p align="center">
  <a href="README.md">简体中文</a> · <strong>English</strong>
</p>

<p align="center">
  <a href="#quick-start">Quick start</a> ·
  <a href="#library-and-rotation">Library &amp; rotation</a> ·
  <a href="#ai-outpainting">AI outpainting</a> ·
  <a href="GUIDE.zh-CN.md">Guide (中文)</a>
</p>

<img src="docs/images/workspace.png" width="100%" alt="PixDesk on a three-monitor setup with a portrait crop around the character and a 1440 × 2560 preview">

<p align="center"><sub>The built-in artwork on a simulated three-monitor setup. The white frame marks the crop shown in the preview. The app UI is in Chinese.</sub></p>

## Quick start

Install the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) on Windows x64 and run these commands in PowerShell. Importing images, smart framing and rotation work without an outpainting model.

```powershell
git clone https://github.com/CodeSakura/pixdesk.git
cd pixdesk
dotnet run
```

1. **Choose an image.** Drop in a file or folder, or paste a public Pixiv artwork URL. Start with one post. An artist profile URL queues every accessible post by that artist.
2. **Frame it.** Pick a monitor on the right. PixDesk locates anime characters locally and falls back to color and edge cues. Drag the white frame to reposition it and scroll to zoom.
3. **Apply it.** Check the preview and click **应用到显示器** to update only the selected screen. Choose **完整显示** to fit the entire picture, or export a PNG.

Enable **记住构图** to save manual adjustments automatically. Smart rotation reuses the saved crop for that image and monitor. Click **智能取景** to clear the override and let PixDesk choose again.

## Library and rotation

<table>
  <tr>
    <td width="57%" valign="top"><img src="docs/images/library.png" width="100%" alt="Library grouped by post, with cover images, artist names and favorite counts"></td>
    <td width="43%" valign="top"><img src="docs/images/schedule.png" width="100%" alt="Portrait monitor set to shuffle favorites every 15 minutes"></td>
  </tr>
  <tr>
    <td><strong>Browse by post</strong><br>Search by artist, title, artwork ID or tag. Double-click a set to browse individual images.</td>
    <td><strong>One schedule per screen</strong><br>Shuffle favorites every 15 minutes on the portrait display while the main screen stays fixed.</td>
  </tr>
</table>

- **Favorites.** Press `F` to toggle a favorite. PixDesk stores favorites, tags and crops by file path without duplicating the original.
- **Removal and recovery.** Press `Del` to remove one image from the library. Restore it from **最近删除**. Deleting a whole set affects the actual files, including favorites. Choose the Windows Recycle Bin or permanent deletion.
- **Remote privacy.** Place `privacy.jpg` in the `PixDesk` folder under Pictures and enable **远程隐私壁纸**. When PixDesk detects Windows Remote Desktop or an NVIDIA encoding session from the UU GameViewer host, it pauses rotation and puts a privacy image on every monitor. It restores the previous wallpapers 15 seconds after the remote session ends. Keep PixDesk running. PixDesk may miss sessions that use software encoding, so enable **始终保护** before connecting if needed.

## AI outpainting

A 1440 × 2160 illustration needs another 400 pixels to fill a 1440 × 2560 display. Center it to add 200 pixels above and below. The gray bands show where PixDesk will extend the scene.

<p align="center"><img src="docs/images/expand.png" width="90%" alt="Illustrious XL 2.0 setup with gray bands above and below the source image"></p>

**Local generation** supports SDXL Inpainting and Illustrious XL 2.0 on compatible NVIDIA GPUs. **Cloud generation** sends the canvas to the service you configure. Drag the comparison slider to inspect the seams before saving or discarding the result. PixDesk verifies the original region pixel by pixel when saving the expanded PNG to your library.

## Development and documentation

```powershell
dotnet run -- --check --ui --timer
dotnet publish -c Release -o ../release
```

The checks use an isolated sample library and leave your desktop wallpaper untouched. The published app requires the .NET 9 Desktop Runtime.

[Setup and usage guide (Chinese)](GUIDE.zh-CN.md) · [Performance notes (Chinese)](PERFORMANCE.md) · [Report an issue](https://github.com/CodeSakura/pixdesk/issues)

Smart framing uses the [deepghs anime head detector](https://huggingface.co/deepghs/anime_head_detection) and [ONNX Runtime](https://onnxruntime.ai/). Respect platform rules and artists’ permissions when downloading and using artwork.
