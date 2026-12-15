# GlassSwitcher

**为 Windows 10 / 11 打造的苹果毛玻璃风格应用切换器（macOS-style `Cmd + Tab` for Windows）。**

单文件仅约 **67 KB**，零第三方依赖（基于 Windows 原生内置 `.NET Framework 4.8`），实测 20 个应用同时运行时呼出延迟仅 **~11 ms**、切项仅 **0.007 ms**。

---

## 核心特性

- **像 macOS 一样按 App 聚合**：`Alt + Tab` 中每个应用只占 **1 个图标**；切换过去时，自动把该应用的所有窗口（含已最小化窗口）一起提到最前面，彻底告别浏览器标签页和多窗口刷屏。
- **Mac Dock 风格任务栏左键单击**：左键单击 Windows 任务栏上的多窗口应用图标时，不再弹出烦人的二次选择缩略图框，**点一下直接把该软件的全部窗口一起弹到最前面**（未启动应用、单窗口应用、右键菜单、`Shift+点击` 新开窗口及悬停预览完全保留，可在托盘随时开关）。
- **macOS 风格毛玻璃胶囊界面**：实时桌面模糊提色（Vibrancy）+ `26px` 大圆角 + 双层高光玻璃描边 + 零着色器 14 阶柔和环境阴影，支持 **深色毛玻璃 / 浅色毛玻璃 / 跟随系统** 一键切换。
- **同应用窗口切换 (`Alt + ~`)**：按 `Alt + ~` 弹出同款毛玻璃窗口列表卡片，清晰展示当前 App 的所有窗口标题并快速切换。
- **极致轻快，零运行库依赖**：单文件原生编译，无需安装 .NET 8 / VC++ 运行库，任何 Windows 10 / 11 电脑开箱即用。
- **托盘内置实用开关**：右键系统托盘图标可直接切换主题、图标尺寸、**开机自动启动**，以及一键**隐藏原生 Edge 标签页占格**。

---

## 快速安装（任意 Windows 10 / 11 电脑）

### 方式一：PowerShell 一行命令安装（推荐）

打开 PowerShell，粘贴运行：

```powershell
irm https://raw.githubusercontent.com/GodHu777777/GlassSwitcher/main/install.ps1 | iex
```

该脚本会自动完成（无需管理员权限）：
1. 从 GitHub Releases 下载最新版 `GlassSwitcher.exe` 到 `%LOCALAPPDATA%\Programs\GlassSwitcher`
2. 关闭 Windows 原生 Edge 标签页出现在 `Alt + Tab` 中的设置
3. 添加当前用户开机自启并立即启动

### 方式二：直接下载单文件绿色版

1. 前往 [Releases 页面](https://github.com/GodHu777777/GlassSwitcher/releases/latest) 下载 `GlassSwitcher.exe`
2. 双击直接运行即可生效
3. 如需开机自启，右键右下角托盘蓝色图标，勾选 **「开机自动启动」** 即可

---

## 快捷键一览

| 快捷键 | 功能（对标 macOS） |
| :--- | :--- |
| `Alt + Tab` | 按 App 切换（并将该 App 所有窗口置顶） |
| `Alt + Shift + Tab` | 反向切换 App |
| `Alt + ~`（Tab 上方键） | 在当前 App 的多个窗口间切换（在 App 面板中按 `~` 为反向选上一个 App） |
| 方向键 / 鼠标点击 | 自由选择目标应用或窗口 |
| `Alt + Tab` 时按 `Q` | 关闭当前选中的应用 / 窗口（对应 Mac `Cmd + Tab` → `Q`） |
| `Esc` | 取消并关闭切换面板 |

---

## 卸载方式

在 PowerShell 中运行：

```powershell
irm https://raw.githubusercontent.com/GodHu777777/GlassSwitcher/main/uninstall.ps1 | iex
```

或直接在托盘退出程序、取消勾选「开机自动启动」后删除 `GlassSwitcher.exe`。

---

## 从源码编译

Windows 10 / 11 系统自带 `.NET Framework 4.8` 编译器，无需安装 Visual Studio：

```powershell
git clone https://github.com/GodHu777777/GlassSwitcher.git
cd GlassSwitcher
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

编译将在 1 秒内生成单文件 `GlassSwitcher.exe`。

---

## 管理员权限窗口说明

默认以普通权限静默运行（开机无 UAC 弹窗）。如果当前焦点停留在「以管理员身份运行」的窗口（例如任务管理器）中，Windows 安全机制会暂时交由系统原生 `Alt + Tab` 处理。如需在管理员窗口下也能接管，以管理员身份运行 `GlassSwitcher.exe` 即可。

## License

[MIT](LICENSE)
