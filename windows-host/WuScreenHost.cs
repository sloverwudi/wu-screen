// 无线副屏 · 电脑主机（C# 5 / .NET Framework 4.x，单文件，用 Windows 自带 csc.exe 编译）
// 功能：截屏 → JPEG → TCP 推流给手机；接收手机的触摸/键盘指令操作鼠标键盘；UDP 广播供手机自动发现。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace WuScreenHost
{
    static class Program
    {
        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
        [DllImport("shcore.dll")] static extern int SetProcessDpiAwareness(int value);
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        // 关键：让本程序按真实物理像素工作（Per-Monitor V2）。
        // 不加这一句时，系统会把本程序当成“非 DPI 感知”：屏幕被报成 150% 缩放后的逻辑尺寸(1707×1067)，
        // 但截屏实际拿到的却是物理屏左上角那一块像素 → 手机上的桌面右侧、底部全被裁掉。
        static void EnableDpiAwareness()
        {
            try { if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return; } catch (Exception) { }
            try { if (SetProcessDpiAwareness(2) == 0) return; } catch (Exception) { }
            try { SetProcessDPIAware(); } catch (Exception) { }
        }

        [STAThread]
        static void Main(string[] args)
        {
            EnableDpiAwareness();
            bool nogui = Array.IndexOf(args, "--nogui") >= 0;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            HostApp app = new HostApp();
            app.LoadSavedTarget();
            foreach (string a in args)
            {
                if (a.StartsWith("--target=")) app.WantDevice = a.Substring("--target=".Length);
            }
            app.Start();
            if (nogui)
            {
                app.OnState = delegate { Console.WriteLine(app.StateLine().Replace("\n", " | ")); };
                Console.WriteLine("[ready] " + app.InfoLine());
                while (true) Thread.Sleep(1000);
            }
            else
            {
                Application.Run(new MainForm(app));
            }
            app.Stop();
        }
    }

    // ============================================================== 配置 / 应用状态

    sealed class Config
    {
        public int MaxWidth = 1280;   // 0 = 原始分辨率
        public int QualityPct = 55;   // 10 ~ 95
        public int MaxFps = 30;
        public volatile bool AllowControl = true;
    }

    sealed class TargetScreen
    {
        public string Device = "";
        public string Label = "";
        public Rectangle Bounds;
        public bool Primary;
        public string Kind { get { return Primary ? "primary" : "extended"; } }
        public override string ToString() { return Label; }
    }

    sealed class HostApp
    {
        public readonly Config Cfg = new Config();
        public readonly Injector Input = new Injector();
        public volatile TargetScreen Target;   // 当前投屏目标屏（主屏=镜像 / 虚拟副屏=扩展）
        public volatile string WantDevice;     // null = 跟随主屏
        public VideoServer Video;
        public ControlServer Control;
        public Discovery Disc;
        public Action OnState;

        public static List<TargetScreen> AllTargets()
        {
            List<TargetScreen> list = new List<TargetScreen>();
            try
            {
                foreach (Screen s in Screen.AllScreens)
                {
                    TargetScreen t = new TargetScreen();
                    t.Device = s.DeviceName;
                    t.Primary = s.Primary;
                    t.Bounds = s.Bounds;
                    t.Label = (s.Primary ? "主屏幕（镜像）" : "副屏（扩展）") + " · " + s.Bounds.Width + "×" + s.Bounds.Height;
                    list.Add(t);
                }
            }
            catch (Exception) { }
            list.Sort(delegate (TargetScreen a, TargetScreen b) { return b.Primary.CompareTo(a.Primary); });
            return list;
        }

        public void ApplyTarget()
        {
            Screen[] ss = Screen.AllScreens;
            Screen primary = null, ext = null;
            foreach (Screen s in ss)
            {
                if (s.Primary) primary = s;
                else if (ext == null) ext = s;
            }
            if (primary == null && ss.Length > 0) primary = ss[0];

            // WantDevice 的取值：null / "" / "primary" = 主屏；"extended" = 副屏（扩展）；
            // 其他 = 具体设备名（如 \\.\DISPLAY11，用于命令行调试）
            Screen pick = null;
            string want = WantDevice ?? "";
            if (want == "extended") pick = ext;
            else if (want == "primary" || want.Length == 0) pick = primary;
            else
            {
                foreach (Screen s in ss) if (s.DeviceName == want) { pick = s; break; }
                if (pick == null) pick = ext;     // 记住的设备名不在了（虚拟屏重装后会重新编号）→ 仍然优先给副屏
            }
            if (pick == null) pick = primary;
            if (pick == null) return;

            TargetScreen cur = Target;
            if (cur != null && cur.Device == pick.DeviceName && cur.Bounds == pick.Bounds) return;

            TargetScreen t = new TargetScreen();
            t.Device = pick.DeviceName;
            t.Primary = pick.Primary;
            t.Bounds = pick.Bounds;
            t.Label = (pick.Primary ? "主屏幕（镜像）" : "副屏（扩展）") + " · " + pick.Bounds.Width + "×" + pick.Bounds.Height;
            Target = t;
            Input.SetScreenRect(pick.Bounds.X, pick.Bounds.Y, pick.Bounds.Width, pick.Bounds.Height);
        }

        public void SelectTarget(string device)
        {
            WantDevice = device;
            ApplyTarget();
            try { File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "wuscreen-target.txt"), device ?? ""); } catch (Exception) { }
        }

        public void LoadSavedTarget()
        {
            try
            {
                string tf = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "wuscreen-target.txt");
                if (File.Exists(tf))
                {
                    string saved = File.ReadAllText(tf).Trim();
                    if (saved.Length > 0) WantDevice = saved;
                }
            }
            catch (Exception) { }
        }

        public void Start()
        {
            ApplyTarget();
            Video = new VideoServer(this);
            Video.Start();
            Control = new ControlServer(this);
            Control.Start();
            Disc = new Discovery(this);
            Disc.Start();
        }

        public void Stop()
        {
            try { if (Disc != null) Disc.Stop(); } catch (Exception) { }
            try { if (Video != null) Video.Stop(); } catch (Exception) { }
            try { if (Control != null) Control.Stop(); } catch (Exception) { }
        }

        public string InfoLine()
        {
            TargetScreen t = Target;
            return string.Format("[ready] host={0} ip=[{1}] target={2} {3}x{4} at ({5},{6}) ports=47800/47801/47802",
                Environment.MachineName, IpLine(), t.Kind, t.Bounds.Width, t.Bounds.Height, t.Bounds.X, t.Bounds.Y);
        }

        public string IpLine()
        {
            List<string> ips = Discovery.LocalIps();
            if (ips.Count == 0) return "未检测到局域网连接，请先连上 WiFi";
            return string.Join("  /  ", ips.ToArray());
        }

        public string StateLine()
        {
            StringBuilder sb = new StringBuilder();
            VideoServer.Snapshot snap = Video.snapshot();
            string ctrlIps = Control.ClientsLine();
            if (snap == null)
            {
                sb.Append("● 等待手机连接…\n\n在手机上打开「无线副屏」，点列表里的这台电脑即可。");
                if (ctrlIps.Length > 0) sb.Append("\n（检测到控制通道连接：").Append(ctrlIps).Append("）");
            }
            else
            {
                sb.Append("● 已识别手机：").Append(snap.Name).Append("（").Append(snap.Ip).Append("）\n");
                sb.Append("  投屏内容：").Append(Target.Label).Append("\n");
                sb.Append(string.Format("  画面：{0}×{1} · {2:0} 帧/秒 · {3:0.0} Mbps\n", snap.OutW, snap.OutH, snap.Fps, snap.Mbps));
                bool hasCtrl = ctrlIps.Length > 0 && ctrlIps.Contains(snap.Ip);
                sb.Append("  触控/键盘：").Append(hasCtrl ? "已连接，可以用手机操作电脑" : "未连接（当前只能看画面）");
                if (!Cfg.AllowControl) sb.Append("\n  ⚠ 已勾选禁止控制，手机的操作不会生效");
            }
            return sb.ToString();
        }
    }

    // ============================================================== 极简 JSON

    static class Json
    {
        public static Dictionary<string, object> ParseObject(string s)
        {
            Dictionary<string, object> empty = new Dictionary<string, object>();
            if (s == null) return empty;
            Parser p = new Parser(s);
            p.SkipWs();
            if (p.Peek() != '{') return empty;
            object o = p.Value();
            Dictionary<string, object> m = o as Dictionary<string, object>;
            return m ?? empty;
        }

        public static string Str(Dictionary<string, object> m, string key, string def)
        {
            object o;
            if (m == null || !m.TryGetValue(key, out o) || o == null) return def;
            return o.ToString();
        }

        public static double Num(Dictionary<string, object> m, string key, double def)
        {
            object o;
            if (m == null || !m.TryGetValue(key, out o) || o == null) return def;
            if (o is double) return (double)o;
            double v;
            if (double.TryParse(o.ToString(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out v)) return v;
            return def;
        }

        public static int Int(Dictionary<string, object> m, string key, int def)
        {
            return (int)Math.Round(Num(m, key, def));
        }

        public static string Escape(string s)
        {
            if (s == null) return "";
            StringBuilder sb = new StringBuilder(s.Length + 16);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append(string.Format("\\u{0:x4}", (int)c));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        sealed class Parser
        {
            readonly string s;
            int i;
            public Parser(string s) { this.s = s; }

            public void SkipWs()
            {
                while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            }

            public char Peek() { return i < s.Length ? s[i] : '\0'; }

            public object Value()
            {
                SkipWs();
                char c = Peek();
                if (c == '{') return Object();
                if (c == '[') return Array();
                if (c == '"') return String();
                if (c == 't' || c == 'f') return Bool();
                if (c == 'n') { i += 4; return null; }
                return Number();
            }

            Dictionary<string, object> Object()
            {
                Dictionary<string, object> m = new Dictionary<string, object>();
                i++;
                SkipWs();
                if (Peek() == '}') { i++; return m; }
                while (i < s.Length)
                {
                    SkipWs();
                    if (Peek() != '"') break;
                    string k = String();
                    SkipWs();
                    if (Peek() == ':') i++;
                    object v = Value();
                    m[k] = v;
                    SkipWs();
                    if (Peek() == ',') { i++; continue; }
                    if (Peek() == '}') { i++; break; }
                    break;
                }
                return m;
            }

            List<object> Array()
            {
                List<object> list = new List<object>();
                i++;
                SkipWs();
                if (Peek() == ']') { i++; return list; }
                while (i < s.Length)
                {
                    list.Add(Value());
                    SkipWs();
                    if (Peek() == ',') { i++; continue; }
                    if (Peek() == ']') { i++; break; }
                    break;
                }
                return list;
            }

            string String()
            {
                StringBuilder sb = new StringBuilder();
                i++;
                while (i < s.Length)
                {
                    char c = s[i++];
                    if (c == '"') break;
                    if (c == '\\' && i < s.Length)
                    {
                        char e = s[i++];
                        switch (e)
                        {
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'u':
                                if (i + 4 <= s.Length)
                                {
                                    try { sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16)); } catch (Exception) { }
                                    i += 4;
                                }
                                break;
                            default: sb.Append(e); break;
                        }
                    }
                    else sb.Append(c);
                }
                return sb.ToString();
            }

            object Bool()
            {
                if (string.CompareOrdinal(s, i, "true", 0, 4) == 0) { i += 4; return true; }
                i += 5;
                return false;
            }

            object Number()
            {
                int start = i;
                while (i < s.Length)
                {
                    char c = s[i];
                    if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E') i++;
                    else break;
                }
                if (start == i) { i++; return null; }
                double v;
                if (double.TryParse(s.Substring(start, i - start), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out v)) return v;
                return null;
            }
        }
    }

    // ============================================================== 鼠标键盘注入

    sealed class Injector
    {
        [DllImport("user32.dll")] static extern bool SetCursorPos(int X, int Y);
        [DllImport("user32.dll")] static extern void mouse_event(uint dwFlags, uint dx, uint dy, int dwData, UIntPtr dwExtraInfo);
        [DllImport("user32.dll")] static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [StructLayout(LayoutKind.Sequential)]
        struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Explicit, Size = 40)]
        struct INPUT
        {
            [FieldOffset(0)] public uint type;
            [FieldOffset(8)] public KEYBDINPUT ki;
        }

        const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        const uint MOUSEEVENTF_LEFTUP = 0x0004;
        const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        const uint MOUSEEVENTF_WHEEL = 0x0800;
        const uint KEYEVENTF_KEYUP = 0x0002;
        const uint KEYEVENTF_UNICODE = 0x0004;
        const int INPUT_KEYBOARD = 1;
        const int WIN = 0x5B;

        readonly object gate = new object();
        int X0 = 0, Y0 = 0, W = 2559, H = 1599;   // 目标屏在虚拟桌面里的物理像素矩形

        public void SetScreenRect(int x, int y, int w, int h) { lock (gate) { X0 = x; Y0 = y; W = w; H = h; } }

        public void MoveNorm(double nx, double ny)
        {
            lock (gate)
            {
                int x = X0 + (int)Math.Round(Clamp01(nx) * (W - 1));
                int y = Y0 + (int)Math.Round(Clamp01(ny) * (H - 1));
                SetCursorPos(x, y);
            }
        }

        public void MoveRel(double dx, double dy)
        {
            lock (gate)
            {
                POINT p;
                bool inside = GetCursorPos(out p) && p.X >= X0 && p.X < X0 + W && p.Y >= Y0 && p.Y < Y0 + H;
                if (!inside) { p.X = X0 + W / 2; p.Y = Y0 + H / 2; }   // 光标不在目标屏上时，从目标屏中心开始
                int x = (int)Math.Round(p.X + dx);
                int y = (int)Math.Round(p.Y + dy);
                if (x < X0) x = X0;
                if (x > X0 + W - 1) x = X0 + W - 1;
                if (y < Y0) y = Y0;
                if (y > Y0 + H - 1) y = Y0 + H - 1;
                SetCursorPos(x, y);
            }
        }

        public void LeftDown() { lock (gate) { mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero); } }
        public void LeftUp() { lock (gate) { mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero); } }

        public void RightClick()
        {
            lock (gate)
            {
                mouse_event(MOUSEEVENTF_RIGHTDOWN, 0, 0, 0, UIntPtr.Zero);
                Thread.Sleep(30);
                mouse_event(MOUSEEVENTF_RIGHTUP, 0, 0, 0, UIntPtr.Zero);
            }
        }

        public void Wheel(int notches)
        {
            if (notches == 0) return;
            lock (gate) { mouse_event(MOUSEEVENTF_WHEEL, 0, 0, notches * 120, UIntPtr.Zero); }
        }

        public void Key(string name)
        {
            if (name == null) return;
            int[] combo = KeyCombo(name);
            if (combo == null) return;
            lock (gate)
            {
                for (int k = 0; k < combo.Length; k++) { keybd_event((byte)combo[k], 0, 0, UIntPtr.Zero); Thread.Sleep(10); }
                for (int k = combo.Length - 1; k >= 0; k--) { keybd_event((byte)combo[k], 0, KEYEVENTF_KEYUP, UIntPtr.Zero); Thread.Sleep(8); }
            }
        }

        static int[] KeyCombo(string name)
        {
            const int VK_ESCAPE = 0x1B, VK_TAB = 0x09, VK_RETURN = 0x0D, VK_BACK = 0x08, VK_DELETE = 0x2E, VK_SPACE = 0x20,
                VK_CONTROL = 0x11, VK_MENU = 0x12, VK_END = 0x23, VK_HOME = 0x24,
                VK_LEFT = 0x25, VK_UP = 0x26, VK_RIGHT = 0x27, VK_DOWN = 0x28,
                VK_PRIOR = 0x21, VK_NEXT = 0x22, VK_F4 = 0x73, VK_F5 = 0x74, VK_F11 = 0x7A;
            switch (name)
            {
                case "esc": return new int[] { VK_ESCAPE };
                case "tab": return new int[] { VK_TAB };
                case "enter": return new int[] { VK_RETURN };
                case "backspace": return new int[] { VK_BACK };
                case "del": return new int[] { VK_DELETE };
                case "space": return new int[] { VK_SPACE };
                case "win": return new int[] { WIN };
                case "win_d": return new int[] { WIN, 0x44 };
                case "win_e": return new int[] { WIN, 0x45 };
                case "win_tab": return new int[] { WIN, VK_TAB };
                case "alt_tab": return new int[] { VK_MENU, VK_TAB };
                case "alt_f4": return new int[] { VK_MENU, VK_F4 };
                case "ctrl_c": return new int[] { VK_CONTROL, 0x43 };
                case "ctrl_v": return new int[] { VK_CONTROL, 0x56 };
                case "ctrl_x": return new int[] { VK_CONTROL, 0x58 };
                case "ctrl_a": return new int[] { VK_CONTROL, 0x41 };
                case "ctrl_z": return new int[] { VK_CONTROL, 0x5A };
                case "ctrl_s": return new int[] { VK_CONTROL, 0x53 };
                case "ctrl_w": return new int[] { VK_CONTROL, 0x57 };
                case "up": return new int[] { VK_UP };
                case "down": return new int[] { VK_DOWN };
                case "left": return new int[] { VK_LEFT };
                case "right": return new int[] { VK_RIGHT };
                case "home": return new int[] { VK_HOME };
                case "end": return new int[] { VK_END };
                case "pageup": return new int[] { VK_PRIOR };
                case "pagedown": return new int[] { VK_NEXT };
                case "f5": return new int[] { VK_F5 };
                case "f11": return new int[] { VK_F11 };
                default: return null;
            }
        }

        /** 用 SendInput 的 Unicode 方式直接键入任意文本（支持中文、emoji），不占用剪贴板。 */
        public void TypeText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            lock (gate)
            {
                foreach (char ch in text)
                {
                    if (ch == '\r') continue;
                    if (ch == '\n')
                    {
                        keybd_event(0x0D, 0, 0, UIntPtr.Zero);
                        Thread.Sleep(12);
                        keybd_event(0x0D, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                        Thread.Sleep(20);
                        continue;
                    }
                    SendUnicodeChar(ch);
                    Thread.Sleep(3);
                }
            }
        }

        private static void SendUnicodeChar(char ch)
        {
            INPUT[] inputs = new INPUT[2];
            inputs[0].type = INPUT_KEYBOARD;
            inputs[0].ki.wScan = ch;
            inputs[0].ki.dwFlags = KEYEVENTF_UNICODE;
            inputs[1].type = INPUT_KEYBOARD;
            inputs[1].ki.wScan = ch;
            inputs[1].ki.dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP;
            SendInput(2, inputs, Marshal.SizeOf(typeof(INPUT)));
        }

        static double Clamp01(double v)
        {
            if (double.IsNaN(v)) return 0;
            if (v < 0) return 0;
            if (v > 1) return 1;
            return v;
        }
    }

    // ============================================================== UDP 广播发现

    sealed class Discovery
    {
        public const int Port = 47800;
        readonly HostApp app;
        volatile bool running = true;
        UdpClient udp;
        Thread thread;

        public Discovery(HostApp app) { this.app = app; }

        public void Start()
        {
            thread = new Thread(Loop);
            thread.IsBackground = true;
            thread.Start();
        }

        public void Stop() { running = false; try { if (udp != null) udp.Close(); } catch (Exception) { } }

        void Loop()
        {
            while (running)
            {
                try
                {
                    if (udp == null) { udp = new UdpClient(); udp.EnableBroadcast = true; }
                    string host = Environment.MachineName;
                    TargetScreen ts = app.Target;
                    Rectangle scr = ts.Bounds;
                    foreach (Target t in Targets())
                    {
                        string payload = "{\"svc\":\"wuscreen\",\"name\":\"" + Json.Escape(host) + "\",\"ip\":\"" + t.Ip + "\""
                            + ",\"video\":" + VideoServer.Port + ",\"ctrl\":" + ControlServer.Port
                            + ",\"w\":" + scr.Width + ",\"h\":" + scr.Height + ",\"target\":\"" + ts.Kind + "\"}";
                        byte[] data = Encoding.UTF8.GetBytes(payload);
                        udp.Send(data, data.Length, new IPEndPoint(IPAddress.Parse(t.Broadcast), Port));
                    }
                }
                catch (Exception) { }
                Thread.Sleep(1000);
            }
        }

        sealed class Target
        {
            public string Ip;
            public string Broadcast;
            public Target(string ip, string bc) { Ip = ip; Broadcast = bc; }
        }

        static List<Target> Targets()
        {
            List<Target> list = new List<Target>();
            HashSet<string> seen = new HashSet<string>();
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string ip = ua.Address.ToString();
                        if (ip.StartsWith("169.254.")) continue;
                        IPAddress mask = ua.IPv4Mask;
                        if (mask == null) continue;
                        byte[] ipb = ua.Address.GetAddressBytes();
                        byte[] mb = mask.GetAddressBytes();
                        byte[] bb = new byte[4];
                        for (int k = 0; k < 4; k++) bb[k] = (byte)(ipb[k] | (~mb[k] & 0xFF));
                        string bc = new IPAddress(bb).ToString();
                        string key = ip + "|" + bc;
                        if (seen.Add(key)) list.Add(new Target(ip, bc));
                    }
                }
            }
            catch (Exception) { }
            return list;
        }

        public static List<string> LocalIps()
        {
            List<string> ips = new List<string>();
            foreach (Target t in Targets()) ips.Add(t.Ip);
            return ips;
        }
    }

    // ============================================================== 视频推流服务器

    sealed class VideoServer
    {
        public const int Port = 47801;
        readonly HostApp app;
        TcpListener listener;
        volatile Session current;
        volatile bool running;

        public sealed class Snapshot
        {
            public string Name, Ip;
            public int OutW, OutH;
            public double Fps, Mbps;
        }

        public VideoServer(HostApp app) { this.app = app; }

        public void Start()
        {
            listener = new TcpListener(IPAddress.Any, Port);
            listener.Start();
            running = true;
            Thread t = new Thread(AcceptLoop);
            t.IsBackground = true;
            t.Start();
        }

        public void Stop()
        {
            running = false;
            try { if (listener != null) listener.Stop(); } catch (Exception) { }
            Session s = current;
            if (s != null) s.Close();
        }

        public Snapshot snapshot()
        {
            Session s = current;
            if (s == null || !s.Alive || !s.Ready) return null;
            Snapshot snap = new Snapshot();
            snap.Name = s.Name;
            snap.Ip = s.Ip;
            snap.OutW = s.OutW;
            snap.OutH = s.OutH;
            snap.Fps = s.Fps;
            snap.Mbps = s.Mbps;
            return snap;
        }

        void AcceptLoop()
        {
            while (running)
            {
                try
                {
                    TcpClient c = listener.AcceptTcpClient();
                    Session s = new Session(this, c);
                    Session prev = current;
                    current = s;
                    if (prev != null) prev.Close();
                    s.Start();
                    OnChange();
                }
                catch (Exception)
                {
                    if (running) Thread.Sleep(200);
                }
            }
        }

        public void OnChange()
        {
            Action h = app.OnState;
            if (h != null) { try { h(); } catch (Exception) { } }
        }

        static String ReadLine(NetworkStream ns, int max)
        {
            MemoryStream buf = new MemoryStream();
            while (buf.Length < max)
            {
                int b = ns.ReadByte();
                if (b < 0) throw new IOException("eof");
                if (b == '\n') break;
                if (b != '\r') buf.WriteByte((byte)b);
            }
            return Encoding.UTF8.GetString(buf.ToArray());
        }

        static ImageCodecInfo FindJpegCodec()
        {
            foreach (ImageCodecInfo c in ImageCodecInfo.GetImageEncoders())
                if (c.FormatID == ImageFormat.Jpeg.Guid) return c;
            return null;
        }

        unsafe static int HashBitmap(Bitmap bmp)
        {
            BitmapData md = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                int stride = md.Stride;
                int w = bmp.Width, h = bmp.Height;
                int hash = 17;
                byte* basep = (byte*)md.Scan0.ToPointer();
                for (int y = 0; y < h; y += 2)
                {
                    byte* row = basep + (long)y * stride;
                    int maxX = w - 2;
                    for (int x = 0; x < maxX; x += 2)
                    {
                        hash = hash * 31 ^ (*(int*)(row + x * 3));
                    }
                }
                return hash;
            }
            finally { bmp.UnlockBits(md); }
        }

        public sealed class Session
        {
            readonly VideoServer server;
            readonly TcpClient client;
            readonly Config cfg;
            public string Name = "未知设备";
            public readonly string Ip;
            public volatile bool Alive = true;
            public volatile bool Ready = false;
            public volatile int OutW, OutH;
            public volatile float Fps;
            public volatile float Mbps;
            Thread thread;

            public Session(VideoServer server, TcpClient client)
            {
                this.server = server;
                this.client = client;
                this.cfg = server.app.Cfg;
                this.Ip = ((IPEndPoint)client.Client.RemoteEndPoint).Address.ToString();
            }

            public void Start()
            {
                thread = new Thread(Run);
                thread.IsBackground = true;
                thread.Start();
            }

            public void Close()
            {
                Alive = false;
                try { client.Close(); } catch (Exception) { }
            }

            public void Run()
            {
                IntPtr hdcScreen = IntPtr.Zero;
                try
                {
                    client.NoDelay = true;
                    client.SendBufferSize = 1 << 20;
                    client.ReceiveTimeout = 8000;
                    NetworkStream ns = client.GetStream();
                    string helloLine = ReadLine(ns, 4096);
                    Dictionary<string, object> hello = Json.ParseObject(helloLine);
                    Name = Json.Str(hello, "name", "未命名手机");
                    if (Name.Trim().Length == 0) Name = "未命名手机";
                    int reqW = Json.Int(hello, "pw", 0);
                    double reqQ = Json.Num(hello, "q", 0);
                    int reqFps = Json.Int(hello, "fps", 0);

                    TargetScreen tgt = server.app.Target;
                    Rectangle scr = tgt.Bounds;
                    int srcW = scr.Width, srcH = scr.Height;
                    int initWant = reqW > 0 ? reqW : cfg.MaxWidth;
                    int initW = (initWant <= 0 || initWant >= srcW) ? srcW : initWant;
                    OutW = initW;
                    OutH = (int)Math.Round((double)srcH * initW / srcW);
                    Ready = true;
                    client.ReceiveTimeout = 0;
                    server.OnChange();

                    Bitmap shot = null;        // 原始分辨率缓冲（目标宽 == 源宽时用）
                    Graphics gcap = null;
                    Bitmap scaled = null;      // 缩放后缓冲（StretchBlt 一步从屏幕 DC 缩到位）
                    Graphics gscale = null;
                    hdcScreen = GetDC(IntPtr.Zero);
                    ImageCodecInfo jpeg = FindJpegCodec();
                    EncoderParameters ep = new EncoderParameters(1);
                    int lastQuality = -1;
                    MemoryStream ms = new MemoryStream(512 * 1024);
                    byte[] header = new byte[8];
                    int lastHash = 0;
                    bool sentAny = false;
                    long lastSentMs = 0;
                    int seq = 0;
                    int statFrames = 0;
                    long statBytes = 0;
                    long statStart = NowMs();

                    while (Alive && server.running)
                    {
                        // 主机界面里切换了投屏目标（主屏 ↔ 虚拟副屏）时，重建捕获缓冲
                        bool retarget = false;
                        TargetScreen nowTgt = server.app.Target;
                        if (!ReferenceEquals(nowTgt, tgt))
                        {
                            tgt = nowTgt;
                            scr = tgt.Bounds;
                            srcW = scr.Width; srcH = scr.Height;
                            retarget = true;
                            if (gcap != null) { gcap.Dispose(); gcap = null; }
                            if (shot != null) { shot.Dispose(); shot = null; }
                            if (gscale != null) { gscale.Dispose(); gscale = null; }
                            if (scaled != null) { scaled.Dispose(); scaled = null; }
                        }

                        // 每帧重新合并“主机默认设置 + 手机端覆盖请求”，改画质立即生效
                        int wantW = reqW > 0 ? reqW : cfg.MaxWidth;
                        int targetW = (wantW <= 0 || wantW >= srcW) ? srcW : wantW;
                        int targetH = Math.Max(1, (int)Math.Round((double)srcH * targetW / srcW));
                        int quality = (int)Math.Max(10, Math.Min(95, reqQ > 0 ? reqQ * 100 : cfg.QualityPct));
                        int fpsCap = reqFps > 0 ? Math.Max(5, Math.Min(60, reqFps)) : cfg.MaxFps;
                        OutW = targetW; OutH = targetH;

                        long t0 = NowMs();
                        Bitmap frame;
                        if (targetW == srcW)
                        {
                            if (shot == null)
                            {
                                shot = new Bitmap(srcW, srcH, PixelFormat.Format24bppRgb);
                                gcap = Graphics.FromImage(shot);
                            }
                            gcap.CopyFromScreen(scr.Location, Point.Empty, scr.Size, CopyPixelOperation.SourceCopy);
                            DrawCursor(gcap, scr, srcW, srcH, targetW, targetH);
                            frame = shot;
                        }
                        else
                        {
                            if (scaled == null || scaled.Width != targetW || scaled.Height != targetH)
                            {
                                if (gscale != null) gscale.Dispose();
                                if (scaled != null) scaled.Dispose();
                                scaled = new Bitmap(targetW, targetH, PixelFormat.Format24bppRgb);
                                gscale = Graphics.FromImage(scaled);
                            }
                            IntPtr hdcDst = gscale.GetHdc();
                            // 缩小 2 倍以上用 COLORONCOLOR（采样，快约 20ms/帧）；缩小不到 2 倍用 HALFTONE（平均，字更清楚）
                            bool fast = (double)srcW / targetW >= 1.9;
                            SetStretchBltMode(hdcDst, fast ? 3 : 4);
                            POINT org;
                            SetBrushOrgEx(hdcDst, 0, 0, out org);
                            StretchBlt(hdcDst, 0, 0, targetW, targetH, hdcScreen, scr.X, scr.Y, srcW, srcH, SRCCOPY);
                            gscale.ReleaseHdc(hdcDst);
                            DrawCursor(gscale, scr, srcW, srcH, targetW, targetH);
                            frame = scaled;
                        }
                        int hash = HashBitmap(frame);
                        long now = NowMs();
                        bool changed = retarget || hash != lastHash;
                        bool keepAliveDue = !sentAny || now - lastSentMs > 2000;
                        if (changed || keepAliveDue)
                        {
                            if (quality != lastQuality)
                            {
                                ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
                                lastQuality = quality;
                            }
                            ms.SetLength(0);
                            ms.Position = 0;
                            frame.Save(ms, jpeg, ep);
                            int len = (int)ms.Length;
                            byte[] buf = ms.GetBuffer();
                            header[0] = (byte)(len >> 24); header[1] = (byte)(len >> 16); header[2] = (byte)(len >> 8); header[3] = (byte)len;
                            header[4] = (byte)(seq >> 24); header[5] = (byte)(seq >> 16); header[6] = (byte)(seq >> 8); header[7] = (byte)seq;
                            ns.Write(header, 0, 8);
                            ns.Write(buf, 0, len);
                            ns.Flush();
                            seq++;
                            lastHash = hash;
                            sentAny = true;
                            lastSentMs = NowMs();
                            statFrames++;
                            statBytes += len;
                        }
                        if (now - statStart >= 1000)
                        {
                            double sec = (now - statStart) / 1000.0;
                            Fps = (float)(statFrames / sec);
                            Mbps = (float)(statBytes * 8.0 / 1000000.0 / sec);
                            statFrames = 0;
                            statBytes = 0;
                            statStart = now;
                        }
                        long elapsed = NowMs() - t0;
                        long wait = (1000 / fpsCap) - elapsed;
                        if (wait > 0) Thread.Sleep((int)wait);
                    }
                }
                catch (Exception)
                {
                    // 对端断开 / 被新连接顶掉
                }
                finally
                {
                    try { ReleaseDC(IntPtr.Zero, hdcScreen); } catch (Exception) { }
                    Alive = false;
                    try { client.Close(); } catch (Exception) { }
                    if (server.current == this) server.current = null;
                    server.OnChange();
                }
            }

            [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
            [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
            [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr hdcDest, int xd, int yd, int wd, int hd, IntPtr hdcSrc, int xs, int ys, int ws, int hs, uint rop);
            [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr hdc, int mode);
            [DllImport("gdi32.dll")] static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, out POINT pt);
            [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
            const uint SRCCOPY = 0x00CC0020;

            // ---- 在画面上叠加鼠标指针（屏幕捕获本身不含指针）----
            [StructLayout(LayoutKind.Sequential)] struct CURSORINFO { public int cbSize; public int flags; public IntPtr hCursor; public POINT ptScreenPos; }
            [StructLayout(LayoutKind.Sequential)] struct ICONINFO { public bool fIcon; public int xHotspot; public int yHotspot; public IntPtr hbmMask; public IntPtr hbmColor; }
            [StructLayout(LayoutKind.Sequential)] struct BITMAP { public int bmType; public int bmWidth; public int bmHeight; public int bmWidthBytes; public ushort bmPlanes; public ushort bmBitsPixel; public IntPtr bmBits; }
            [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CURSORINFO pci);
            [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
            [DllImport("user32.dll")] static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);
            [DllImport("user32.dll")] static extern bool DrawIconEx(IntPtr hdc, int xLeft, int yTop, IntPtr hIcon, int cxWidth, int cyWidth, int istepIfAniCur, IntPtr hbrFlickerFreeDraw, int diFlags);
            [DllImport("user32.dll")] static extern int GetSystemMetrics(int nIndex);
            [DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int cbBuffer, out BITMAP lpvObject);
            [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr hObject);
            const int SM_CXCURSOR = 13, SM_CYCURSOR = 14, DI_NORMAL = 3;

            static void DrawCursor(Graphics g, Rectangle scr, int srcW, int srcH, int outW, int outH)
            {
                try
                {
                    CURSORINFO ci = new CURSORINFO();
                    ci.cbSize = Marshal.SizeOf(typeof(CURSORINFO));
                    if (!GetCursorInfo(ref ci)) return;
                    if ((ci.flags & 1) == 0 || ci.hCursor == IntPtr.Zero) return;      // 指针当前不显示（例如软件隐藏了指针）
                    POINT p;
                    if (!GetCursorPos(out p)) p = ci.ptScreenPos;
                    int rx = p.X - scr.X, ry = p.Y - scr.Y;
                    if (rx < 0 || ry < 0 || rx >= srcW || ry >= srcH) return;           // 指针在另一块屏上，不画

                    int baseW = GetSystemMetrics(SM_CXCURSOR), baseH = GetSystemMetrics(SM_CYCURSOR);
                    if (baseW <= 0) baseW = 32;
                    if (baseH <= 0) baseH = 32;
                    int cw, ch;
                    if (outW == srcW) { cw = baseW; ch = baseH; }
                    else
                    {
                        cw = Math.Max(8, (int)Math.Round((double)baseW * outW / srcW));
                        ch = Math.Max(8, (int)Math.Round((double)baseH * outH / srcH));
                    }

                    // 光标热点（热区在光标位图里的像素坐标）按绘制比例换算，保证指针尖正好落在鼠标坐标上
                    int hx = 0, hy = 0, bw = baseW;
                    ICONINFO ii;
                    if (GetIconInfo(ci.hCursor, out ii))
                    {
                        hx = ii.xHotspot; hy = ii.yHotspot;
                        BITMAP bm;
                        int cb = Marshal.SizeOf(typeof(BITMAP));
                        if (ii.hbmColor != IntPtr.Zero && GetObject(ii.hbmColor, cb, out bm) != 0 && bm.bmWidth > 0) bw = bm.bmWidth;
                        else if (ii.hbmMask != IntPtr.Zero && GetObject(ii.hbmMask, cb, out bm) != 0 && bm.bmWidth > 0) bw = bm.bmWidth;
                        if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
                        if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
                    }
                    int dx = (int)Math.Round((double)rx * outW / srcW) - (int)Math.Round((double)hx * cw / Math.Max(1, bw));
                    int dy = (int)Math.Round((double)ry * outH / srcH) - (int)Math.Round((double)hy * ch / Math.Max(1, bw));

                    IntPtr hdc = g.GetHdc();
                    try { DrawIconEx(hdc, dx, dy, ci.hCursor, cw, ch, 0, IntPtr.Zero, DI_NORMAL); }
                    finally { g.ReleaseHdc(hdc); }
                }
                catch (Exception) { }
            }

            static long NowMs() { return Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency; }
        }
    }

    // ============================================================== 控制通道服务器

    sealed class ControlServer
    {
        public const int Port = 47802;
        readonly HostApp app;
        TcpListener listener;
        volatile bool running;
        readonly List<string> clients = new List<string>();

        public ControlServer(HostApp app) { this.app = app; }

        public void Start()
        {
            listener = new TcpListener(IPAddress.Any, Port);
            listener.Start();
            running = true;
            Thread t = new Thread(AcceptLoop);
            t.IsBackground = true;
            t.Start();
        }

        public void Stop()
        {
            running = false;
            try { if (listener != null) listener.Stop(); } catch (Exception) { }
        }

        public string ClientsLine()
        {
            lock (clients) { return string.Join(",", clients.ToArray()); }
        }

        void AcceptLoop()
        {
            while (running)
            {
                try
                {
                    TcpClient c = listener.AcceptTcpClient();
                    Thread t = new Thread(delegate () { Handle(c); });
                    t.IsBackground = true;
                    t.Start();
                }
                catch (Exception)
                {
                    if (running) Thread.Sleep(200);
                }
            }
        }

        void Handle(TcpClient c)
        {
            string ip = ((IPEndPoint)c.Client.RemoteEndPoint).Address.ToString();
            lock (clients) { clients.Add(ip); }
            Notify();
            try
            {
                c.NoDelay = true;
                NetworkStream ns = c.GetStream();
                StreamReader reader = new StreamReader(ns, new UTF8Encoding(false));
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.Length == 0) continue;
                    string reply = Dispatch(line);
                    if (reply != null)
                    {
                        byte[] b = Encoding.UTF8.GetBytes(reply + "\n");
                        ns.Write(b, 0, b.Length);
                        ns.Flush();
                    }
                }
            }
            catch (Exception) { }
            finally
            {
                lock (clients) { clients.Remove(ip); }
                Notify();
                try { c.Close(); } catch (Exception) { }
            }
        }

        void Notify() { app.Video.OnChange(); }

        string Dispatch(string line)
        {
            Dictionary<string, object> m;
            try { m = Json.ParseObject(line); } catch (Exception) { return null; }
            string t = Json.Str(m, "t", "");
            if (t == "ping") return "pong";
            if (!app.Cfg.AllowControl) return null;
            try
            {
                Injector inj = app.Input;
                if (t == "m")
                {
                    string a = Json.Str(m, "a", "");
                    if (a == "move") inj.MoveNorm(Json.Num(m, "x", 0), Json.Num(m, "y", 0));
                    else if (a == "rmove") inj.MoveRel(Json.Num(m, "dx", 0), Json.Num(m, "dy", 0));
                    else if (a == "down") inj.LeftDown();
                    else if (a == "up") inj.LeftUp();
                }
                else if (t == "click")
                {
                    string a = Json.Str(m, "a", "left");
                    if (a == "right") inj.RightClick();
                    else { inj.LeftDown(); inj.LeftUp(); }
                }
                else if (t == "w")
                {
                    inj.Wheel(Json.Int(m, "d", 0));
                }
                else if (t == "k")
                {
                    inj.Key(Json.Str(m, "k", ""));
                }
                else if (t == "txt")
                {
                    inj.TypeText(Json.Str(m, "s", ""));
                }
            }
            catch (Exception) { }
            return null;
        }
    }

sealed class MainForm : Form
    {
        readonly HostApp app;
        readonly Label ipValue;
        readonly Label subLabel;
        readonly TextBox statusBox;
        readonly ComboBox targetBox;
        readonly ComboBox qualityBox;
        readonly ComboBox fpsBox;
        readonly CheckBox allowBox;
        readonly float s;            // DPI 缩放系数（96 DPI = 1.0，150% 缩放 = 1.5）
        bool refreshingTargets;
        string lastStatus = "";
        string lastTargetSig = "";
        const string FONT_NAME = "Microsoft YaHei UI";

        int X(float v) { return (int)Math.Round(v * s); }
        Point Pt(float x, float y) { return new Point(X(x), X(y)); }
        Size Sz(float w, float h) { return new Size(X(w), X(h)); }

        public MainForm(HostApp app)
        {
            this.app = app;
            using (Graphics g = CreateGraphics()) s = g.DpiX / 96f;

            AutoScaleMode = AutoScaleMode.None;
            Text = "无线副屏 · 电脑主机";
            Font = new Font(FONT_NAME, 9.5f);
            BackColor = Color.White;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = Sz(520, 552);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

            Label title = new Label();
            title.Text = "无线副屏 · 电脑主机";
            title.Font = new Font(FONT_NAME, 18f, FontStyle.Bold);
            title.AutoSize = true;
            title.Location = Pt(22, 14);
            Controls.Add(title);

            subLabel = new Label();
            subLabel.Text = "电脑：" + Environment.MachineName;
            subLabel.ForeColor = Color.FromArgb(110, 110, 110);
            subLabel.AutoSize = true;
            subLabel.Location = Pt(24, 58);
            Controls.Add(subLabel);

            Panel ipCard = new Panel();
            ipCard.BackColor = Color.FromArgb(240, 246, 255);
            ipCard.BorderStyle = BorderStyle.FixedSingle;
            ipCard.Location = Pt(24, 84);
            ipCard.Size = Sz(470, 56);
            Controls.Add(ipCard);

            Label ipTag = new Label();
            ipTag.Text = "本机地址";
            ipTag.ForeColor = Color.FromArgb(70, 100, 160);
            ipTag.AutoSize = true;
            ipTag.Location = Pt(10, 18);
            ipCard.Controls.Add(ipTag);

            ipValue = new Label();
            ipValue.Font = new Font(FONT_NAME, 14f, FontStyle.Bold);
            ipValue.ForeColor = Color.FromArgb(20, 60, 140);
            ipValue.AutoSize = true;
            ipValue.Location = Pt(92, 13);
            ipCard.Controls.Add(ipValue);

            Label hint = new Label();
            hint.Text = "手机打开「无线副屏」后会自动发现这台电脑（发现不了就在手机里手动填上面的地址）。连上后手机会自动横屏、完整显示整块桌面。";
            hint.Font = new Font(FONT_NAME, 7.5f);
            hint.ForeColor = Color.FromArgb(130, 130, 130);
            hint.AutoSize = false;
            hint.Size = Sz(470, 30);
            hint.Location = Pt(24, 144);
            Controls.Add(hint);

            statusBox = new TextBox();
            statusBox.Multiline = true;
            statusBox.ReadOnly = true;
            statusBox.BorderStyle = BorderStyle.FixedSingle;
            statusBox.BackColor = Color.FromArgb(248, 250, 248);
            statusBox.Font = new Font(FONT_NAME, 9.5f);
            statusBox.Location = Pt(24, 178);
            statusBox.Size = Sz(470, 104);
            statusBox.TabStop = false;
            Controls.Add(statusBox);

            Label tLab = new Label();
            tLab.Text = "投屏内容（主屏=镜像，副屏=扩展）";
            tLab.AutoSize = true;
            tLab.Location = Pt(24, 298);
            Controls.Add(tLab);

            targetBox = new ComboBox();
            targetBox.DropDownStyle = ComboBoxStyle.DropDownList;
            targetBox.Location = Pt(250, 294);
            targetBox.Size = Sz(244, 26);
            targetBox.SelectedIndexChanged += delegate { OnTargetPick(); };
            Controls.Add(targetBox);

            Label qLab = new Label();
            qLab.Text = "画质（默认给手机的画面）";
            qLab.AutoSize = true;
            qLab.Location = Pt(24, 336);
            Controls.Add(qLab);

            qualityBox = new ComboBox();
            qualityBox.DropDownStyle = ComboBoxStyle.DropDownList;
            qualityBox.Items.AddRange(new object[] { "流畅 · 960 宽（省流量）", "均衡 · 1280 宽（推荐）", "清晰 · 1600 宽", "原始分辨率" });
            qualityBox.SelectedIndex = 1;
            qualityBox.Location = Pt(250, 332);
            qualityBox.Size = Sz(244, 26);
            qualityBox.SelectedIndexChanged += delegate { ApplyQuality(); };
            Controls.Add(qualityBox);

            Label fLab = new Label();
            fLab.Text = "帧率上限 / 秒";
            fLab.AutoSize = true;
            fLab.Location = Pt(24, 374);
            Controls.Add(fLab);

            fpsBox = new ComboBox();
            fpsBox.DropDownStyle = ComboBoxStyle.DropDownList;
            fpsBox.Items.AddRange(new object[] { "15", "25", "30", "45" });
            fpsBox.SelectedIndex = 2;
            fpsBox.Location = Pt(250, 370);
            fpsBox.Size = Sz(244, 26);
            fpsBox.SelectedIndexChanged += delegate
            {
                int[] vals = new int[] { 15, 25, 30, 45 };
                int idx = fpsBox.SelectedIndex;
                if (idx >= 0 && idx < vals.Length) app.Cfg.MaxFps = vals[idx];
            };
            Controls.Add(fpsBox);

            allowBox = new CheckBox();
            allowBox.Text = "允许手机控制这台电脑的鼠标和键盘";
            allowBox.AutoSize = true;
            allowBox.Checked = true;
            allowBox.Location = Pt(24, 408);
            allowBox.CheckedChanged += delegate { app.Cfg.AllowControl = allowBox.Checked; };
            Controls.Add(allowBox);

            Label tips = new Label();
            tips.Text = "① 手机与电脑要连同一个 WiFi；首次运行若 Windows 防火墙弹窗，请点“允许访问”。\n"
                + "② 想把手机当 Windows 的第二块屏（副屏）：先安装“虚拟副屏驱动”，在 Windows 设置 → 系统 → 显示 里选“扩展这些显示器”，再在上面的“投屏内容”里选“副屏（扩展）”。\n"
                + "③ 控制管理员窗口（如任务管理器）需右键本程序“以管理员身份运行”。仅局域网内使用，关闭本窗口即停止服务。";
            tips.Font = new Font(FONT_NAME, 7.5f);
            tips.ForeColor = Color.FromArgb(140, 140, 140);
            tips.AutoSize = false;
            tips.Size = Sz(470, 96);
            tips.Location = Pt(24, 440);
            Controls.Add(tips);

            ApplyQuality();

            System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
            timer.Interval = 400;
            timer.Tick += delegate { RefreshStatus(); };
            timer.Start();

            System.Windows.Forms.Timer targetTimer = new System.Windows.Forms.Timer();
            targetTimer.Interval = 1500;
            targetTimer.Tick += delegate { RefreshTargets(); };
            targetTimer.Start();

            RefreshTargets();
            RefreshStatus();
        }

        void OnTargetPick()
        {
            if (refreshingTargets) return;
            TargetScreen t = targetBox.SelectedItem as TargetScreen;
            if (t == null) return;
            app.SelectTarget(t.Primary ? "primary" : "extended");
            RefreshStatus();
        }

        void RefreshTargets()
        {
            app.ApplyTarget();   // 显示器插拔/变更时重新落定目标屏
            List<TargetScreen> list = HostApp.AllTargets();
            StringBuilder sig = new StringBuilder();
            foreach (TargetScreen t in list) sig.Append(t.Device).Append('|').Append(t.Bounds.Width).Append('x').Append(t.Bounds.Height).Append(';');
            string sg = sig.ToString();
            if (sg == lastTargetSig && targetBox.Items.Count > 0) return;
            lastTargetSig = sg;

            refreshingTargets = true;
            targetBox.Items.Clear();
            int sel = 0;
            string curDev = app.Target != null ? app.Target.Device : null;
            foreach (TargetScreen t in list)
            {
                targetBox.Items.Add(t);
                if (curDev != null ? t.Device == curDev : t.Primary) sel = targetBox.Items.Count - 1;
            }
            targetBox.SelectedIndex = sel;
            refreshingTargets = false;
        }

        void ApplyQuality()
        {
            int idx = qualityBox.SelectedIndex;
            if (idx < 0) return;
            int[] widths = new int[] { 960, 1280, 1600, 0 };
            int[] qualities = new int[] { 45, 55, 68, 62 };
            app.Cfg.MaxWidth = widths[idx];
            app.Cfg.QualityPct = qualities[idx];
        }

        void RefreshStatus()
        {
            string ip = app.IpLine();
            if (ipValue.Text != ip) ipValue.Text = ip;
            TargetScreen t = app.Target;
            string sub = "电脑：" + Environment.MachineName + "　投屏目标：" + (t != null ? t.Label : "");
            if (subLabel.Text != sub) subLabel.Text = sub;
            string st = app.StateLine();
            if (st != lastStatus) { lastStatus = st; statusBox.Text = st; }
        }
    }
}
