using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

[assembly: System.Reflection.AssemblyTitle("ASS Color Picker")]
[assembly: System.Reflection.AssemblyProduct("ASS Color Picker")]
[assembly: System.Reflection.AssemblyCompany("ASSColorPicker")]
[assembly: System.Reflection.AssemblyVersion("1.9.6.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.9.6.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("1.9.6")]

namespace ASSColorPicker
{
    internal static class Program
    {
        private const int BasePort = 47823;
        private const int PortTries = 20;
        private const int PickTimeoutMs = 180000;
        private const int IdleExitMs = 150000;

        private static string appDir;
        private static string htmlPath;
        private static string magnifierPath;
        private static string magnifierExe;
        private static string statePath;
        private static int port;
        private static string token;
        private static int lastSeen;
        private static volatile bool sawPage;
        private static int pickBusy;
        private static int pickRequested;
        private static int pickSeq;
        private static int keepAppNext;
        private static bool autoPick;
        private static bool keepAppArg;
        private static readonly object logLock = new object();

        private static int Main(string[] args)
        {
            appDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            htmlPath = Path.Combine(appDir, "ASSColorPicker.html");
            magnifierPath = Path.Combine(appDir, "MagnifierPicker.ps1");
            magnifierExe = Path.Combine(appDir, "MagnifierPicker.exe");
            statePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ASSColorPicker", "pick-state.json");
            foreach (string a in args)
            {
                if (a.Equals("--pick", StringComparison.OrdinalIgnoreCase) || a.Equals("-pick", StringComparison.OrdinalIgnoreCase)) autoPick = true;
                if (a.Equals("--keep-app", StringComparison.OrdinalIgnoreCase) || a.Equals("-keep-app", StringComparison.OrdinalIgnoreCase))
                {
                    keepAppArg = true;
                    keepAppNext = 1;
                }
            }
            Log("start dir=" + appDir + (autoPick ? " pick" : "") + (keepAppArg ? " keep-app" : ""));

            // 先尝试直接绑端口：没有实例时省掉一次连接探测（约 250ms）
            TcpListener listener = null;
            try
            {
                listener = new TcpListener(IPAddress.Loopback, BasePort);
                listener.Start();
                port = BasePort;
            }
            catch (SocketException)
            {
                listener = null;
            }

            if (listener == null)
            {
                int alivePort = ProbeExisting();
                if (alivePort > 0)
                {
                    HandleExisting(alivePort);
                    return 0;
                }
                for (int i = 1; i < PortTries; i++)
                {
                    int p = BasePort + i;
                    try
                    {
                        listener = new TcpListener(IPAddress.Loopback, p);
                        listener.Start();
                        port = p;
                        break;
                    }
                    catch (SocketException)
                    {
                        listener = null;
                    }
                }
            }
            if (listener == null)
            {
                Log("no free port");
                return 2;
            }

            token = Guid.NewGuid().ToString("N");
            lastSeen = Environment.TickCount;
            Log("listening 127.0.0.1:" + port);

            Thread t = new Thread(AcceptLoop);
            t.IsBackground = true;
            t.Start(listener);

            OpenBrowser("http://127.0.0.1:" + port + "/" + (autoPick ? "?pick=1" : ""));

            int started = Environment.TickCount;
            while (true)
            {
                Thread.Sleep(1000);
                if (pickBusy != 0) { lastSeen = Environment.TickCount; continue; }
                int idle = unchecked(Environment.TickCount - lastSeen);
                if (sawPage && idle > IdleExitMs) break;
                if (!sawPage && unchecked(Environment.TickCount - started) > 180000) break;
            }
            Log("exit idle");
            return 0;
        }

        private static void HandleExisting(int alivePort)
        {
            Log("existing instance on " + alivePort);
            if (autoPick)
            {
                string rp = "http://127.0.0.1:" + alivePort + "/api/request-pick" + (keepAppArg ? "?keepApp=1" : "");
                string resp = HttpPost(rp, "");
                bool page = resp != null && resp.IndexOf("\"page\":true", StringComparison.OrdinalIgnoreCase) >= 0;
                // 本地再确认一次窗口：兼容旧版本服务端可能误报在线
                if (page && HasPickerWindow()) return;
            }
            OpenBrowser("http://127.0.0.1:" + alivePort + "/" + (autoPick ? "?pick=1" : ""));
        }

        private static string HttpPost(string url, string body)
        {
            try
            {
                Uri u = new Uri(url);
                using (TcpClient c = new TcpClient())
                {
                    c.Connect(IPAddress.Loopback, u.Port);
                    c.ReceiveTimeout = 3000;
                    using (NetworkStream ns = c.GetStream())
                    {
                        byte[] bb = Encoding.UTF8.GetBytes(body);
                        string head = "POST " + u.PathAndQuery + " HTTP/1.1\r\nHost: 127.0.0.1\r\nContent-Length: " + bb.Length + "\r\nConnection: close\r\n\r\n";
                        byte[] hb = Encoding.ASCII.GetBytes(head);
                        ns.Write(hb, 0, hb.Length);
                        ns.Write(bb, 0, bb.Length);
                        ns.Flush();
                        MemoryStream ms = new MemoryStream();
                        byte[] buf = new byte[4096];
                        int n;
                        while ((n = ns.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                        string s = Encoding.UTF8.GetString(ms.ToArray());
                        int i = s.IndexOf("\r\n\r\n");
                        return i >= 0 ? s.Substring(i + 4) : s;
                    }
                }
            }
            catch (Exception e)
            {
                Log("httppost: " + e.Message);
                return null;
            }
        }

        private static void WriteState(bool picking, int seq, string result)
        {
            try
            {
                string dir = Path.GetDirectoryName(statePath);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string json = "{\"picking\":" + (picking ? "true" : "false") + ",\"seq\":" + seq +
                              (result != null ? ",\"result\":\"" + result + "\"" : "") +
                              ",\"t\":" + DateTime.Now.Ticks + "}";
                File.WriteAllText(statePath, json, new UTF8Encoding(false));
            }
            catch { }
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int nMax);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr w, IntPtr l);

        private static bool HasPickerWindow()
        {
            bool found = false;
            StringBuilder sb = new StringBuilder(512);
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                sb.Length = 0;
                if (GetWindowText(h, sb, sb.Capacity) <= 0) return true;
                string t = sb.ToString();
                if (t.IndexOf("ASS \u53D6\u8272\u5668", StringComparison.Ordinal) >= 0 ||
                    t.IndexOf("Aegisub \u989C\u8272\u4EE3\u7801", StringComparison.Ordinal) >= 0)
                {
                    found = true;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        private static void CloseAllWindows()
        {
            const uint WM_CLOSE = 0x0010;
            StringBuilder sb = new StringBuilder(512);
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (!IsWindowVisible(h)) return true;
                sb.Length = 0;
                if (GetWindowText(h, sb, sb.Capacity) <= 0) return true;
                string t = sb.ToString();
                if (t.IndexOf("\u62A0\u5934\u50CF", StringComparison.Ordinal) >= 0 ||
                    t.IndexOf("\u5934\u50CF\u5DE5\u574A", StringComparison.Ordinal) >= 0 ||
                    t.IndexOf("ASS \u53D6\u8272\u5668", StringComparison.Ordinal) >= 0 ||
                    t.IndexOf("Aegisub \u989C\u8272\u4EE3\u7801", StringComparison.Ordinal) >= 0)
                {
                    PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                }
                return true;
            }, IntPtr.Zero);
            Log("close-all posted");
        }

        private static void AcceptLoop(object state)
        {
            TcpListener l = (TcpListener)state;
            while (true)
            {
                try
                {
                    TcpClient c = l.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(HandleClient, c);
                }
                catch (Exception e)
                {
                    Log("accept: " + e.Message);
                    return;
                }
            }
        }

        private static void HandleClient(object state)
        {
            TcpClient client = (TcpClient)state;
            try
            {
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 30000;
                using (NetworkStream ns = client.GetStream())
                {
                    Req req = ReadRequest(ns);
                    if (req == null) return;
                    lastSeen = Environment.TickCount;

                    string path = req.Path;
                    int q = path.IndexOf('?');
                    string query = q >= 0 ? path.Substring(q + 1) : "";
                    if (q >= 0) path = path.Substring(0, q);

                    if (path == "/api/health")
                    {
                        SendJson(ns, 200, "{\"ok\":true,\"app\":\"ass-picker\",\"version\":\"1.9.6\"}");
                        return;
                    }
                    if (path == "/api/ping")
                    {
                        sawPage = true;
                        SendEmpty(ns, 204);
                        return;
                    }
                    if (path == "/api/bye")
                    {
                        // Do not exit here: every window close or reload fires pagehide.
                        // Exiting would kill the server other windows still use; the idle watchdog handles shutdown.
                        SendEmpty(ns, 204);
                        return;
                    }
                    if (path == "/api/request-pick")
                    {
                        if (query.IndexOf("keepApp=1", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            Interlocked.Exchange(ref keepAppNext, 1);
                        }
                        // “页面在线”必须看取色器窗口是否真的存在：
                        // 健康探测/请求本身会刷新 lastSeen，用时间判断会把没有窗口的残留实例当成在线。
                        bool pageAlive = HasPickerWindow();
                        // 页面不在线时由启动器开新窗口（?pick=1 会自动吸色），
                        // 这里不要再排队，否则新页面会连着吸两次。
                        Interlocked.Exchange(ref pickRequested, pageAlive ? 1 : 0);
                        SendJson(ns, 200, "{\"ok\":true,\"page\":" + (pageAlive ? "true" : "false") + "}");
                        return;
                    }
                    if (path == "/api/poll-pick")
                    {
                        sawPage = true;
                        string qtok = req.GetHeader("x-token");
                        if (qtok == null && query.StartsWith("t=")) qtok = query.Substring(2);
                        if (qtok != token) { SendJson(ns, 403, "{\"ok\":false,\"error\":\"token\"}"); return; }
                        int wanted = Interlocked.Exchange(ref pickRequested, 0);
                        SendJson(ns, 200, "{\"pick\":" + (wanted != 0 ? "true" : "false") + "}");
                        return;
                    }
                    if (path == "/api/close-all")
                    {
                        sawPage = true;
                        string ctok = req.GetHeader("x-token");
                        if (ctok == null && query.StartsWith("t=")) ctok = query.Substring(2);
                        if (ctok != token) { SendJson(ns, 403, "{\"ok\":false,\"error\":\"token\"}"); return; }
                        SendJson(ns, 200, "{\"ok\":true}");
                        ThreadPool.QueueUserWorkItem(delegate
                        {
                            Thread.Sleep(150);
                            CloseAllWindows();
                            Thread.Sleep(350);
                            Environment.Exit(0);
                        });
                        return;
                    }
                    if (path == "/api/settings")
                    {
                        sawPage = true;
                        string stok = req.GetHeader("x-token");
                        if (stok == null && query.StartsWith("t=")) stok = query.Substring(2);
                        if (stok != token) { SendJson(ns, 403, "{\"ok\":false,\"error\":\"token\"}"); return; }
                        if (req.Method == "POST")
                        {
                            string serr;
                            string sjson = SaveSettings(req.Body, out serr);
                            if (sjson == null) SendJson(ns, 400, "{\"ok\":false,\"error\":\"" + serr + "\"}");
                            else SendJson(ns, 200, sjson);
                        }
                        else
                        {
                            SendJson(ns, 200, ReadSettingsJson());
                        }
                        return;
                    }
                    if (path == "/api/pick")
                    {
                        sawPage = true;
                        string tok = req.GetHeader("x-token");
                        if (tok == null && query.StartsWith("t=")) tok = query.Substring(2);
                        if (tok != token) { SendJson(ns, 403, "{\"ok\":false,\"error\":\"token\"}"); return; }
                        if (Interlocked.CompareExchange(ref pickBusy, 1, 0) != 0)
                        {
                            SendJson(ns, 409, "{\"ok\":false,\"busy\":true}");
                            return;
                        }
                        bool keepApp = Interlocked.Exchange(ref keepAppNext, 0) != 0;
                        int seq = Interlocked.Increment(ref pickSeq);
                        WriteState(true, seq, null);
                        try
                        {
                            string result;
                            try
                            {
                                result = RunMagnifier(keepApp);
                            }
                            catch (Exception ex)
                            {
                                Log("pick: " + ex.Message);
                                result = "{\"ok\":false,\"canceled\":true}";
                            }
                            bool ok = result.IndexOf("\"ok\":true", StringComparison.OrdinalIgnoreCase) >= 0;
                            WriteState(false, seq, ok ? "picked" : "canceled");
                            SendJson(ns, 200, result);
                        }
                        finally
                        {
                            Interlocked.Exchange(ref pickBusy, 0);
                        }
                        return;
                    }
                    if (path == "/" || path == "/index.html" || path == "/ASSColorPicker.html")
                    {
                        sawPage = true;
                        ServePage(ns);
                        return;
                    }
                    SendJson(ns, 404, "{\"ok\":false,\"error\":\"not found\"}");
                }
            }
            catch (Exception e)
            {
                Log("client: " + e.Message);
            }
            finally
            {
                try { client.Close(); } catch { }
            }
        }

        private static void ServePage(NetworkStream ns)
        {
            if (!File.Exists(htmlPath))
            {
                SendJson(ns, 500, "{\"ok\":false,\"error\":\"ASSColorPicker.html missing\"}");
                return;
            }
            string html = File.ReadAllText(htmlPath, Encoding.UTF8);
            string inject = "<script>window.__ASS_PICK_TOKEN=\"" + token + "\";window.__ASS_PICK_PORT=" + port + ";</script>";
            int at = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
            if (at >= 0) html = html.Substring(0, at) + inject + "\n" + html.Substring(at);
            else html = inject + html;

            byte[] body = Encoding.UTF8.GetBytes(html);
            string head =
                "HTTP/1.1 200 OK\r\n" +
                "Content-Type: text/html; charset=utf-8\r\n" +
                "Cache-Control: no-store\r\n" +
                "Content-Length: " + body.Length + "\r\n" +
                "Connection: close\r\n\r\n";
            byte[] hb = Encoding.ASCII.GetBytes(head);
            ns.Write(hb, 0, hb.Length);
            ns.Write(body, 0, body.Length);
            ns.Flush();
        }

        private static string RunMagnifier(bool keepApp)
        {
            if (File.Exists(magnifierExe)) return RunMagnifierExe(keepApp);
            if (!File.Exists(magnifierPath))
            {
                Log("magnifier missing");
                return "{\"ok\":false,\"error\":\"MagnifierPicker.ps1 missing\"}";
            }
            string ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
            if (!File.Exists(ps)) ps = "powershell.exe";

            ProcessStartInfo psi = new ProcessStartInfo(ps,
                "-STA -NoProfile -ExecutionPolicy Bypass -File \"" + magnifierPath + "\"");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.WorkingDirectory = appDir;
            if (keepApp) psi.EnvironmentVariables["MAG_KEEP_APP"] = "1";

            StringBuilder stdout = new StringBuilder();
            StringBuilder stderr = new StringBuilder();
            using (Process p = new Process())
            {
                p.StartInfo = psi;
                p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data != null) lock (stdout) stdout.AppendLine(e.Data);
                };
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data != null) lock (stderr) stderr.AppendLine(e.Data);
                };
                try
                {
                    p.Start();
                }
                catch (Exception e)
                {
                    Log("ps start: " + e.Message);
                    return "{\"ok\":false,\"error\":\"powershell start failed\"}";
                }
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (!p.WaitForExit(PickTimeoutMs))
                {
                    try { p.Kill(); } catch { }
                    Log("magnifier timeout");
                    return "{\"ok\":false,\"canceled\":true,\"timeout\":true}";
                }
                p.WaitForExit();
            }

            return BuildPickResult(stdout, stderr);
        }

        private static string RunMagnifierExe(bool keepApp)
        {
            ProcessStartInfo psi = new ProcessStartInfo(magnifierExe, keepApp ? "-KeepApp" : "");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.WorkingDirectory = appDir;

            StringBuilder stdout = new StringBuilder();
            StringBuilder stderr = new StringBuilder();
            using (Process p = new Process())
            {
                p.StartInfo = psi;
                p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data != null) lock (stdout) stdout.AppendLine(e.Data);
                };
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data != null) lock (stderr) stderr.AppendLine(e.Data);
                };
                try
                {
                    p.Start();
                }
                catch (Exception e)
                {
                    Log("magnifier start: " + e.Message);
                    return "{\"ok\":false,\"error\":\"magnifier start failed\"}";
                }
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (!p.WaitForExit(PickTimeoutMs))
                {
                    try { p.Kill(); } catch { }
                    Log("magnifier timeout");
                    return "{\"ok\":false,\"canceled\":true,\"timeout\":true}";
                }
                p.WaitForExit();
            }
            return BuildPickResult(stdout, stderr);
        }

        private static string BuildPickResult(StringBuilder stdout, StringBuilder stderr)
        {
            string all;
            lock (stdout) all = stdout.ToString();
            string err;
            lock (stderr) err = stderr.ToString();
            if (err.Trim().Length > 0) Log("magnifier stderr: " + err.Trim().Replace("\r", " ").Replace("\n", " | "));

            int r, g, b;
            if (TryParsePicked(all, out r, out g, out b))
            {
                string ass = "H" + b.ToString("X2") + g.ToString("X2") + r.ToString("X2");
                string hex = "#" + r.ToString("X2") + g.ToString("X2") + b.ToString("X2");
                Log("picked " + ass);
                return "{\"ok\":true,\"ass\":\"" + ass + "\",\"hex\":\"" + hex + "\",\"r\":" + r + ",\"g\":" + g + ",\"b\":" + b + "}";
            }
            Log("canceled");
            return "{\"ok\":false,\"canceled\":true}";
        }

        private static bool TryParsePicked(string text, out int r, out int g, out int b)
        {
            r = g = b = 0;
            if (string.IsNullOrEmpty(text)) return false;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                int i = line.IndexOf("picked H", StringComparison.OrdinalIgnoreCase);
                if (i < 0) continue;
                string hex = line.Substring(i + 8).Trim();
                if (hex.Length < 6) continue;
                hex = hex.Substring(0, 6);
                int v;
                if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) continue;
                b = (v >> 16) & 0xFF;
                g = (v >> 8) & 0xFF;
                r = v & 0xFF;
                return true;
            }
            return false;
        }

        private static Req ReadRequest(NetworkStream ns)
        {
            MemoryStream buf = new MemoryStream();
            byte[] one = new byte[1];
            int state = 0;
            while (buf.Length < 32768)
            {
                int n = ns.Read(one, 0, 1);
                if (n <= 0) break;
                byte ch = one[0];
                buf.WriteByte(ch);
                if (ch == (byte)'\r' && (state == 0 || state == 2)) state++;
                else if (ch == (byte)'\n' && (state == 1 || state == 3)) state++;
                else state = 0;
                if (state == 4) break;
            }
            if (buf.Length == 0) return null;
            string head = Encoding.UTF8.GetString(buf.ToArray());
            string[] lines = head.Split(new string[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return null;
            string[] first = lines[0].Split(' ');
            if (first.Length < 2) return null;

            Req req = new Req();
            req.Method = first[0];
            req.Path = first[1];
            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Length == 0) break;
                int c = line.IndexOf(':');
                if (c <= 0) continue;
                string k = line.Substring(0, c).Trim().ToLowerInvariant();
                string v = line.Substring(c + 1).Trim();
                if (!req.Headers.ContainsKey(k)) req.Headers[k] = v;
            }
            int len;
            if (req.Headers.ContainsKey("content-length") && int.TryParse(req.Headers["content-length"], out len) && len > 0)
            {
                byte[] body = new byte[len];
                int got = 0;
                while (got < len)
                {
                    int n = ns.Read(body, got, len - got);
                    if (n <= 0) break;
                    got += n;
                }
                req.Body = Encoding.UTF8.GetString(body, 0, got);
            }
            return req;
        }

        private static void SendJson(NetworkStream ns, int code, string json)
        {
            Send(ns, code, "application/json; charset=utf-8", json);
        }

        private static void SendEmpty(NetworkStream ns, int code)
        {
            string head = "HTTP/1.1 " + code + " " + Reason(code) + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            byte[] hb = Encoding.ASCII.GetBytes(head);
            ns.Write(hb, 0, hb.Length);
            ns.Flush();
        }

        private static void Send(NetworkStream ns, int code, string type, string body)
        {
            byte[] bb = Encoding.UTF8.GetBytes(body);
            string head =
                "HTTP/1.1 " + code + " " + Reason(code) + "\r\n" +
                "Content-Type: " + type + "\r\n" +
                "Cache-Control: no-store\r\n" +
                "Content-Length: " + bb.Length + "\r\n" +
                "Connection: close\r\n\r\n";
            byte[] hb = Encoding.ASCII.GetBytes(head);
            ns.Write(hb, 0, hb.Length);
            ns.Write(bb, 0, bb.Length);
            ns.Flush();
        }

        private static string Reason(int code)
        {
            switch (code)
            {
                case 200: return "OK";
                case 204: return "No Content";
                case 403: return "Forbidden";
                case 404: return "Not Found";
                case 409: return "Conflict";
                case 500: return "Internal Server Error";
                default: return "OK";
            }
        }

        private static int ProbeExisting()
        {
            for (int i = 0; i < PortTries; i++)
            {
                int p = BasePort + i;
                try
                {
                    using (TcpClient c = new TcpClient())
                    {
                        IAsyncResult ar = c.BeginConnect(IPAddress.Loopback, p, null, null);
                        if (!ar.AsyncWaitHandle.WaitOne(250)) continue;
                        c.EndConnect(ar);
                        using (NetworkStream ns = c.GetStream())
                        {
                            c.ReceiveTimeout = 700;
                            byte[] req = Encoding.ASCII.GetBytes("GET /api/health HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
                            ns.Write(req, 0, req.Length);
                            ns.Flush();
                            // 响应头和 JSON 可能分两次到达，必须读到流结束再判断
                            StringBuilder sb = new StringBuilder();
                            byte[] buf = new byte[1024];
                            try
                            {
                                int n;
                                while ((n = ns.Read(buf, 0, buf.Length)) > 0)
                                {
                                    sb.Append(Encoding.UTF8.GetString(buf, 0, n));
                                    if (sb.ToString().IndexOf("ass-picker", StringComparison.OrdinalIgnoreCase) >= 0) return p;
                                }
                            }
                            catch { }
                            if (sb.ToString().IndexOf("ass-picker", StringComparison.OrdinalIgnoreCase) >= 0) return p;
                        }
                    }
                }
                catch { }
            }
            return 0;
        }

        private static void OpenBrowser(string url)
        {
            string profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ASSColorPicker", "profile");
            try { Directory.CreateDirectory(profile); } catch { }

            string[] cands = new string[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe")
            };
            foreach (string exe in cands)
            {
                if (!File.Exists(exe)) continue;
                try
                {
                    string args = "--user-data-dir=\"" + profile + "\" --app=" + url +
                                  " --window-size=760,410 --no-first-run --no-default-browser-check --do-not-de-elevate";
                    Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false });
                    Log("browser " + Path.GetFileName(exe) + " " + url);
                    return;
                }
                catch (Exception e)
                {
                    Log("browser fail: " + e.Message);
                }
            }
            try
            {
                Process.Start(url);
                Log("default browser " + url);
            }
            catch (Exception e)
            {
                Log("open fail: " + e.Message);
            }
        }

        private static string SettingsPath { get { return Path.Combine(appDir, "magnifier.ini"); } }

        private static Dictionary<string, string> ReadIni()
        {
            Dictionary<string, string> kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            kv["direction"] = "br";
            kv["distance"] = "90";
            kv["autoFlip"] = "1";
            kv["zoom"] = "8";
            kv["radius"] = "72";
            string lx = null, ly = null;
            if (File.Exists(SettingsPath))
            {
                foreach (string raw in File.ReadAllLines(SettingsPath, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim();
                    string v = line.Substring(eq + 1).Trim();
                    if (k.Equals("offsetX", StringComparison.OrdinalIgnoreCase)) { lx = v; continue; }
                    if (k.Equals("offsetY", StringComparison.OrdinalIgnoreCase)) { ly = v; continue; }
                    if (kv.ContainsKey(k)) kv[k] = v;
                }
            }
            if (lx != null && ly != null)
            {
                int x, y;
                if (int.TryParse(lx, out x) && int.TryParse(ly, out y) && x != 0 && y != 0)
                {
                    kv["direction"] = x < 0 ? (y < 0 ? "tl" : "bl") : (y < 0 ? "tr" : "br");
                    kv["distance"] = Math.Max(24, Math.Min(600, (int)Math.Round(Math.Sqrt((double)x * x + (double)y * y)))).ToString();
                }
            }
            string d = kv["direction"];
            if (d != "tl" && d != "tr" && d != "bl" && d != "br") kv["direction"] = "br";
            int dist;
            if (!int.TryParse(kv["distance"], out dist)) dist = 90;
            kv["distance"] = Math.Max(24, Math.Min(600, dist)).ToString();
            if (kv["autoFlip"] != "1") kv["autoFlip"] = "0";
            return kv;
        }

        private static void WriteIni(Dictionary<string, string> kv)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# magnifier settings");
            sb.AppendLine("# direction: tl/tr/bl/br (top-left/top-right/bottom-left/bottom-right)");
            sb.AppendLine("# distance: px from mouse to loupe center");
            sb.AppendLine("# autoFlip: 1 = flip the out-of-bounds axis to keep the loupe on screen");
            sb.AppendLine("# zoom / radius");
            sb.AppendLine("direction=" + kv["direction"]);
            sb.AppendLine("distance=" + kv["distance"]);
            sb.AppendLine("autoFlip=" + kv["autoFlip"]);
            sb.AppendLine("zoom=" + kv["zoom"]);
            sb.AppendLine("radius=" + kv["radius"]);
            File.WriteAllText(SettingsPath, sb.ToString(), new UTF8Encoding(false));
        }

        private static string ReadSettingsJson()
        {
            Dictionary<string, string> kv = ReadIni();
            int dist;
            int.TryParse(kv["distance"], out dist);
            bool auto = kv["autoFlip"] == "1";
            return "{\"ok\":true,\"direction\":\"" + kv["direction"] + "\",\"distance\":" + dist +
                   ",\"autoFlip\":" + (auto ? "true" : "false") +
                   ",\"zoom\":" + kv["zoom"] + ",\"radius\":" + kv["radius"] + "}";
        }

        private static string SaveSettings(string body, out string err)
        {
            err = null;
            string dir = JsonStr(body, "direction");
            int dist = JsonInt(body, "distance", -1);
            bool? auto = JsonBool(body, "autoFlip");
            if (dir != null && dir != "tl" && dir != "tr" && dir != "bl" && dir != "br")
            {
                err = "direction";
                return null;
            }
            Dictionary<string, string> kv = ReadIni();
            if (dir != null) kv["direction"] = dir;
            if (dist >= 0) kv["distance"] = Math.Max(24, Math.Min(600, dist)).ToString();
            if (auto.HasValue) kv["autoFlip"] = auto.Value ? "1" : "0";
            try
            {
                WriteIni(kv);
            }
            catch (Exception e)
            {
                Log("settings write: " + e.Message);
                err = "write";
                return null;
            }
            Log("settings " + kv["direction"] + " " + kv["distance"] + " " + kv["autoFlip"]);
            return ReadSettingsJson();
        }

        private static string JsonStr(string s, string key)
        {
            if (string.IsNullOrEmpty(s)) return null;
            int i = s.IndexOf("\"" + key + "\"", StringComparison.OrdinalIgnoreCase);
            if (i < 0) return null;
            int c = s.IndexOf(':', i);
            if (c < 0) return null;
            int q1 = s.IndexOf('"', c + 1);
            if (q1 < 0) return null;
            int q2 = s.IndexOf('"', q1 + 1);
            if (q2 < 0) return null;
            return s.Substring(q1 + 1, q2 - q1 - 1);
        }

        private static int JsonInt(string s, string key, int dflt)
        {
            if (string.IsNullOrEmpty(s)) return dflt;
            int i = s.IndexOf("\"" + key + "\"", StringComparison.OrdinalIgnoreCase);
            if (i < 0) return dflt;
            int c = s.IndexOf(':', i);
            if (c < 0) return dflt;
            int j = c + 1;
            while (j < s.Length && (s[j] == ' ' || s[j] == '\t')) j++;
            int start = j;
            if (j < s.Length && s[j] == '-') j++;
            while (j < s.Length && char.IsDigit(s[j])) j++;
            if (j <= start) return dflt;
            int v;
            return int.TryParse(s.Substring(start, j - start), out v) ? v : dflt;
        }

        private static bool? JsonBool(string s, string key)
        {
            if (string.IsNullOrEmpty(s)) return null;
            int i = s.IndexOf("\"" + key + "\"", StringComparison.OrdinalIgnoreCase);
            if (i < 0) return null;
            int t = s.IndexOf("true", i, StringComparison.OrdinalIgnoreCase);
            int f = s.IndexOf("false", i, StringComparison.OrdinalIgnoreCase);
            if (t < 0 && f < 0) return null;
            if (t >= 0 && (f < 0 || t < f)) return true;
            return false;
        }

        private static void Log(string msg)
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ASSColorPicker");
                Directory.CreateDirectory(dir);
                lock (logLock)
                {
                    File.AppendAllText(Path.Combine(dir, "launcher.log"),
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + msg + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }
        }

        private sealed class Req
        {
            public string Method;
            public string Path;
            public string Body = "";
            public readonly Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public string GetHeader(string name)
            {
                string v;
                return Headers.TryGetValue(name, out v) ? v : null;
            }
        }
    }
}
