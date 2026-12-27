# 无线副屏 · WuScreen

把安卓手机当成 Windows 电脑的**无线第二显示器**：手机上实时显示电脑桌面，手指触摸直接控制鼠标、滚轮和打字。
配合虚拟显示驱动，Windows「显示设置」里会多出一块真实可选的显示器，可以设成「扩展」，把窗口拖到手机上。

- 电脑端：单个绿色 exe（.NET Framework 4.x，无需安装）
- 手机端：单个 APK（Android 5.0+，锁横屏全屏）
- 扩展屏：一个安装器一次性装上开源虚拟显示驱动（Virtual Display Driver 24.12.24）

## 下载

**最新版：[Releases · v1.0.0](https://github.com/sloverwudi/wu-screen/releases/latest)**

| 文件 | 用途 |
|---|---|
| `WuScreen-v1.0.0-android.apk` | 手机端，传到安卓手机安装 |
| `WuScreenHost-v1.0.0-win64.exe` | 电脑主机，双击运行 |
| `WuScreen-VDD-Installer-v1.0.0.exe` | 虚拟副屏驱动安装器（管理员运行一次） |
| `WuScreen-VDD-24.12.24.zip` | 驱动包，解压为 `虚拟副屏驱动` 文件夹与安装器放同目录 |
| `WuScreen-v1.0.0-UserGuide.md` | 使用说明 |

也可以直接使用仓库内 `dist/` 目录里的同名中文文件。

## 效果

| 电脑主机界面 | Windows 显示设置多出「2」号屏 | 手机上带鼠标指针 |
|---|---|---|
| ![主机](screenshots/无线副屏主机界面.png) | ![显示设置](screenshots/Windows显示设置_虚拟副屏.png) | ![指针](screenshots/鼠标指针显示效果.png) |

实测：笔记本 2560×1600 主屏 + 1920×1080 虚拟副屏，1280 宽推流约 **22 fps / 20 Mbps**，触摸拖窗口、打字均可用。

## 快速使用

1. **装虚拟副屏驱动**（只需一次，管理员）：右键 `dist\安装虚拟副屏驱动.exe` → 以管理员身份运行。
   装完 Windows 显示设置里会出现第二块显示器，并自动切成「扩展」模式。
   > 不想用扩展屏、只想镜像主屏？这一步可以跳过。
2. **开电脑主机**：双击 `dist\无线副屏主机-WuScreenHost.exe`。
   界面里选「投屏内容」：主屏=镜像（手机显示和电脑屏一样）／副屏=扩展（手机=第二块屏，把窗口拖过去）。
   记下界面显示的连接密码（默认空）和 IP。
3. **装手机端**：把 `dist\无线副屏.apk` 传到手机安装（允许未知来源）。
4. **连接**：手机和电脑连同一个 WiFi/热点 → 打开 App → 列表里点你的电脑名 → 自动横屏全屏显示桌面。
   - 单指拖动 = 移动鼠标，轻点 = 左键单击，双击 = 双击
   - 长按拖动 = 拖拽窗口；两指上下滑 = 滚轮
   - 底部工具条：右键、Win 键、Esc、Enter、Ctrl+C、软键盘输入

## 原理与协议

电脑端抓屏 → 缩放 → JPEG 编码 → TCP 推给手机；手机把触摸/手势转成鼠标键盘指令发回电脑。

| 端口 | 协议 | 用途 |
|---|---|---|
| UDP 47800 | 广播 JSON | 局域网发现：`{"svc":"wuscreen","name":...,"ip":...,"video":47801,"ctrl":47802,"w":,"h":,"target":"primary\|extended"}` |
| TCP 47801 | 自定义 | 视频流：手机先发一行 `{"name","pw","q","fps"}` 握手，电脑回 `[4字节大端长度][4字节帧序号][JPEG]`，只发变化帧 + 2 秒保活 |
| TCP 47802 | 换行 JSON | 控制：`{"t":"m","a":"move\|rmove\|down\|up","x","y","dx","dy"}`、`{"t":"click","a":"left\|right"}`、`{"t":"w","d":±n}`、`{"t":"k","k":"esc\|enter\|win_d\|ctrl_c"}`、`{"t":"txt","s":"..."}`、`{"t":"ping"}` → `pong` |

几个实现上必须做对的点（否则会出现「画面只看到左上角一块」「手机看不到全部桌面」）：

- **进程必须 DPI 感知**：`SetProcessDpiAwarenessContext(-4)`（回退 `SetProcessDpiAwareness(2)` / `SetProcessDPIAware()`）。
  否则 150% 缩放的笔记本上报逻辑分辨率，`CopyFromScreen` 只能抓到物理屏左上角一块。
- **抓屏后一步缩放**：`GetDC(0)` + `StretchBlt` 直接缩到目标宽（缩小 ≥1.9 倍用 `COLORONCOLOR`，否则 `HALFTONE`），
  比 `CopyFromScreen` + `DrawImage` 快得多（9.5 fps → 22 fps）。变化检测在缩放后的帧上做哈希。
- **鼠标指针要自己画**：屏幕捕获不含指针。每帧用 `GetCursorInfo`/`GetCursorPos`/`GetIconInfo` 取指针与热点，
  按输出/源比例换算大小和落点，`DrawIconEx(..., DI_NORMAL)` 叠到帧上；指针不在投屏那块屏时不画。
- **多屏支持**：`EnumDisplayMonitors` 枚举后按「主屏/扩展」选择目标屏，触摸归一化坐标映射到该屏并钳制；
  记住的是类型（primary/extended）而不是设备名，因为驱动重装后 `\\.\DISPLAY10` 会变成 `\\.\DISPLAY11`。

## 目录结构

```
windows-host/   电脑端源码（C#，单文件 WuScreenHost.cs）+ build.ps1 一键编译
android/        安卓工程（Java，包名 com.wu.wuscreen）+ build-apk.ps1
vdd-installer/  虚拟显示驱动安装器源码（vdd_install.cs）+ 显示模式小工具（dispmode.cs）
dist/           已编译成品：APK、主机 EXE、驱动安装器、驱动包、使用说明
screenshots/    效果截图
```

## 自己编译

电脑端（Windows 自带 .NET Framework 编译器，不需要 VS）：

```powershell
powershell -ExecutionPolicy Bypass -File windows-host\build.ps1
# 产物：windows-host\dist\WuScreenHost.exe
```

驱动安装器：

```powershell
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize+ /platform:x64 /target:exe `
  /codepage:65001 /reference:System.Windows.Forms.dll /out:vdd-installer\dist\安装虚拟副屏驱动.exe vdd-installer\vdd_install.cs
```

安卓端（JDK 17 + Android SDK 34 + Gradle 8.7，工程路径请用纯 ASCII 路径，中文路径会让 AGP 编译失败）：

```powershell
powershell -ExecutionPolicy Bypass -File android\build-apk.ps1
# 产物：android\app\build\outputs\apk\debug\app-debug.apk
```

## 发版流程

仓库带 tag 触发的发布工作流 `.github/workflows/release.yml`：推送一个 `v*` tag（如 `v1.0.1`）即自动把 `dist/` 打包成 Release 附件并发布；
若 `.github/release-notes-<tag>.md` 存在则用作发布说明，否则生成默认说明。

## 第三方

- `dist/虚拟副屏驱动/` 是 [Virtual Display Driver](https://github.com/Virtual-Drivers/Virtual-Display-Driver)（MikeTheTech / MttVDD，MIT License）**24.12.24** 版的二进制发布物，
  用于让 Windows 识别一块虚拟显示器。安装器只做「建设备节点 + 装驱动 + 切扩展模式」。
  > 注意：**26.x 版在 Win10 22H2 上不出屏**（设备正常但屏幕不出现，社区已知问题），本仓库固定用 24.12.24。
- 本仓库其余代码为原创，MIT License。

## 已知问题

- 电脑端窗口标题「无线副屏 · 电脑主机」；防火墙首次运行请允许专用网络访问（UDP 47800 / TCP 47801-47802）。
- 同一网段才能发现；跨网段可在 App 里手动填 IP。
- 电脑端分辨率/缩放改动后，重开一次主机程序即可。
- 驱动重装后虚拟屏设备号可能变化，主机按「扩展=第一块非主屏」自动匹配，无需重新设置。
