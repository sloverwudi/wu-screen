# 无线副屏 v1.0.0

手机当 Windows 电脑的无线第二显示器：手机上实时看桌面、手指触摸控制鼠标键盘，配合虚拟显示驱动可在 Windows「显示设置」里把手机设成扩展屏。

## 下载哪个文件

| 文件 | 说明 |
|---|---|
| `WuScreen-v1.0.0-android.apk` | 安卓端（Android 5.0+，约 66 KB）。传到手机安装即可 |
| `WuScreenHost-v1.0.0-win64.exe` | 电脑主机程序（.NET Framework 4.x，免安装单文件，约 64 KB） |
| `WuScreen-VDD-Installer-v1.0.0.exe` | 虚拟副屏驱动安装器（管理员运行一次，装完显示设置多一块显示器并自动切扩展） |
| `WuScreen-VDD-24.12.24.zip` | 虚拟显示驱动包（Virtual Display Driver 24.12.24，解压到安装器同目录的 `虚拟副屏驱动` 文件夹） |
| `WuScreen-v1.0.0-UserGuide.md` | 使用说明（布置步骤、手势、FAQ） |

## 本版包含

- **完整显示桌面**：进程 DPI 感知 + `GetDC(0)`/`StretchBlt` 一步缩放，150% 缩放笔记本不再只抓到左上角一块；1280 宽推流实测约 22 fps / 20 Mbps
- **手机看到鼠标指针**：每帧用 `GetCursorInfo`/`DrawIconEx` 按比例叠加系统光标，指针不在投屏屏上时不画
- **Windows 显示设置可选副屏**：虚拟显示驱动 24.12.24 装成真实显示器，自动切扩展模式并保持主屏分辨率不变；重复安装幂等
- **多屏投屏目标**：主机界面下拉选「主屏=镜像 / 副屏=扩展」，选择会被记住
- **安卓端**：连接后自动横屏全屏、单指移动/点按/长按拖拽、双指滚轮、右键/Win/Esc/Enter/Ctrl+C/文字输入

## 快速开始

1. 解压 `WuScreen-VDD-24.12.24.zip` 为 `虚拟副屏驱动` 文件夹，和 `WuScreen-VDD-Installer-v1.0.0.exe` 放同一目录，右键以管理员身份运行安装器
2. 运行 `WuScreenHost-v1.0.0-win64.exe`，选投屏内容（主屏=镜像 / 副屏=扩展）
3. 手机安装 `WuScreen-v1.0.0-android.apk`，连同一 WiFi，打开 App 点电脑名即可

源码与编译方式见仓库根目录 README。