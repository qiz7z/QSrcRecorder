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

**拾光留影 · Windows 轻量录屏工具**

下载即用，一键开录，把讲解和演示留成清楚的视频。

<a href="https://github.com/qiz7z/QSrcRecorder/releases/tag/v0.4"><img alt="v0.4" src="https://img.shields.io/badge/version-v0.4-00d4ff?style=flat-square&labelColor=0d1117&color=00d4ff"></a>
<a href="https://dotnet.microsoft.com/"><img alt=".NET 8" src="https://img.shields.io/badge/.NET-8-0d1117?style=flat-square&logo=dotnet&logoColor=00d4ff&labelColor=161b22&color=0d1117"></a>
<a href="https://github.com/qiz7z/QSrcRecorder/releases"><img alt="Windows x64" src="https://img.shields.io/badge/Windows-x64-0d1117?style=flat-square&logo=windows&logoColor=00d4ff&labelColor=161b22&color=0d1117"></a>
<a href="LICENSE"><img alt="MIT License" src="https://img.shields.io/badge/license-MIT-0d1117?style=flat-square&labelColor=161b22&color=0d1117"></a>

</div>

---

## ✨ 功能亮点

<table>
  <tr>
    <td width="50%" valign="top">

### 🎬 硬件加速编码

输出 H.264 MP4。优先调用 NVENC、Intel Quick Sync 或 AMD AMF；硬件编码不可用时自动回落 libx264，保证一定能出片。

    </td>
    <td width="50%" valign="top">

### 🎙️ 双通道分轨录音

系统声音与麦克风各自采集、分别调音量，后期不再为混音发愁。

    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">

### 📷 摄像头画中画

预览窗口自由拖动、四边四角自由缩放，成片严格按你摆的位置和大小叠加人像。

    </td>
    <td width="50%" valign="top">

### ✨ 点击高亮

鼠标点击带自定义颜色光圈，观众一眼看清你点了哪里，演示和教学更清楚。

    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">

### 🖥️ 三种录制范围

全屏、框选区域，或锁定某个窗口，随内容形态自由选择。

    </td>
    <td width="50%" valign="top">

### 🧭 多显示器支持

自动列出已连接的显示器，指定录哪一块，多屏工作流不乱。

    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">

### ⏱️ 倒计时与定时停止

设置里可选 3 / 5 / 10 秒倒计时，或 1–60 分钟到点自动停。

    </td>
    <td width="50%" valign="top">

### 🎨 三套主题

星空、白昼、暮色，从标题栏齿轮里切换。

    </td>
  </tr>
</table>

## 🆚 为什么选 QSrcRecorder

| | 常见做法 | QSrcRecorder |
| --- | :---: | --- |
| 安装 | 先装运行时或整套套件 | **自包含单文件**，不装 .NET 8 |
| 上手 | 功能堆叠，界面很重 | 960×540 一屏设置，**打开就能录** |
| 声音 | 系统声人声混一条 | **双轨分录**，音量各自可调 |
| 人像 | 画中画只有固定档位 | 预览窗口**自由拖动、缩放** |
| 画质 | 绑死单一编码器 | **NVENC / QSV / AMF**，失败自动回落 libx264 |

界面默认是深色星空，也可换成白昼或暮色。中文用华文中宋、西文数字用 Times New Roman、标题栏用华文隶书。

## 🚀 快速开始

**1.** 从 [v0.4 Release](https://github.com/qiz7z/QSrcRecorder/releases/tag/v0.4) 下载便携包 **`QSrcRecorder-v0.4.0-win-x64.zip`**（约 137 MB）。

**2.** 解压到任意目录，双击 `QSrcRecorder.exe` 即可开录——包内已含主程序与 ffmpeg / ffprobe，无需其他下载：

```text
QSrcRecorder/
├── QSrcRecorder.exe     ← 主程序
├── ffmpeg.exe           ← 编码
└── ffprobe.exe          ← 探测
```

> 只想要主程序？也可以单独下载 [`QSrcRecorder-v0.4.0.exe`](https://github.com/qiz7z/QSrcRecorder/releases/download/v0.4/QSrcRecorder-v0.4.0.exe)（约 166 MB，自包含运行时），但需自行准备 ffmpeg / ffprobe。
>
> **系统要求**：64 位 Windows 10（1903+）或 Windows 11，支持 DirectX 11 的显卡。

## ⌨️ 快捷键

| 按键 | 动作 |
| :---: | --- |
| `F9` | 开始 / 停止录制 |
| `F10` | 暂停 / 继续 |

## 🛠️ 从源码构建

需要 .NET 8 SDK；`tools/ffmpeg/` 下需已有 `ffmpeg.exe` 与 `ffprobe.exe`（发布时复制到输出目录，不打进单文件）。

```bash
git clone https://github.com/qiz7z/QSrcRecorder.git
cd QSrcRecorder
dotnet publish src/ScreenRecorder -c Release
```

产物统一输出到仓库根目录的 `publish/`。本地调试直接：

```bash
dotnet run --project src/ScreenRecorder
```

## 🧭 技术栈

| 层 | 技术 |
| --- | --- |
| 界面 | WPF + WinForms 混合，深色星空主题 |
| 屏幕采集 | Windows Graphics Capture（D3D11 互操作，CsWin32 生成） |
| 音频采集 | NAudio（WASAPI Loopback / Capture） |
| 编码 | ffmpeg —— NVENC · QSV · AMF · libx264 |
| 测试 | xUnit（41 项）+ 端到端冒烟测试 |

## 📋 路线图

| 版本 | 状态 | 内容 |
| :---: | :---: | --- |
| v0.3 | ✅ 已发布 | 深色星空界面 · 摄像头画中画自由拖缩 · 多显示器 · 点击高亮 |
| v0.4 | ✅ 已发布 | 倒计时与定时停止 · 星空 / 白昼 / 暮色 · 跟随圆和点击高亮更顺 |
| v0.5 | 🚧 规划中 | 摄像头美颜 |
| v1.0 | 📋 计划中 | 录制历史 · 安装包 |

## 🤝 参与贡献

发现问题请提 [Issue](https://github.com/qiz7z/QSrcRecorder/issues)；欢迎 Pull Request——从 `main` 拉分支，改完提回来即可。

## 📄 许可证

[MIT License](LICENSE) · Copyright (c) 2026 qiz7z

---

<div align="center">

如果 QSrcRecorder 帮到了你，欢迎点一颗 ⭐

</div>
