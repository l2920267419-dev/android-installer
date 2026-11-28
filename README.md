# 安卓安装器 · Android Installer

Windows 上更省事的 Android 安装包工具：连接手机，或启用内置模拟器，把 APK 拖进窗口即可安装。

[![Platform](https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D4?logo=windows&logoColor=white)](https://github.com/l2920267419-dev/android-installer)
[![.NET](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Version](https://img.shields.io/badge/version-2.1.0-black)](https://github.com/l2920267419-dev/android-installer/releases)
[![License](https://img.shields.io/badge/license-MIT-green)](LICENSE)
[![Release](https://img.shields.io/github/v/release/l2920267419-dev/android-installer?display_name=tag&sort=semver)](https://github.com/l2920267419-dev/android-installer/releases/latest)

**简体中文** | [English](#english)

> 安装包统一发布在 [Releases](https://github.com/l2920267419-dev/android-installer/releases/latest)，源码在本仓库。

## 功能

- **一个安装器，搞定常见 Android 包格式**：`.apk`、`.apks`、`.xapk`、`.apkm`。
- **分卷包自动匹配**：按设备 ABI、屏幕密度、系统语言选择合适的分卷；XAPK 安装后自动推送 OBB。
- **手机与模拟器都能用**：USB 调试、Android 11+ 无线调试，内置 Google 官方 Android Emulator 一键启动。
- **拖放安装**：支持拖入文件、批量选择、文件关联和单实例转发。
- **中英文 + 黑白主题**：界面文案和浅色/深色主题即时切换。
- **三引擎中心**：Google 官方模拟器、Android-x86、Bliss OS 统一入口。
- **无需管理员权限**：安装版默认安装到当前用户目录，不写系统级目录。

## 界面预览

三引擎中心（中文 / 浅色主题）：

![三引擎中心](docs/screenshots/engine-center.png)

## 下载与安装

前往 [最新 Release](https://github.com/l2920267419-dev/android-installer/releases/latest) 下载：

| 文件 | 用途 | 说明 |
| --- | --- | --- |
| [`AndroidInstaller-Setup-x64.exe`](https://github.com/l2920267419-dev/android-installer/releases/latest/download/AndroidInstaller-Setup-x64.exe) | 安装版（推荐） | 当前用户安装，创建开始菜单/桌面快捷方式，注册 APK 文件关联 |
| [`AndroidInstaller-Windows-x64.zip`](https://github.com/l2920267419-dev/android-installer/releases/latest/download/AndroidInstaller-Windows-x64.zip) | 绿色版 | 解压后直接运行 `AndroidInstaller.exe`，不写安装目录 |

安装版不需要管理员权限，安装位置为 `%LOCALAPPDATA%\Programs\AndroidInstaller`。安装包未做代码签名，Windows SmartScreen 可能提示未知发布者，确认来源后可选择「更多信息 → 仍要运行」。

## 支持格式

| 格式 | 说明 |
| --- | --- |
| `.apk` | 标准 Android 安装包 |
| `.apks` | Android App Bundle 导出的分卷包 |
| `.xapk` | 常见第三方分卷包，支持 OBB |
| `.apkm` | APKMirror 分卷包 |

模拟器为 x86_64 架构，只提供 ARM 原生库的应用可能无法运行；官方模拟器也不能保证兼容所有设备专属应用。

## 三引擎中心

| 引擎 | 性质 | 使用条件 |
| --- | --- | --- |
| Google 官方 Android Emulator | 随程序准备官方 Emulator/SDK 组件 | 首次使用需要网络下载系统镜像；支持 APK/APKS/XAPK/APKM 和 OBB |
| Android-x86 | 开源 x86 Android 镜像 + VirtualBox | 需自行准备 ISO 并安装 VirtualBox；首次在虚拟机窗口内完成系统安装 |
| Bliss OS | 开源 x86 Android 镜像 + VirtualBox | 官方公共镜像已暂停，仅归档版本；实验用途，兼容性有限 |

> Android-x86 / Bliss OS 不是 Windows 原生模拟器，也不能像官方引擎一样做到「装完即用」。它们通过 VirtualBox 建虚拟机，首次安装需要在虚拟机里完成；ISO 不随安装包分发。

## 快速开始

1. 安装或解压并启动「安卓安装器」。
2. 连接手机并开启 USB 调试，或点击「启动并使用」启动内置模拟器。
3. 把 APK/APKS/XAPK/APKM 拖进窗口，或点击「选择安装包」。
4. 确认设备后点击「安装到手机 / 安装并运行」。

无线调试：Android 11 及以上可在「开发者选项 → 无线调试」使用配对码连接；程序内点击「无线连接」按提示操作。

## 外部调用与文件关联

安装版会注册 `.apk` / `.apks` / `.xapk` / `.apkm` 文件关联。也可以从命令行把包转发给已运行的实例：

```powershell
AndroidInstaller.exe "C:\path\to\app.apk"
```

程序使用命名管道做单实例转发：第二次启动不会重复开窗口，而是把文件交给已运行的主窗口并置前。

## 从源码构建

环境要求：

- Windows 10 1809 / Windows 11，x64
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- 可选：Inno Setup 6（生成安装包）

```powershell
git clone https://github.com/l2920267419-dev/android-installer.git
cd android-installer

dotnet publish AndroidInstaller\AndroidInstaller.csproj `
  -c Release -r win-x64 --self-contained true -o publish
```

生成绿色目录：

```powershell
New-Item -ItemType Directory 安卓安装器 -Force
Copy-Item publish\* 安卓安装器 -Recurse -Force
```

生成安装包（需要 Inno Setup 6）：

```powershell
& "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" installer\安卓安装器.iss
```

构建输出在仓库根目录，安装包文件名固定为 `安卓安装器-Setup-x64.exe`。

## 项目结构

```text
android-installer/
├─ AndroidInstaller/          # WPF / .NET 8 源码
│  ├─ Assets/                 # 图标与 ADB 组件
│  ├─ Dialogs/                # 对话框与三引擎中心
│  ├─ Localization/           # 中英文文案
│  ├─ Models/                 # 数据模型
│  ├─ Services/               # ADB、模拟器、安装、设置
│  ├─ Styles/                 # 控件样式
│  └─ Themes/                 # 浅色/深色主题
├─ installer/                 # Inno Setup 脚本与说明
├─ docs/screenshots/          # README 截图
├─ README.md
├─ LICENSE
└─ CHANGELOG.md
```

## 已知限制

- 仅支持 Windows 10 1809+ / Windows 11 x64。
- 官方模拟器首次使用需要下载 SDK/系统镜像；下载失败通常是网络或代理问题。
- Android-x86 官方最新稳定版仍是 Android 9.0-r2 归档版；Bliss OS 官方公共镜像已暂停。
- Android-x86 / Bliss OS 的 VirtualBox 引擎需要本机安装 VirtualBox，且首次安装必须在虚拟机窗口内完成。
- x86_64 模拟器不保证运行仅含 ARM 原生库的应用。
- 安装包未签名，可能触发 SmartScreen；请只从本仓库 Releases 下载。

## 安全与隐私

- 程序不包含遥测或统计上报，不上传你选择的 APK 文件。
- 官方模拟器组件从 Google 官方地址下载；Android-x86 / Bliss OS 通过各自上游下载页获取。
- 只安装你有权安装和使用的应用；请遵守当地法律和应用许可。

## 第三方组件

`Assets/adb` 中的 `adb.exe`、`AdbWinApi.dll`、`AdbWinUsbApi.dll` 来自 Google Android SDK Platform-Tools，版本 37.0.3（ADB 1.0.41），依据 Apache License 2.0 分发。详见 [installer/ADB_NOTICE.txt](installer/ADB_NOTICE.txt)。

Android Emulator、Android-x86、Bliss OS 及其系统镜像分别受各自上游许可和服务条款约束；本项目不附带这些系统镜像。

## License

[MIT](LICENSE) © 2026 Luen

本项目与 Google、Android Open Source Project、Android-x86、Bliss OS 无隶属关系；产品名称仅用于说明兼容性。

## English

Android Installer is an open-source Windows 10/11 x64 utility for installing `.apk`, `.apks`, `.xapk` and `.apkm` packages on Android phones or a local Google Android Emulator. It also provides a three-engine center for the official emulator, Android-x86 and Bliss OS (the latter two require VirtualBox and a user-supplied ISO).

Download the latest build from [Releases](https://github.com/l2920267419-dev/android-installer/releases/latest). Source code is MIT-licensed. ADB binaries are distributed under Apache License 2.0; emulator system images are not bundled.
