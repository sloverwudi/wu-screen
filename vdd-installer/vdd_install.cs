// 虚拟副屏驱动 安装器（无线副屏配套）
// 作用：把同目录「虚拟副屏驱动」文件夹里的 Virtual Display Driver(MttVDD) 安装成一个
//       根枚举的虚拟显示器。装好后 Windows 设置 → 系统 → 显示 里会出现第二块屏“虚拟显示器”，
//       可以在那里选“扩展这些显示器 / 复制这些显示器”，相当于把手机当成 Windows 的副屏来用。
// 用法：双击运行（会自动请求管理员权限，点“是”）。
//       卸载：运行本程序时加参数 --uninstall
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;

static class VddInstall
{
    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr SetupDiCreateDeviceInfoList(ref Guid ClassGuid, IntPtr hwndParent);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiCreateDeviceInfo(IntPtr DeviceInfoSet, string DeviceName, ref Guid ClassGuid, string DeviceDescription, IntPtr hwndParent, int CreationFlags, ref SP_DEVINFO_DATA DeviceInfoData);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiSetDeviceRegistryProperty(IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA DeviceInfoData, int Property, byte[] PropertyBuffer, int PropertyBufferSize);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiCallClassInstaller(int InstallFunction, IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA DeviceInfoData);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);
    [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool UpdateDriverForPlugAndPlayDevices(IntPtr hwndParent, string HardwareId, string FullInfPath, uint InstallFlags, out bool bRebootRequired);

    // --- 显示拓扑 / 分辨率相关 ---
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion; public short dmDriverVersion; public short dmSize; public short dmDriverExtra; public int dmFields;
        public int dmPositionX; public int dmPositionY; public int dmDisplayOrientation; public int dmDisplayFixedOutput;
        public short dmColor; public short dmDuplex; public short dmYResolution; public short dmTTOption; public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels; public int dmBitsPerPel; public int dmPelsWidth; public int dmPelsHeight;
        public int dmDisplayFlags; public int dmDisplayFrequency;
        public int dmICMMethod; public int dmICMIntent; public int dmMediaType; public int dmDitherType;
        public int dmReserved1; public int dmReserved2; public int dmPanningWidth; public int dmPanningHeight;
    }
    [DllImport("user32.dll", CharSet = CharSet.Ansi)]
    static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DEVMODE devMode);
    [DllImport("user32.dll", CharSet = CharSet.Ansi)]
    static extern int ChangeDisplaySettingsEx(string lpszDeviceName, ref DEVMODE lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")]
    static extern int SetDisplayConfig(uint numPathArrayElements, IntPtr pathArray, uint numModeInfoArrayElements, IntPtr modeInfoArray, uint flags);
    const uint SDC_TOPOLOGY_EXTEND = 0x4;
    const uint SDC_TOPOLOGY_CLONE = 0x2;
    const uint SDC_APPLY = 0x80;
    const uint SDC_SAVE_TO_DATABASE = 0x200;
    const int ENUM_CURRENT_SETTINGS = -1;

    const string HWID = "Root\\MttVDD";
    const string CLASS_GUID = "4D36E968-E325-11CE-BFC1-08002BE10318";   // Display
    static bool isQuiet = false;
    static readonly string LogPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "安装日志.txt");

    static void Out(string s)
    {
        Console.WriteLine(s);
        try { File.AppendAllText(LogPath, s + "\r\n", Encoding.UTF8); } catch (Exception) { }
    }

    static int Main(string[] args)
    {
        try { SetProcessDPIAware(); } catch (Exception) { }
        bool uninstall = false;
        foreach (string a in args) if (a == "--uninstall" || a == "/uninstall") uninstall = true;
        isQuiet = Array.IndexOf(args, "--quiet") >= 0;
        if (!IsAdmin())
        {
            // 不是管理员：弹出 UAC 重新以管理员身份启动自己
            try
            {
                string relaunch = (uninstall ? "--uninstall " : "") + "--elevated" + (isQuiet ? " --quiet" : "");
                ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath, relaunch);
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                Process.Start(psi);
            }
            catch (Exception) { Out("没有获得管理员权限，安装已取消。"); Pause(); }
            return 0;
        }
        try { File.WriteAllText(LogPath, "", Encoding.UTF8); } catch (Exception) { }
        bool quiet = isQuiet;
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string pkg = Path.Combine(baseDir, "虚拟副屏驱动");
        string inf = Path.Combine(pkg, "MttVDD.inf");

        Out("==============================================");
        Out(uninstall ? "  卸载 虚拟副屏驱动" : "  安装 虚拟副屏驱动（让 Windows 多出一块虚拟显示器）");
        Out("==============================================");
        int before = Screen.AllScreens.Length;
        Out("当前显示器数量：" + before);

        if (uninstall) return DoUninstall(quiet);
        if (!File.Exists(inf)) { Out("找不到驱动文件：" + inf); Pause(); return 1; }

        // 1) 把分辨率配置文件放到驱动默认位置 C:\VirtualDisplayDriver\vdd_settings.xml
        try
        {
            string cfgDir = @"C:\VirtualDisplayDriver";
            Directory.CreateDirectory(cfgDir);
            string srcXml = Path.Combine(pkg, "vdd_settings.xml");
            string dstXml = Path.Combine(cfgDir, "vdd_settings.xml");
            if (File.Exists(srcXml) && !File.Exists(dstXml)) { File.Copy(srcXml, dstXml); Out("已写入分辨率配置：" + dstXml); }
            else if (File.Exists(srcXml) && File.Exists(dstXml)) { Out("已存在分辨率配置（保留不动）：" + dstXml); }
        }
        catch (Exception ex) { Out("写配置文件失败（不影响安装）：" + ex.Message); }

        // 2) 创建根枚举设备节点 Root\MttVDD —— 如果已经存在（之前装过），就不再新建，避免多出第二块虚拟屏
        bool existed = false;
        try
        {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\ROOT\MTTVDD"))
            {
                if (k != null && k.GetSubKeyNames().Length > 0) existed = true;
            }
        }
        catch (Exception) { }
        if (existed)
        {
            Out("检测到已有虚拟显示设备，直接更新驱动…");
        }
        else
        {
        Guid guid = new Guid(CLASS_GUID);
        IntPtr hSet = SetupDiCreateDeviceInfoList(ref guid, IntPtr.Zero);
        if (hSet == IntPtr.Zero || hSet == new IntPtr(-1))
        {
            Out("SetupDiCreateDeviceInfoList 失败：" + Marshal.GetLastWin32Error());
        }
        else
        {
            SP_DEVINFO_DATA did = new SP_DEVINFO_DATA();
            did.cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
            bool created = SetupDiCreateDeviceInfo(hSet, "MttVDD", ref guid, "Virtual Display Driver", IntPtr.Zero, 1, ref did);
            int err = Marshal.GetLastWin32Error();
            if (!created)
            {
                // 设备可能已经存在（ERROR_DEVINST_ALREADY_EXISTS = 0xE0000303），继续走驱动安装即可
                Out("创建设备节点返回 false（err=" + err + "，已存在可忽略）");
            }
            else
            {
                byte[] hwid = Encoding.Unicode.GetBytes(HWID + "\0\0");
                bool okProp = SetupDiSetDeviceRegistryProperty(hSet, ref did, 1, hwid, hwid.Length);   // SPDRP_HARDWAREID
                Out("设置硬件ID：" + (okProp ? "OK" : "失败 err=" + Marshal.GetLastWin32Error()));
                bool okReg = SetupDiCallClassInstaller(0x19, hSet, ref did);                           // DIF_REGISTERDEVICE
                Out("注册设备节点：" + (okReg ? "OK" : "失败 err=" + Marshal.GetLastWin32Error()));
            }
            SetupDiDestroyDeviceInfoList(hSet);
        }
        }

        // 3) 安装驱动包
        int pw0, ph0;
        string pdev = GetPrimaryMode(out pw0, out ph0);
        bool reboot = false;
        bool ok = UpdateDriverForPlugAndPlayDevices(IntPtr.Zero, HWID, inf, 1 /*INSTALLFLAG_FORCE*/, out reboot);
        int e2 = Marshal.GetLastWin32Error();
        Out("安装驱动：" + (ok ? "成功" : "失败 err=" + e2) + (reboot ? "（提示需要重启）" : ""));

        // 4) 等虚拟显示器出现；如果系统默认把它设成了“复制”，自动切成“扩展”，并保证主屏分辨率不变
        int after = before;
        if (ok)
        {
            for (int i = 0; i < 24 && after <= before; i++) { System.Threading.Thread.Sleep(500); after = Screen.AllScreens.Length; }
            if (after <= before)
            {
                int r = SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, SDC_TOPOLOGY_EXTEND | SDC_APPLY);
                Out("切换为扩展模式：" + (r == 0 ? "OK" : "err=" + r));
                for (int i = 0; i < 12 && after <= before; i++) { System.Threading.Thread.Sleep(500); after = Screen.AllScreens.Length; }
            }
            if (after > before)
            {
                RestoreMode(pdev, pw0, ph0);
                for (int i = 0; i < Screen.AllScreens.Length; i++)
                {
                    Screen s = Screen.AllScreens[i];
                    Out("  显示器 " + (i + 1) + "：" + s.DeviceName + "  " + s.Bounds.Width + "×" + s.Bounds.Height + " @(" + s.Bounds.X + "," + s.Bounds.Y + ")" + (s.Primary ? "  主屏" : "  副屏"));
                }
            }
        }
        Out("安装后显示器数量：" + after);
        if (ok)
        {
            Out("");
            Out("完成！接下来：");
            Out("  1. 右键桌面 → 显示设置，能看到两块屏：“1”是笔记本屏幕，“2”是虚拟副屏（已自动设为扩展）");
            Out("  2. 可在 显示设置 里点选“2”改分辨率/位置，或在“多显示器”一栏切换 扩展 / 复制 / 只在 1 上显示");
            Out("  3. 打开 WuScreenHost.exe，把“投屏内容”选为“副屏（扩展）”，再用手机连接");
            Out("提示：不想用虚拟屏时，在 显示设置 里改回“仅在 1 上显示”，或运行本程序卸载（加 --uninstall 参数）。");
        }
        else
        {
            Out("");
            Out("安装未成功。常见原因：系统禁止安装未经微软认证的驱动，或驱动服务被安全软件拦截。");
        }
        Pause();
        return ok ? 0 : 1;
    }

    static int DoUninstall(bool quiet)
    {
        // 移除设备节点（可能不止一个实例，逐个尝试）
        for (int i = 0; i < 6; i++) Run("pnputil.exe", "/remove-device " + Quote(HWID + "\\000" + i), quiet);
        // 删除驱动包（按 INF 名查 oemNN.inf）
        string[] lines = RunCapture("pnputil.exe", "/enum-drivers");
        string oem = null;
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].IndexOf("MttVDD.inf", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                for (int k = i; k >= 0 && k > i - 8; k--)
                {
                    string l = lines[k].Trim();
                    if (l.StartsWith("发布名称") || l.StartsWith("Published Name"))
                    {
                        int p = l.IndexOf(':');
                        if (p < 0) p = l.IndexOf('：');
                        if (p > 0) oem = l.Substring(p + 1).Trim();
                        break;
                    }
                }
                if (oem != null) break;
            }
        }
        if (oem != null) { Out("删除驱动包 " + oem); Run("pnputil.exe", "/delete-driver " + oem + " /uninstall /force", quiet); }
        else Out("驱动包里没找到 MttVDD.inf（可能已卸载）");
        Out("卸载完成。虚拟显示器已移除，显示设置里只剩原来的屏幕。");
        Pause();
        return 0;
    }

    static string Quote(string s) { return "\"" + s + "\""; }

    static void Run(string exe, string args, bool quiet)
    {
        string outp = string.Join("\n", RunCapture(exe, args));
        if (!quiet && outp.Trim().Length > 0) Out(outp.Trim());
    }

    static string[] RunCapture(string exe, string args)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(exe, args);
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.CreateNoWindow = true;
            psi.StandardOutputEncoding = Encoding.GetEncoding(936);
            using (Process p = Process.Start(psi))
            {
                string o = p.StandardOutput.ReadToEnd();
                p.WaitForExit(30000);
                return o.Replace("\r", "").Split('\n');
            }
        }
        catch (Exception) { return new string[0]; }
    }

    static string GetPrimaryMode(out int w, out int h)
    {
        w = 0; h = 0;
        string dev = Screen.PrimaryScreen.DeviceName;
        DEVMODE dm = new DEVMODE();
        dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
        if (EnumDisplaySettings(dev, ENUM_CURRENT_SETTINGS, ref dm)) { w = dm.dmPelsWidth; h = dm.dmPelsHeight; }
        return dev;
    }

    static void RestoreMode(string dev, int w, int h)
    {
        if (w <= 0 || string.IsNullOrEmpty(dev)) return;
        try
        {
            DEVMODE dm = new DEVMODE();
            dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
            if (!EnumDisplaySettings(dev, ENUM_CURRENT_SETTINGS, ref dm)) return;
            if (dm.dmPelsWidth == w && dm.dmPelsHeight == h) return;
            dm.dmPelsWidth = w; dm.dmPelsHeight = h;
            dm.dmFields = 0x80000 | 0x100000;   // DM_PELSWIDTH | DM_PELSHEIGHT
            int r = ChangeDisplaySettingsEx(dev, ref dm, IntPtr.Zero, 0x01 /*CDS_UPDATEREGISTRY*/, IntPtr.Zero);
            Out("主屏分辨率已恢复为 " + w + "×" + h + "（" + (r == 0 ? "OK" : "err=" + r) + "）");
        }
        catch (Exception ex) { Out("恢复主屏分辨率失败：" + ex.Message); }
    }

    static bool IsAdmin()
    {
        try
        {
            WindowsIdentity id = WindowsIdentity.GetCurrent();
            WindowsPrincipal pr = new WindowsPrincipal(id);
            return pr.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception) { return false; }
    }

    static void Pause()
    {
        if (isQuiet) return;
        Out("");
        Out("按回车键关闭…");
        try { if (!isQuiet) Console.ReadLine(); } catch (Exception) { }
    }
}