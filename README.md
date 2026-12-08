<div align="center">

<table align="center">
  <tr>
    <td valign="middle" width="96">
      <img src="docs/icon.png" width="84" height="84" alt="QSrcRecorder 图标">
    </td>
    <td valign="middle" align="left">
      <img src="docs/title.svg" height="84" alt="QSrcRecorder">
    </td>
  </tr>
</table>

Windows 录屏工具。解压就能用，不用安装 .NET。

[中文](README.md) · [English](README.en.md)

<a href="https://github.com/qiz7z/QSrcRecorder/releases/tag/v0.4.1"><img alt="v0.4.1" src="https://img.shields.io/badge/version-v0.4.1-00d4ff?style=flat-square&labelColor=0d1117&color=00d4ff"></a>
<a href="https://dotnet.microsoft.com/"><img alt=".NET 8" src="https://img.shields.io/badge/.NET-8-0d1117?style=flat-square&logo=dotnet&logoColor=00d4ff&labelColor=161b22&color=0d1117"></a>
<a href="https://github.com/qiz7z/QSrcRecorder/releases"><img alt="Windows x64" src="https://img.shields.io/badge/Windows-x64-0d1117?style=flat-square&logo=windows&logoColor=00d4ff&labelColor=161b22&color=0d1117"></a>
<a href="LICENSE"><img alt="MIT License" src="https://img.shields.io/badge/license-MIT-0d1117?style=flat-square&labelColor=161b22&color=0d1117"></a>

</div>

## 下载

64 位 Windows 10（1903 及以上）或 Windows 11，显卡支持 DirectX 11。

从 [v0.4.1](https://github.com/qiz7z/QSrcRecorder/releases/tag/v0.4.1) 下载 [`QSrcRecorder-v0.4.1-win-x64.zip`](https://github.com/qiz7z/QSrcRecorder/releases/download/v0.4.1/QSrcRecorder-v0.4.1-win-x64.zip)，解压后三个文件放在一起：

```text
QSrcRecorder.exe    主程序，运行时已经打在里面
ffmpeg.exe          编码，必须和主程序同目录
ffprobe.exe         探测编码器，同样必须同目录
```

双击 `QSrcRecorder.exe`。选全屏、区域或窗口，按 F9 或点「开始录制」。视频是 H.264 MP4，保存在你设的文件夹里。

只要主程序的话，可以下 [`QSrcRecorder-v0.4.1.exe`](https://github.com/qiz7z/QSrcRecorder/releases/download/v0.4.1/QSrcRecorder-v0.4.1.exe)。ffmpeg 和 ffprobe 仍要自己放到旁边，否则能开窗口，不能录。

## 能做什么

录制范围是全屏、自己框一块，或指定一个窗口。多块屏幕时从列表里选要录的那块。帧率、分辨率缩放、画质和编码器都在主界面上。编码器优先用 NVENC、Intel Quick Sync 或 AMD AMF，探测不到就用 libx264。

麦克风和系统声音分开采集，音量各自可调，系统声音还可以调高低音。两条声音在成片里混成一条音轨，不是两条独立音轨。

摄像头画中画可以拖预览窗口改位置，拖四边或四角改大小。鼠标可以带一圈跟随颜色；点击时成片里会有一圈扩散的高亮，颜色用色环或预设色块选。

标题栏齿轮里有三项：开录前倒计时（3 / 5 / 10 秒，倒计时中再按 F9 或点一下数字会取消）、定时停止（1 / 5 / 10 / 30 / 60 分钟，按实际录制时长算，暂停不计）、主题（星空、白昼、暮色）。

| 按键 | 作用 |
| --- | --- |
| F9 | 开始或停止。倒计时还没结束时再按一次是取消 |
| F10 | 暂停或继续 |

界面中文是华文中宋，数字是 Times New Roman，标题栏是华文隶书。

## 从源码构建

需要 .NET 8 SDK。`tools/ffmpeg/` 里要有 `ffmpeg.exe` 和 `ffprobe.exe`，发布时会拷到输出目录，不会打进主程序。

```bash
git clone https://github.com/qiz7z/QSrcRecorder.git
cd QSrcRecorder
dotnet publish src/ScreenRecorder -c Release
```

成品在仓库根目录的 `publish/`。调试：

```bash
dotnet run --project src/ScreenRecorder
```

采集用 Windows Graphics Capture，音频用 NAudio（WASAPI），编码用 ffmpeg。

## 版本

| 版本 | 状态 | 内容 |
| --- | --- | --- |
| v0.3 | 已发布 | 星空界面、画中画自由拖放、多显示器、点击高亮 |
| v0.4 | 已发布 | 倒计时、定时停止、星空 / 白昼 / 暮色，跟随圆和点击高亮更跟手 |
| v0.4.1 | 已发布 | 稳定性、音画同步、摄像头预览、编码器探测和配置保存修复 |
| v0.5 | 还没做 | 摄像头美颜 |
| v1.0 | 还没做 | 录制历史、安装包 |

问题请开 [Issue](https://github.com/qiz7z/QSrcRecorder/issues)。改代码从 `main` 拉分支再提 Pull Request。

[MIT License](LICENSE)
