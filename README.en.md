<div align="center">

<table align="center">
  <tr>
    <td valign="middle" width="96">
      <img src="docs/icon.png" width="84" height="84" alt="QSrcRecorder icon">
    </td>
    <td valign="middle" align="left">
      <img src="docs/title.svg" height="84" alt="QSrcRecorder">
    </td>
  </tr>
</table>

A Windows screen recorder. Unpack it and run it. No .NET install.

<a href="https://github.com/qiz7z/QSrcRecorder/releases/tag/v0.4.1"><img alt="v0.4.1" src="https://img.shields.io/badge/version-v0.4.1-00d4ff?style=flat-square&labelColor=0d1117&color=00d4ff"></a>
<a href="https://dotnet.microsoft.com/"><img alt=".NET 8" src="https://img.shields.io/badge/.NET-8-0d1117?style=flat-square&logo=dotnet&logoColor=00d4ff&labelColor=161b22&color=0d1117"></a>
<a href="https://github.com/qiz7z/QSrcRecorder/releases"><img alt="Windows x64" src="https://img.shields.io/badge/Windows-x64-0d1117?style=flat-square&logo=windows&logoColor=00d4ff&labelColor=161b22&color=0d1117"></a>
<a href="LICENSE"><img alt="MIT License" src="https://img.shields.io/badge/license-MIT-0d1117?style=flat-square&labelColor=161b22&color=0d1117"></a>

[中文](README.md) · [English](README.en.md)

</div>

## Download

64-bit Windows 10 (1903 or later) or Windows 11, with a DirectX 11 GPU.

Get [`QSrcRecorder-v0.4.1-win-x64.zip`](https://github.com/qiz7z/QSrcRecorder/releases/download/v0.4.1/QSrcRecorder-v0.4.1-win-x64.zip) from the [v0.4.1 release](https://github.com/qiz7z/QSrcRecorder/releases/tag/v0.4.1). After unzipping, keep these three files together:

```text
QSrcRecorder.exe    the app; the runtime is already inside
ffmpeg.exe          encoder; must sit next to the app
ffprobe.exe         encoder probe; must sit next to the app
```

Double-click `QSrcRecorder.exe`. Choose full screen, a region, or a window, then press F9 or click Start. The file is an H.264 MP4 in the folder you set.

If you only want the app, download [`QSrcRecorder-v0.4.1.exe`](https://github.com/qiz7z/QSrcRecorder/releases/download/v0.4.1/QSrcRecorder-v0.4.1.exe). You still need `ffmpeg.exe` and `ffprobe.exe` beside it. Without them the window opens, but recording does not start.

## What it does

Record the full screen, a rectangle you draw, or one window. If several monitors are connected, pick the one to record. Frame rate, scale, quality, and encoder are on the main window. The encoder tries NVENC, Intel Quick Sync, or AMD AMF, and falls back to libx264 when none of those is available.

The microphone and system audio are captured separately, with their own volume. System audio also has bass and treble. They are mixed into one track in the finished file, not kept as two tracks.

The webcam picture-in-picture follows the preview: drag the window to move it, drag an edge or corner to resize it. A colored ring can follow the cursor. Clicks leave an expanding highlight in the video. Pick the color on the wheel or from the swatches.

The gear in the title bar has three settings: a countdown before recording (3, 5, or 10 seconds; press F9 again or click the number to cancel), an auto-stop (1, 5, 10, 30, or 60 minutes of actual recording time; paused time does not count), and a theme (Starry, Daylight, or Dusk).

| Key | Action |
| --- | --- |
| F9 | Start or stop. During the countdown, press it again to cancel |
| F10 | Pause or resume |

Chinese text uses Huawen Zhongsong, numbers use Times New Roman, and the title bar uses Huawen Lishu.

## Build from source

You need the .NET 8 SDK. `tools/ffmpeg/` must contain `ffmpeg.exe` and `ffprobe.exe`. Publish copies them next to the app. They are not packed inside it.

```bash
git clone https://github.com/qiz7z/QSrcRecorder.git
cd QSrcRecorder
dotnet publish src/ScreenRecorder -c Release
```

Output goes to `publish/` at the repo root. To run from source:

```bash
dotnet run --project src/ScreenRecorder
```

Capture uses Windows Graphics Capture. Audio uses NAudio (WASAPI). Encoding uses ffmpeg.

## Versions

| Version | Status | What shipped |
| --- | --- | --- |
| v0.3 | Released | Starry UI, freeform webcam overlay, multiple monitors, click highlight |
| v0.4 | Released | Countdown, auto-stop, Starry / Daylight / Dusk, smoother cursor ring and click highlight |
| v0.4.1 | Released | Stability, audio/video sync, webcam preview, encoder probing, and configuration persistence fixes |
| v0.5 | Not started | Webcam beauty filter |
| v1.0 | Not started | Recording history, an installer |

Open an [issue](https://github.com/qiz7z/QSrcRecorder/issues) for bugs. For changes, branch from `main` and open a pull request.

[MIT License](LICENSE)
