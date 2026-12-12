using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("ASS Magnifier Picker")]
[assembly: System.Reflection.AssemblyProduct("ASS Color Picker")]
[assembly: System.Reflection.AssemblyCompany("ASSColorPicker")]
[assembly: System.Reflection.AssemblyVersion("1.9.4.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.9.4.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("1.9.4")]

namespace ASSMagnifier
{
    internal static class Program
    {
        [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] private static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int nMax);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
        [DllImport("kernel32.dll")] private static extern IntPtr GetConsoleWindow();
        [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll")] private static extern IntPtr GetModuleHandle(string lpModuleName);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

        public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
        public struct RECT { public int Left, Top, Right, Bottom; }

        private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        private sealed class Cfg
        {
            public string Direction = "br";
            public int Distance = 90;
            public int AutoFlip = 1;
            public int Zoom = 8;
            public int Radius = 72;
        }

        private sealed class MagForm : Form
        {
            public MagForm()
            {
                DoubleBuffered = true;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            }
        }

        private static string appDir;
        private static string iniPath;
        private static Cfg cfg = new Cfg();
        private static Rectangle vs;
        private static Bitmap shot;
        private static Bitmap bg;
        private static MagForm form;
        private static int mx, my;
        private static int prevMx, prevMy;
        private static Color picked = Color.Empty;
        private static bool hasPicked;
        private static Rectangle lastRect = Rectangle.Empty;
        private static readonly List<IntPtr> hidden = new List<IntPtr>();
        private static readonly List<string> hiddenTitles = new List<string>();
        private static System.Windows.Forms.Timer timeoutTimer;
        private static int timeoutSec = 120;
        private static int selftestMs;
        private static bool keepApp;
        private static bool cleaning;
        private static HookProc hookProc;
        private static IntPtr hookHandle = IntPtr.Zero;
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_SYSKEYDOWN = 0x0104;

        [STAThread]
        private static void Main(string[] args)
        {
            appDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            iniPath = Path.Combine(appDir, "magnifier.ini");
            cfg = ReadCfg();
            ParseArgs(args);
            try { SetProcessDPIAware(); } catch { }
            vs = SystemInformation.VirtualScreen;

            HideWindows();
            if (hidden.Count > 0) Thread.Sleep(180);
            Capture();

            RunForm();
            Cleanup();
        }

        private static void ParseArgs(string[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                string v = i + 1 < args.Length ? args[i + 1] : null;
                switch (a)
                {
                    case "-direction":
                    case "--direction":
                        if (v == "tl" || v == "tr" || v == "bl" || v == "br") cfg.Direction = v;
                        i++;
                        break;
                    case "-distance":
                    case "--distance":
                        int d;
                        if (v != null && int.TryParse(v, out d)) cfg.Distance = Math.Max(24, Math.Min(600, d));
                        i++;
                        break;
                    case "-autoflip":
                    case "--autoflip":
                        if (v == "0") cfg.AutoFlip = 0; else if (v == "1") cfg.AutoFlip = 1;
                        i++;
                        break;
                    case "-zoom":
                    case "--zoom":
                        int z;
                        if (v != null && int.TryParse(v, out z) && z > 0) cfg.Zoom = z;
                        i++;
                        break;
                    case "-timeout":
                    case "--timeout":
                        int t;
                        if (v != null && int.TryParse(v, out t) && t > 0) timeoutSec = t;
                        i++;
                        break;
                    case "-selftest":
                    case "--selftest":
                        int s;
                        if (v != null && int.TryParse(v, out s) && s > 0) selftestMs = s;
                        i++;
                        break;
                    case "-keepapp":
                    case "--keepapp":
                        keepApp = true;
                        break;
                }
            }
        }

        private static Cfg ReadCfg()
        {
            Cfg c = new Cfg();
            string lx = null, ly = null;
            if (File.Exists(iniPath))
            {
                foreach (string raw in File.ReadAllLines(iniPath, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string v = line.Substring(eq + 1).Trim();
                    int n;
                    switch (k)
                    {
                        case "direction":
                            if (v == "tl" || v == "tr" || v == "bl" || v == "br") c.Direction = v;
                            break;
                        case "distance":
                            if (int.TryParse(v, out n)) c.Distance = Math.Max(24, Math.Min(600, n));
                            break;
                        case "autoflip":
                            c.AutoFlip = (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase)) ? 1 : 0;
                            break;
                        case "zoom":
                            if (int.TryParse(v, out n) && n > 0) c.Zoom = n;
                            break;
                        case "radius":
                            if (int.TryParse(v, out n) && n > 0) c.Radius = n;
                            break;
                        case "offsetx":
                            lx = v;
                            break;
                        case "offsety":
                            ly = v;
                            break;
                    }
                }
            }
            if (lx != null && ly != null)
            {
                int x, y;
                if (int.TryParse(lx, out x) && int.TryParse(ly, out y) && x != 0 && y != 0)
                {
                    if (x < 0 && y < 0) c.Direction = "tl";
                    else if (x > 0 && y < 0) c.Direction = "tr";
                    else if (x < 0 && y > 0) c.Direction = "bl";
                    else c.Direction = "br";
                    c.Distance = Math.Max(24, Math.Min(600, (int)Math.Round(Math.Sqrt((double)x * x + (double)y * y))));
                }
            }
            return c;
        }

        private static void SaveCfg()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# magnifier settings");
                sb.AppendLine("# direction: tl/tr/bl/br");
                sb.AppendLine("# distance: px from mouse to loupe center");
                sb.AppendLine("# autoFlip: 1 = flip the out-of-bounds axis to keep the loupe on screen");
                sb.AppendLine("# zoom / radius");
                sb.AppendLine("direction=" + cfg.Direction);
                sb.AppendLine("distance=" + cfg.Distance.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("autoFlip=" + cfg.AutoFlip.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("zoom=" + cfg.Zoom.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("radius=" + cfg.Radius.ToString(CultureInfo.InvariantCulture));
                File.WriteAllText(iniPath, sb.ToString(), new UTF8Encoding(false));
            }
            catch { }
        }

        private static void HideWindows()
        {
            if (Environment.GetEnvironmentVariable("MAG_KEEP_VISIBLE") == "1") return;
            int self = Process.GetCurrentProcess().Id;
            StringBuilder sb = new StringBuilder(512);
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (!IsWindowVisible(h)) return true;
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if ((int)pid == self) return true;
                sb.Length = 0;
                int n = GetWindowText(h, sb, sb.Capacity);
                if (n <= 0) return true;
                string title = sb.ToString();
                if (title.Length == 0) return true;
                string pattern = keepApp
                    ? "ASS \u53D6\u8272\u5668|Aegisub \u989C\u8272\u4EE3\u7801"
                    : "ASS \u53D6\u8272\u5668|Aegisub \u989C\u8272\u4EE3\u7801|\u62A0\u5934\u50CF|\u5934\u50CF\u5DE5\u574A|\u547D\u4EE4\u63D0\u793A\u7B26|cmd";
                if (!Regex.IsMatch(title, pattern)) return true;
                ShowWindow(h, 0);
                hidden.Add(h);
                hiddenTitles.Add(title);
                return true;
            }, IntPtr.Zero);

            if (keepApp) return;
            IntPtr con = GetConsoleWindow();
            if (con != IntPtr.Zero && !hidden.Contains(con))
            {
                ShowWindow(con, 0);
                hidden.Add(con);
                hiddenTitles.Add("cmd");
            }
        }

        private static void Capture()
        {
            shot = new Bitmap(vs.Width, vs.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(shot))
            {
                g.CopyFromScreen(vs.X, vs.Y, 0, 0, vs.Size);
            }
            bg = new Bitmap(vs.Width, vs.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bg))
            {
                g.DrawImageUnscaled(shot, 0, 0);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(150, 0, 0, 0)))
                {
                    g.FillRectangle(b, 0, 0, bg.Width, bg.Height);
                }
            }
        }

        private static void RunForm()
        {
            form = new MagForm();
            form.FormBorderStyle = FormBorderStyle.None;
            form.StartPosition = FormStartPosition.Manual;
            form.Bounds = vs;
            form.TopMost = true;
            form.ShowInTaskbar = false;
            form.Cursor = Cursors.Cross;
            form.Paint += FormPaint;
            form.MouseMove += FormMouseMove;
            form.MouseDown += FormMouseDown;
            form.KeyDown += FormKeyDown;
            form.Shown += delegate
            {
                Point p = Cursor.Position;
                mx = p.X - vs.X;
                my = p.Y - vs.Y;
                prevMx = mx;
                prevMy = my;
                ForceForeground(form.Handle);
                form.Activate();
            };

            if (selftestMs > 0)
            {
                System.Windows.Forms.Timer st = new System.Windows.Forms.Timer();
                st.Interval = selftestMs;
                st.Tick += delegate { st.Stop(); form.Close(); };
                st.Start();
            }

            timeoutTimer = new System.Windows.Forms.Timer();
            timeoutTimer.Interval = Math.Max(5000, timeoutSec * 1000);
            timeoutTimer.Tick += delegate { timeoutTimer.Stop(); form.Close(); };
            timeoutTimer.Start();

            InstallKeyboardHook();
            Application.Run(form);
        }

        private static void FormPaint(object sender, PaintEventArgs e)
        {
            Rectangle clip = e.ClipRectangle;
            if (clip.Width <= 0 || clip.Height <= 0) clip = new Rectangle(0, 0, vs.Width, vs.Height);
            e.Graphics.DrawImage(bg, clip, clip, GraphicsUnit.Pixel);
            DrawScene(e.Graphics);
        }

        private static void FormMouseMove(object sender, MouseEventArgs e)
        {
            // 旧位置若只包含放大镜圆，连接鼠标的虚线和鼠标小方框会留在屏幕上形成点状拖影；
            // 这里把鼠标点、连线、小方框也一起纳入重绘区域。
            Rectangle oldScene = SceneRect(prevMx, prevMy);
            Point p = Cursor.Position;
            mx = p.X - vs.X;
            my = p.Y - vs.Y;
            Rectangle newScene = SceneRect(mx, my);
            form.Invalidate(Rectangle.Union(oldScene, newScene));
            prevMx = mx;
            prevMy = my;
        }

        private static Rectangle SceneRect(int px, int py)
        {
            Rectangle lr = LoupeRectFor(px, py);
            Rectangle ir = InfoRect(lr);
            Point c = LoupeCenterFor(px, py);
            int x1 = Math.Min(px, c.X) - 5;
            int x2 = Math.Max(px, c.X) + 5;
            int y1 = Math.Min(py, c.Y) - 5;
            int y2 = Math.Max(py, c.Y) + 5;
            Rectangle line = Rectangle.FromLTRB(x1, y1, x2, y2);
            Rectangle target = new Rectangle(px - 6, py - 6, 13, 13);
            return Rectangle.Union(Rectangle.Union(lr, ir), Rectangle.Union(line, target));
        }

        private static void FormMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                Point p = Cursor.Position;
                mx = p.X - vs.X;
                my = p.Y - vs.Y;
                if (mx >= 0 && my >= 0 && mx < shot.Width && my < shot.Height)
                {
                    picked = shot.GetPixel(mx, my);
                    hasPicked = true;
                    try
                    {
                        Clipboard.SetText("H" + picked.B.ToString("X2") + picked.G.ToString("X2") + picked.R.ToString("X2"));
                    }
                    catch { }
                }
                form.Close();
            }
            else if (e.Button == MouseButtons.Right)
            {
                form.Close();
            }
        }

        private static void FormKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.KeyCode)
            {
                case Keys.Escape:
                    form.Close();
                    break;
                case Keys.Left:
                    switch (cfg.Direction)
                    {
                        case "tl": cfg.Direction = "bl"; break;
                        case "bl": cfg.Direction = "br"; break;
                        case "br": cfg.Direction = "tr"; break;
                        case "tr": cfg.Direction = "tl"; break;
                    }
                    form.Invalidate();
                    e.Handled = true;
                    break;
                case Keys.Right:
                    switch (cfg.Direction)
                    {
                        case "tl": cfg.Direction = "tr"; break;
                        case "tr": cfg.Direction = "br"; break;
                        case "br": cfg.Direction = "bl"; break;
                        case "bl": cfg.Direction = "tl"; break;
                    }
                    form.Invalidate();
                    e.Handled = true;
                    break;
                case Keys.Up:
                    cfg.Distance = Math.Min(600, cfg.Distance + 8);
                    form.Invalidate();
                    e.Handled = true;
                    break;
                case Keys.Down:
                    cfg.Distance = Math.Max(24, cfg.Distance - 8);
                    form.Invalidate();
                    e.Handled = true;
                    break;
                case Keys.Oemplus:
                    cfg.Zoom = Math.Min(24, cfg.Zoom + 1);
                    form.Invalidate();
                    e.Handled = true;
                    break;
                case Keys.OemMinus:
                    cfg.Zoom = Math.Max(2, cfg.Zoom - 1);
                    form.Invalidate();
                    e.Handled = true;
                    break;
            }
        }

        private static Point LoupeCenter()
        {
            return LoupeCenterFor(mx, my);
        }

        private static Point LoupeCenterFor(int px, int py)
        {
            int sx = 1, sy = 1;
            switch (cfg.Direction)
            {
                case "tl": sx = -1; sy = -1; break;
                case "tr": sx = 1; sy = -1; break;
                case "bl": sx = -1; sy = 1; break;
                case "br": sx = 1; sy = 1; break;
            }
            double off = (double)cfg.Distance / Math.Sqrt(2.0);
            double cx = (double)px + sx * off;
            double cy = (double)py + sy * off;
            double r = (double)cfg.Radius;
            if (cfg.AutoFlip == 1)
            {
                if ((cx - r) < 0 || (cx + r) > vs.Width) cx = (double)px - sx * off;
                if ((cy - r) < 0 || (cy + r) > vs.Height) cy = (double)py - sy * off;
                cx = Math.Max(r, Math.Min((double)vs.Width - r, cx));
                cy = Math.Max(r, Math.Min((double)vs.Height - r, cy));
            }
            return new Point((int)Math.Round(cx), (int)Math.Round(cy));
        }

        private static Rectangle LoupeRect()
        {
            return LoupeRectFor(mx, my);
        }

        private static Rectangle LoupeRectFor(int px, int py)
        {
            Point c = LoupeCenterFor(px, py);
            int r = cfg.Radius;
            return new Rectangle(c.X - r, c.Y - r, 2 * r, 2 * r);
        }

        private static Rectangle InfoRect(Rectangle lr)
        {
            int x = lr.X + lr.Width / 2 - 95;
            x = Math.Max(4, Math.Min(vs.Width - 194, x));
            int y = lr.Y + lr.Height + 12;
            if (y > vs.Height - 70) y = lr.Y - 66;
            y = Math.Max(4, y);
            return new Rectangle(x, y, 190, 54);
        }

        private static void DrawScene(Graphics g)
        {
            Rectangle lr = LoupeRect();
            Rectangle ir = InfoRect(lr);
            int lx = lr.X + lr.Width / 2;
            int ly = lr.Y + lr.Height / 2;

            g.DrawImage(bg, lr, lr, GraphicsUnit.Pixel);
            g.DrawImage(bg, ir, ir, GraphicsUnit.Pixel);

            using (Pen dot = new Pen(Color.FromArgb(130, 255, 255, 255), 1))
            {
                dot.DashStyle = DashStyle.Dot;
                g.DrawLine(dot, mx, my, lx, ly);
            }

            int srcSize = Math.Max(2, lr.Width / cfg.Zoom);
            Rectangle src = new Rectangle(mx - srcSize / 2, my - srcSize / 2, srcSize, srcSize);
            src.Intersect(new Rectangle(0, 0, shot.Width, shot.Height));

            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddEllipse(lr);
                GraphicsState st = g.Save();
                g.SetClip(path);
                if (src.Width > 0 && src.Height > 0)
                {
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(shot, lr, src, GraphicsUnit.Pixel);
                }
                g.Restore(st);
                using (Pen ring = new Pen(Color.White, 2)) g.DrawEllipse(ring, lr);
            }

            using (Pen pen = new Pen(Color.FromArgb(235, 255, 255, 255), 1))
            {
                g.DrawLine(pen, lx - 9, ly, lx + 9, ly);
                g.DrawLine(pen, lx, ly - 9, lx, ly + 9);
                g.DrawRectangle(pen, mx - 3, my - 3, 6, 6);
            }

            if (mx >= 0 && my >= 0 && mx < shot.Width && my < shot.Height)
            {
                Color c = shot.GetPixel(mx, my);
                string hex = "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2");
                string ass = "H" + c.B.ToString("X2") + c.G.ToString("X2") + c.R.ToString("X2");
                using (SolidBrush card = new SolidBrush(Color.FromArgb(225, 10, 14, 20)))
                {
                    g.FillRectangle(card, ir);
                }
                using (SolidBrush sw = new SolidBrush(c))
                {
                    g.FillRectangle(sw, ir.X + 8, ir.Y + 11, 32, 32);
                }
                using (Font font = new Font("Consolas", 10f))
                using (SolidBrush tb = new SolidBrush(Color.White))
                {
                    g.DrawString(hex, font, tb, ir.X + 48, ir.Y + 7);
                    g.DrawString(ass, font, tb, ir.X + 48, ir.Y + 28);
                }
            }
            lastRect = SceneRect(mx, my);
        }

        private static void ForceForeground(IntPtr h)
        {
            try
            {
                IntPtr fg = GetForegroundWindow();
                uint pid;
                uint fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out pid) : 0;
                uint myThread = GetCurrentThreadId();
                bool attached = false;
                if (fgThread != 0 && fgThread != myThread)
                {
                    attached = AttachThreadInput(myThread, fgThread, true);
                }
                SetForegroundWindow(h);
                BringWindowToTop(h);
                if (attached)
                {
                    AttachThreadInput(myThread, fgThread, false);
                }
            }
            catch { }
        }

        private static void InstallKeyboardHook()
        {
            try
            {
                hookProc = HookCallback;
                hookHandle = SetWindowsHookEx(WH_KEYBOARD_LL, hookProc, GetModuleHandle(null), 0);
            }
            catch { }
        }

        private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0 && (wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN))
                {
                    KBDLLHOOKSTRUCT k = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                    if (HandleKey((int)k.vkCode)) return (IntPtr)1;
                }
            }
            catch { }
            return CallNextHookEx(hookHandle, nCode, wParam, lParam);
        }

        private static bool HandleKey(int vk)
        {
            switch (vk)
            {
                case 0x1B:
                    if (form != null) form.BeginInvoke(new Action(delegate { form.Close(); }));
                    return true;
                case 0x25:
                    switch (cfg.Direction)
                    {
                        case "tl": cfg.Direction = "bl"; break;
                        case "bl": cfg.Direction = "br"; break;
                        case "br": cfg.Direction = "tr"; break;
                        case "tr": cfg.Direction = "tl"; break;
                    }
                    if (form != null) form.Invalidate();
                    return true;
                case 0x27:
                    switch (cfg.Direction)
                    {
                        case "tl": cfg.Direction = "tr"; break;
                        case "tr": cfg.Direction = "br"; break;
                        case "br": cfg.Direction = "bl"; break;
                        case "bl": cfg.Direction = "tl"; break;
                    }
                    if (form != null) form.Invalidate();
                    return true;
                case 0x26:
                    cfg.Distance = Math.Min(600, cfg.Distance + 8);
                    if (form != null) form.Invalidate();
                    return true;
                case 0x28:
                    cfg.Distance = Math.Max(24, cfg.Distance - 8);
                    if (form != null) form.Invalidate();
                    return true;
                case 0xBB:
                    cfg.Zoom = Math.Min(24, cfg.Zoom + 1);
                    if (form != null) form.Invalidate();
                    return true;
                case 0xBD:
                    cfg.Zoom = Math.Max(2, cfg.Zoom - 1);
                    if (form != null) form.Invalidate();
                    return true;
            }
            return false;
        }

        private static void Cleanup()
        {
            if (cleaning) return;
            cleaning = true;
            try { if (hookHandle != IntPtr.Zero) { UnhookWindowsHookEx(hookHandle); hookHandle = IntPtr.Zero; } } catch { }
            try { if (timeoutTimer != null) timeoutTimer.Stop(); } catch { }
            try { if (form != null) form.Dispose(); } catch { }
            if (hidden.Count > 0) Thread.Sleep(120);
            for (int i = 0; i < hidden.Count; i++)
            {
                try { ShowWindow(hidden[i], 5); } catch { }
            }
            for (int i = 0; i < hidden.Count; i++)
            {
                if (hiddenTitles[i].IndexOf("\u62A0\u5934\u50CF", StringComparison.Ordinal) >= 0 ||
                    hiddenTitles[i].IndexOf("\u5934\u50CF\u5DE5\u574A", StringComparison.Ordinal) >= 0)
                {
                    try { ShowWindow(hidden[i], 9); BringWindowToTop(hidden[i]); SetForegroundWindow(hidden[i]); } catch { }
                }
            }
            try { if (shot != null) shot.Dispose(); } catch { }
            try { if (bg != null) bg.Dispose(); } catch { }
            SaveCfg();
            if (hasPicked)
            {
                Console.WriteLine("picked H" + picked.B.ToString("X2") + picked.G.ToString("X2") + picked.R.ToString("X2"));
            }
        }
    }
}
