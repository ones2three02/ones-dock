<div align="center">

# LucDock

**献给 Windows 10 / 11 的极简灵动桌面美学套件**  
*Minimalist, high-refresh-rate (60–360Hz+) desktop beautification suite for Windows 10/11*

![Version](https://img.shields.io/badge/version-v4.0.0-0067C0?style=flat-square)
![Platform](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011%20x64-0284C7?style=flat-square)
![Refresh Rate](https://img.shields.io/badge/VSync-60--360Hz+-10B981?style=flat-square)
![Languages](https://img.shields.io/badge/i18n-10%20Languages-EA580C?style=flat-square)
![License](https://img.shields.io/badge/license-MIT-475569?style=flat-square)

**零广告 · 零残留 · 零外部依赖 · 完全开源透明 · 随时一键无损还原**

[快速下载](#-下载与安装) · [核心功能](#-核心功能一览) · [使用指南](#-用户指南与常用技巧) · [注意事项与 FAQ](#-注意事项与常见问题) · [源码编译](#-开源透明与自行编译)

</div>

---

> **📢 更名与升级公告**：本项目原名 `MacDock`，自 **`v4.0.0`** 起已**正式更名为 `LucDock`**。老用户使用无损增量补丁包即可平滑迁移，100% 保留原有应用栏、主题、小组件布局、冰箱贴及自定义图标。

---

## 📦 下载与安装

请前往右侧 **[Releases 页面](https://github.com/liangyuheng030-hub/LucDock/releases/latest)** 下载：

| 安装包 | 适用人群 | 安装方式 |
| --- | --- | --- |
| **`LucDock_Portable.zip`** | **新用户**（首次安装） | 解压至任意固定文件夹（如 `D:\LucDock`），双击 **`在新电脑一键安装.bat`** |
| **`LucDock_Patch_v4.0.0.zip`** | **老用户**（旧版 `MacDock` 或旧版 `LucDock` 升级） | 解压后双击 **`一键打补丁更新.bat`**，或在「自定义中心 → 交互与一键切换」导入 `.zip` |

> **提示**：安装完成后，程序会自动全盘识别你电脑中真实安装的软件（桌面程序 + 微软商店应用 + 绿色软件），绝不塞入作者个人的预设列表。

---

## ✨ 核心功能一览

- **灵动高刷底栏（Dock）**
  - 原生 GPU 驱动，自动适配 60 / 120 / 144 / 165 / 240 / 360Hz+ 高刷屏；静止后极低 CPU 占用。
  - 同应用多窗口智能聚合，鼠标悬停即可毛玻璃预览切换，支持实时消息角标与控制面板独立图标。
  - 全屏游戏/看剧自动隐身零打扰，最大化窗口时鼠标贴底边轻唤出现。
- **纯净系统托盘**
  - 同时兼容 **Windows 10**（`ToolbarWindow32` 直读）与 **Windows 11**（XAML 溢出窗桥接），支持左/右键原生菜单，软件退出后迅速收缩消失。
- **桌面文件专区 & QuickLook 极速预览**
  - 图片/视频以满幅圆角纯图画廊展示，悬停才浮现名称，支持分类筛选与拖放整理。
  - 选中文件按 **空格键** 或 **鼠标中键** 瞬间弹出苹果级 QuickLook 大图预览（零文件锁定）；右上角一键折叠为迷你胶囊。
- **模块化桌面小组件**
  - 内置极简时钟（数字 / 翻页 / 表盘）、离线农历与二十四节气、节日倒计时、**实时天气（自动定位 / 手动城市）**、桌面待办、番茄钟、**CPU / 内存 / GPU 监控**。
  - 独立组件拖近另一组件时会亮起蓝色呼吸光晕与实时占位预览，松手即可 **磁吸融合**。
  - **平时悬停零打扰，双击任意小组件** 平滑弹出 `S / M / L` 尺寸与拆分控制条。
- **沉浸式音乐生态**
  - 自动识别 QQ 音乐 / 网易云 / Spotify / PotPlayer / 浏览器等媒体源，无封面时自动补全高清专辑封面与中英/中日双语滚动歌词。
  - 底部附带 WASAPI 实时频谱音乐律动条，自动提取专辑封面主色随节拍跳动；支持独立应用音量调节。
- **系统级深度效率融合**
  - **Win 键专属开始面板**：内置 **磁吸冰箱贴**（随手写灵感/提醒，点击换色，右键删除）。
  - **Spotlight 全局搜索**：搜应用、算数学公式、支持 `Tab` 循环切换、内嵌 Google / Bing / 百度切换及 Everything 毫秒全盘搜。
  - **Fluent 2 控制中心**：实时查看联网状态与 **原生 WLAN Wi-Fi 列表直连**、夜间护眼暖屏、显示器 DDC/CI 硬件亮度调节及缺失引导。
  - **农历节气双行日历**：离线精准农历、闰月、二十四节气与全球 10 地区传统节日。
- **4 套 Fluent 2 主题 × 10 国语言**
  - 纯白浅色 / 暖珊瑚 / 海浪蓝 / 暗夜深空（底栏、弹层、搜索、文件区与右键菜单全栈同步）。
  - 简体中文 / 繁體中文 / English / 日本語 / 한국어 / Español / Français / Deutsch / Русский / Português 零重启瞬时热切换。

---

## 📖 用户指南与常用技巧

| 操作 | 效果 |
| --- | --- |
| **右键 Dock 空白处** | 打开自定义中心、切换布局模式、或直接「退出美化（保留全部设置）」 |
| **右键「此电脑」图标** | 一键直达 快速访问 / 下载 / 桌面 / 文档 |
| **悬停多窗口应用图标** | 弹出毛玻璃预览列表，支持单个切换或一键关闭全部 |
| **双击桌面小组件** | 弹出 `S / M / L` 尺寸切换与独立拆分/融合控制条（再点确认或空白处收起） |
| **拖动独立小组件** | 靠近其他小组件出现蓝色光晕后松手，自动磁吸融合为一组 |
| **桌面文件专区按 `Space` / 中键** | 极速弹出 QuickLook 高清预览（不锁定文件） |
| **桌面文件专区按 `F2` / `Ctrl + V`** | 原地重命名文件 / 将剪贴板截图直接粘贴保存至桌面 |
| **按下 `Win` 键** | 唤出专属开始面板与磁吸冰箱贴 |
| **Spotlight 搜索框按 `Tab`** | 快速循环切换搜索结果项 |
| **退出美化但保留配置** | 自定义中心侧边栏「退出美化（保留设置）」或 Tab 5「退出程序」；下次双击 `LucDock.exe` 原样恢复 |
| **彻底卸载还原** | 双击目录内的 **`在新电脑一键卸载还原.bat`**，3 秒恢复原装 Windows 任务栏与桌面图标 |

---

## ⚠️ 注意事项与常见问题（FAQ）

1. **Windows SmartScreen / 杀毒软件提示怎么办？**
   - 本程序为个人开源绿色软件，**未购买昂贵的商业 EV 代码签名证书**，部分电脑首次运行可能弹出「Windows 已保护你的电脑」或 Defender 误报。
   - 全部 C# 源代码均已在本仓库公开，可自行审查或使用下方命令重新编译。运行前可点击「更多信息 → 仍要运行」；如移动了文件夹位置，请重新双击一次 `在新电脑一键安装.bat` 以刷新开机启动路径。
2. **为什么外接显示器亮度条拖不动 / 提示未开启 DDC/CI？**
   - 硬件亮度调节依赖显示器自身的 **DDC/CI** 协议。请在显示器物理按键 OSD 菜单中将 `DDC/CI` 设为 **开启**（部分笔记本内置屏或老旧转接头不支持该协议，可点击控制中心提示中的「开启指引」跳转 Windows 显示设置）。
3. **为什么夜间护眼暖屏点击后提示未初始化？**
   - 部分新装系统尚未生成 Windows 夜间模式注册表状态，只需先在系统设置中手动开启一次夜间模式即可恢复正常联动控制。
4. **为什么 QQ 音乐无法在桌面小组件里拖动播放进度条？**
   - 进度条默认开启；PotPlayer / Edge / Chrome / Spotify 等均支持外部直接拖动，但 QQ 音乐客户端本身的 Windows SMTC 接口暂不开放外部 `Seek` 控制，属于播放器自身限制。
5. **移动安装文件夹后开机不自启了？**
   - 计划任务 `LucDock_FastBoot` 记录的是安装时的绝对路径。搬移文件夹后只需重新双击一次 `在新电脑一键安装.bat` 即可刷新。
6. **关于联网与隐私安全**
   - `LucDock` **不收集、不上传任何个人隐私、聊天记录或桌面文件列表**，所有配置（`prefs.json` / `apps.json` / `todos.json` / `fridge_notes.json`）均仅保存在本地程序目录。
   - 仅在以下按需功能发起公开只读请求：
     - **天气与粗略定位**：`Open-Meteo`、`wttr.in`（天气兜底）、`ipwho.is`（仅当开启天气自动定位时按公网 IP 查询城市）
     - **专辑封面与歌词匹配**：网易云音乐、QQ 音乐、`LRCLIB`、`iTunes` 公开只读接口
     - **外语歌词翻译**：`Google Translate` 与 `MyMemory` 兜底（仅当小组件开启「双语翻译」开关时按需触发，关闭开关后不发送翻译请求）

---

## 🔍 开源透明与自行编译

本仓库公开了 **`LucDock v4.0.0`** 的全部源代码与部署脚本，欢迎任何开发者审计、反馈或二次开发。

### 目录结构
```text
LucDock/
├── LucDock.cs              # 主程序入口、Dock 引擎、启动台、IPC、快捷键与窗口跟踪
├── ControlPopups.cs        # 控制中心、原生 Wi-Fi、开始面板（磁吸冰箱贴）、农历日历、托盘弹窗
├── DesktopShelfWindow.cs   # 桌面文件专区、纯图画廊与 QuickLook 极速预览
├── WidgetsWindow.cs        # 模块化桌面小组件、磁吸融合引擎、天气与 SMTC 媒体桥接
├── LyricsEngine.cs         # 在线高清封面与中英/中日双语歌词匹配缓存引擎
├── VisualizerWindow.cs     # WASAPI 实时频谱音乐律动条
├── SpotlightWindow.cs      # 全局极速搜索（应用 / 算式 / Everything / 网页引擎）
├── SettingsWindow.cs       # 自定义中心 UI、配置模型（DockPrefs）与主题配色
├── NativeTrayBridge.cs     # Win10 ToolbarWindow32 与 Win11 XAML 系统托盘桥接
├── Localization.cs         # 10 国语言本土化词典（526 条词条）
├── PortableSetup.ps1       # 新电脑一键部署与全盘零预设软件自动发现脚本
├── PortableRestore.ps1     # 一键彻底还原原装 Windows 任务栏与桌面图标脚本
├── ApplyPatch.ps1          # 无损增量补丁热更新脚本（自动迁移 MacDock -> LucDock）
└── *.bat                   # 便捷双击启动器
```

### 使用 Windows 自带 `.NET Framework 4.x` 自行编译（零第三方依赖）

只需 Windows 自带 `csc.exe` 即可从源码直接编译出 `LucDock.exe`（严守 **C# 5** 语法，`/warn:4 /warnaserror` 零警告）：

```powershell
$csc   = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$wpf   = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF'
$fx    = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$wmDir = 'C:\Windows\System32\WinMetadata'
$cs    = Get-ChildItem -Filter '*.cs' | Sort-Object Name | ForEach-Object { $_.FullName }

& $csc /nologo /target:winexe /platform:x64 /optimize+ /warn:4 /warnaserror /out:LucDock.exe `
  "/r:$wpf\PresentationCore.dll" "/r:$wpf\PresentationFramework.dll" "/r:$wpf\WindowsBase.dll" `
  "/r:$wpf\UIAutomationClient.dll" "/r:$wpf\UIAutomationTypes.dll" `
  /r:System.Xaml.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
  /r:System.Web.Extensions.dll /r:System.Core.dll /r:System.Net.Http.dll `
  /r:System.Runtime.Serialization.dll /r:Microsoft.CSharp.dll `
  "/r:$wmDir\Windows.Foundation.winmd" "/r:$wmDir\Windows.Media.winmd" "/r:$wmDir\Windows.Storage.winmd" `
  "/r:$fx\System.Runtime.dll" "/r:$fx\System.Runtime.WindowsRuntime.dll" `
  "/r:$fx\System.Runtime.InteropServices.WindowsRuntime.dll" @cs
```

---

## English Overview

**LucDock** (`v4.0.0`, formerly `MacDock`) is a fully open-source (MIT), zero-ad, zero-dependency, high-refresh-rate (`60–360Hz+`) minimalist desktop suite for **Windows 10 & Windows 11**.

- **New users**: Download [`LucDock_Portable.zip`](https://github.com/liangyuheng030-hub/LucDock/releases/latest), unzip to a fixed folder, and double-click `在新电脑一键安装.bat`.
- **Existing MacDock users**: Download `LucDock_Patch_v4.0.0.zip` and double-click `一键打补丁更新.bat` for a lossless migration preserving 100% of apps, themes, widgets, and fridge magnets.
- **Full transparency**: All 10 C# source files (`C# 5`, zero warnings under `/warn:4 /warnaserror`) and PowerShell scripts are published right here in this repository so anyone can audit or compile `LucDock.exe` directly with the built-in .NET Framework 4.x compiler.
- **Privacy**: No telemetry, no account required, no ads. All settings stay locally in the app folder.
- **Uninstall**: Double-click `在新电脑一键卸载还原.bat` to restore your native Windows taskbar and desktop icons in seconds.

---

## 📄 开源协议

本项目基于 **[MIT License](LICENSE)** 开源发布。如果你喜欢 **LucDock**，欢迎点亮右上角 **Star ⭐** 支持！遇到问题或有好点子，欢迎提交 **[Issue](https://github.com/liangyuheng030-hub/LucDock/issues)**。
