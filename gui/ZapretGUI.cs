using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace ZapretGUI
{
    // One general*.bat file turned into a launchable strategy.
    class Strategy
    {
        public string FileName;   // e.g. "general (ALT).bat"
        public string Display;    // e.g. "ALT"
        public override string ToString() { return Display; }
    }

    static class Core
    {
        public const string TaskName = "ZapretGUI";

        public static string Root;
        public static string BinDir { get { return Path.Combine(Root, "bin") + "\\"; } }
        public static string ListsDir { get { return Path.Combine(Root, "lists") + "\\"; } }
        public static string LuaDir { get { return Path.Combine(Root, "lua") + "\\"; } }

        public static string DisplayName(string fileName)
        {
            string n = Path.GetFileNameWithoutExtension(fileName);
            int a = n.IndexOf('(');
            int b = n.LastIndexOf(')');
            if (a >= 0 && b > a) return n.Substring(a + 1, b - a - 1).Trim();
            return "general";
        }

        // Natural sort key: digits are zero-padded, plain "general" first, then ALT*, then others.
        static string SortKey(string fileName)
        {
            string d = DisplayName(fileName);
            int group = d == "general" ? 0 : (Regex.IsMatch(d, @"^ALT\d*$") ? 1 : 2);
            string padded = Regex.Replace(d.ToLowerInvariant(), @"\d+", delegate(Match m) { return m.Value.PadLeft(6, '0'); });
            if (group == 1 && d == "ALT") padded = "alt000001";
            return group + padded;
        }

        public static List<Strategy> LoadStrategies()
        {
            List<Strategy> list = new List<Strategy>();
            try
            {
                string[] files = Directory.GetFiles(Root, "general*.bat");
                Array.Sort(files, delegate(string x, string y)
                {
                    return string.CompareOrdinal(SortKey(Path.GetFileName(x)), SortKey(Path.GetFileName(y)));
                });
                foreach (string f in files)
                {
                    Strategy s = new Strategy();
                    s.FileName = Path.GetFileName(f);
                    s.Display = DisplayName(s.FileName);
                    list.Add(s);
                }
            }
            catch (Exception) { }
            return list;
        }

        // Returns the resolved winws2/winws arguments for a bat file, or null if not found.
        public static string ParseBat(string batPath, out string problem)
        {
            string exeName;
            return ParseBat(batPath, out problem, out exeName);
        }

        // exeName: "winws2.exe" (zapret 2.x) or "winws.exe" (old trees), as written in the bat.
        public static string ParseBat(string batPath, out string problem, out string exeName)
        {
            problem = null;
            exeName = null;
            string[] lines = File.ReadAllLines(batPath, Encoding.UTF8);
            int idx = -1;
            string marker = null;
            for (int i = 0; i < lines.Length && idx < 0; i++)
            {
                if (!lines[i].TrimStart().StartsWith("start", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (string m0 in new string[] { "winws2.exe\"", "winws.exe\"" })
                    if (lines[i].IndexOf(m0, StringComparison.OrdinalIgnoreCase) >= 0) { idx = i; marker = m0; break; }
            }
            if (idx < 0)
            {
                problem = "В файле нет строки запуска winws2.exe";
                return null;
            }
            exeName = marker.Substring(0, marker.Length - 1);
            StringBuilder sb = new StringBuilder();
            for (int i = idx; i < lines.Length; i++)
            {
                string l = lines[i].Trim();
                if (l.Length == 0 && i > idx) continue; // blank lines between ^-continued lines
                bool cont = l.EndsWith("^");
                if (cont) l = l.Substring(0, l.Length - 1).TrimEnd();
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(l);
                if (!cont) break;
            }
            string full = sb.ToString();
            int p = full.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            string args = full.Substring(p + marker.Length).Trim();

            string name = Path.GetFileNameWithoutExtension(batPath);
            string ytOpt, ytProf;
            YoutubeWs(out ytOpt, out ytProf);
            args = ReplaceCI(args, "%YoutubeWSOptions%", ytOpt);
            args = ReplaceCI(args, "%YoutubeWSProfile%", ytProf);
            args = ReplaceCI(args, "%BIN%", BinDir);
            args = ReplaceCI(args, "%LISTS%", ListsDir);
            args = ReplaceCI(args, "%LUA%", LuaDir);
            // Игровой фильтр удалён: переменные из .bat подставляются значением «выключено».
            args = ReplaceCI(args, "%GameFilterTCP%", "12");
            args = ReplaceCI(args, "%GameFilterUDP%", "12");
            args = ReplaceCI(args, "%GameFilter%", "12");
            args = ReplaceCI(args, "%~dp0", Root.TrimEnd('\\') + "\\");
            args = ReplaceCI(args, "%~n0", name);
            args = Regex.Replace(args, @"\s{2,}", " ").Trim();

            Match m = Regex.Match(args, @"%[^%\s""]+%");
            if (m.Success) problem = "Неизвестная переменная: " + m.Value;
            return args;
        }

        // YouTube WS (service.bat :youtube_ws_status). Mode from utils\youtube_ws.enabled ("mode=<name>"),
        // ws-disorder when the file is missing. Unknown mode or "disabled" gives empty strings.
        public static string YoutubeWsMode()
        {
            string mode = "ws-disorder";
            string f = Path.Combine(Root, "utils\\youtube_ws.enabled");
            try
            {
                if (File.Exists(f))
                {
                    mode = "disabled";
                    foreach (string line in File.ReadAllLines(f))
                    {
                        Match m = Regex.Match(line.Trim(), @"^mode=([a-zA-Z][a-zA-Z0-9-]*)$");
                        if (m.Success) mode = m.Groups[1].Value.ToLowerInvariant();
                    }
                }
            }
            catch (Exception) { }
            if (mode != "ws-fake" && mode != "ws-disorder" && mode != "ws-disorder2") mode = "disabled";
            return mode;
        }

        public static void YoutubeWs(out string options, out string profile)
        {
            options = "";
            profile = "";
            string mode = YoutubeWsMode();
            if (mode == "disabled") return;
            string actions, extra = "";
            if (mode == "ws-fake")
            {
                actions = "--lua-desync=fake:blob=gz:tcp_seq=-10000:tcp_ack=-66000:ip_id=zero:repeats=5 --lua-desync=multidisorder:pos=1,midsld:ip_id=zero";
                extra = "--blob=gz:0x00000000";
            }
            else if (mode == "ws-disorder2") actions = "--lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero";
            else actions = "--lua-desync=multidisorder:pos=1,midsld-1:ip_id=zero";
            options = "--wf-tcp-empty=1 --ipcache-hostname=1 --lua-init=@\"..\\lua\\wssize-compensate.lua\" --lua-init=@\"..\\lua\\wssize-retry.lua\"";
            if (extra.Length > 0) options += " " + extra;
            profile = "--name=GooglevideoWS --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 --lua-desync=wssize_first_retry --lua-desync=wssize_compensate --in-range=x --lua-desync=wssize:wsize=1:scale=1 --payload=tls_client_hello " + actions + " --new";
        }

        static string ReplaceCI(string s, string what, string with)
        {
            return Regex.Replace(s, Regex.Escape(what), with.Replace("$", "$$"), RegexOptions.IgnoreCase);
        }

        // Runs a console tool hidden and returns its output; exitCode is set.
        public static string RunTool(string file, string args, out int exitCode)
        {
            exitCode = -1;
            ProcessStartInfo psi = new ProcessStartInfo(file, args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                string o = p.StandardOutput.ReadToEnd();
                string e = p.StandardError.ReadToEnd();
                p.WaitForExit();
                exitCode = p.ExitCode;
                return (o + e).Trim();
            }
        }

        // ---------- user lists (service.bat :load_user_lists) ----------

        // Content zapret requires in the user lists when they would otherwise be empty.
        public static string UserListPlaceholder(string fileName)
        {
            string nl = Environment.NewLine;
            if (fileName == "ipset-exclude-user.txt") return "203.0.113.113/32" + nl;
            if (fileName == "list-general-user.txt") return "# Never leave this file empty" + nl + "domain.example.abc" + nl;
            if (fileName == "list-exclude-user.txt") return "domain.example.abc" + nl;
            return "";
        }

        public static readonly string[] UserListFiles = { "ipset-exclude-user.txt", "list-general-user.txt", "list-exclude-user.txt" };

        public static void EnsureUserLists()
        {
            Directory.CreateDirectory(ListsDir);
            foreach (string name in UserListFiles)
            {
                string path = Path.Combine(ListsDir, name);
                if (!File.Exists(path)) File.WriteAllText(path, UserListPlaceholder(name));
            }
        }

        // ---------- TCP timestamps (service.bat :tcp_enable) ----------

        public static bool TimestampsEnabled()
        {
            int code;
            string o = RunTool("netsh", "interface tcp show global", out code);
            return Regex.IsMatch(o, @"(?i)(timestamps|RFC\s*1323)[^\r\n:]*:\s*enabled");
        }

        public static bool EnableTimestamps()
        {
            int code;
            RunTool("netsh", "interface tcp set global timestamps=enabled", out code);
            return code == 0;
        }

        // null if the service does not exist, otherwise RUNNING / STOPPED / ...
        public static string ServiceState(string name)
        {
            int code;
            string o = RunTool("sc.exe", "query \"" + name + "\"", out code);
            if (code != 0) return null;
            Match m = Regex.Match(o, @":\s*\d+\s+(RUNNING|STOPPED|STOP_PENDING|START_PENDING|PAUSED|PAUSE_PENDING|CONTINUE_PENDING)");
            return m.Success ? m.Groups[1].Value : "UNKNOWN";
        }

        // ---------- static helpers shared by the UI and --cleanup (no MainForm needed) ----------

        public static readonly string[] CoreNames = { "winws2", "winws" };

        public static Process[] FindWinws()
        {
            List<Process> all = new List<Process>();
            foreach (string n in CoreNames) all.AddRange(Process.GetProcessesByName(n));
            return all.ToArray();
        }

        // Kills every winws2.exe / winws.exe. Returns false if any could not be killed.
        public static bool KillWinws(Action<string> log)
        {
            bool ok = true;
            foreach (Process p in FindWinws())
            {
                try
                {
                    log("Найден " + p.ProcessName + ".exe (PID " + p.Id + "), завершаю.");
                    p.Kill();
                    p.WaitForExit(3000);
                }
                catch (Exception ex) { ok = false; log("Не удалось завершить " + p.ProcessName + ".exe: " + ex.Message); }
                finally { p.Dispose(); }
            }
            return ok;
        }

        public static bool DeleteTask(Action<string> log)
        {
            try
            {
                int code;
                string o = RunTool("schtasks.exe", "/Delete /TN " + TaskName + " /F", out code);
                if (code != 0) { log("schtasks /Delete: " + o); return false; }
                log("Автозапуск отключён.");
                return true;
            }
            catch (Exception ex) { log("Ошибка удаления автозапуска: " + ex.Message); return false; }
        }

        // ---------- остатки удалённых функций (VPN через WARP, внешний tg-ws-proxy) ----------

        // Тихо убирает то, что старые версии могли оставить в системе: службу туннеля AmneziaWG zapret-tg,
        // конфиги в %ProgramData%\ZapretGUI и внешний tg-ws-proxy. Ошибки только пишет в журнал, не бросает исключений.
        public static bool RemoveLegacyVpn(Action<string> log)
        {
            bool ok = true;
            try
            {
                const string tunnel = "zapret-tg";
                if (ServiceState("AmneziaWGTunnel$" + tunnel) != null)
                {
                    string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"AmneziaWG\amneziawg.exe");
                    int code;
                    if (File.Exists(exe)) RunTool(exe, "/uninstalltunnelservice " + tunnel, out code);
                    else { RunTool("sc.exe", "stop AmneziaWGTunnel$" + tunnel, out code); RunTool("sc.exe", "delete AmneziaWGTunnel$" + tunnel, out code); }
                    for (int i = 0; i < 20 && ServiceState("AmneziaWGTunnel$" + tunnel) != null; i++) Thread.Sleep(250);
                    if (ServiceState("AmneziaWGTunnel$" + tunnel) != null) ok = false;
                    log("Старый VPN-туннель " + tunnel + (ok ? " удалён." : " не удалось удалить."));
                }
            }
            catch (Exception ex) { ok = false; log("Старый VPN-туннель: " + ex.Message); }
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ZapretGUI");
                foreach (string n in new string[] { "zapret-tg.conf", "warp-account.conf" })
                    if (File.Exists(Path.Combine(dir, n))) File.Delete(Path.Combine(dir, n));
            }
            catch (Exception ex) { ok = false; log("Старые конфиги VPN: " + ex.Message); }
            try
            {
                string pdir = Path.Combine(BinDir, "tg-ws-proxy");
                string pexe = Path.GetFullPath(Path.Combine(pdir, "TgWsProxy.exe"));
                foreach (Process p in Process.GetProcessesByName("TgWsProxy"))
                {
                    try
                    {
                        string path = null;
                        try { path = p.MainModule.FileName; } catch (Exception) { }
                        if (path == null || !string.Equals(Path.GetFullPath(path), pexe, StringComparison.OrdinalIgnoreCase)) continue;
                        p.Kill();
                        p.WaitForExit(3000);
                    }
                    catch (Exception ex) { ok = false; log("Старый tg-ws-proxy: " + ex.Message); }
                    finally { p.Dispose(); }
                }
                if (Directory.Exists(pdir)) { Directory.Delete(pdir, true); log("Удалена папка старого tg-ws-proxy."); }
            }
            catch (Exception ex) { ok = false; log("Старый tg-ws-proxy: " + ex.Message); }
            return ok;
        }

        // ---------- Telegram through the built-in proxy (TgProxy) and a Cloudflare Worker ----------

        public const string TgProxyHost = "127.0.0.1";
        public const int TgProxyPort = 1443;
        public const string DefaultTgWorker = "edge-link-relay.boymep.workers.dev";

        public static bool IsTgSecret(string s)
        {
            return s != null && Regex.IsMatch(s, "^[0-9a-f]{32}$");
        }

        public static string NewTgSecret()
        {
            byte[] b = new byte[16];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider()) rng.GetBytes(b);
            StringBuilder sb = new StringBuilder();
            foreach (byte x in b) sb.Append(x.ToString("x2"));
            return sb.ToString();
        }

        public static byte[] HexBytes(string hex)
        {
            byte[] b = new byte[hex.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return b;
        }

        // "dd" prefix = padded intermediate mode, the same link tg-ws-proxy builds.
        public static string TgProxyLink(string secret)
        {
            return "tg://proxy?server=" + TgProxyHost + "&port=" + TgProxyPort + "&secret=dd" + secret;
        }

        // Worker domains: hidden ini key tgWorker (comma-separated, tried in order), otherwise DefaultTgWorker.
        public static List<string> TgWorkers(Dictionary<string, string> ini)
        {
            List<string> r = new List<string>();
            string v;
            if (ini != null && ini.TryGetValue("tgWorker", out v))
                foreach (string part in v.Split(new char[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string d = part.Trim().ToLowerInvariant();
                    int i = d.IndexOf("://");
                    if (i >= 0) d = d.Substring(i + 3);
                    i = d.IndexOf('/');
                    if (i >= 0) d = d.Substring(0, i);
                    if (Regex.IsMatch(d, "^[a-z0-9]([a-z0-9.-]*[a-z0-9])?$") && !r.Contains(d)) r.Add(d);
                }
            if (r.Count == 0) r.Add(DefaultTgWorker);
            return r;
        }

        // Something already answers on 127.0.0.1:1443 (e.g. a separately started TgWsProxy).
        public static bool TgProxyPortAnswers()
        {
            try
            {
                using (TcpClient c = new TcpClient(AddressFamily.InterNetwork))
                {
                    IAsyncResult ar = c.BeginConnect(IPAddress.Loopback, TgProxyPort, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(500)) return false;
                    c.EndConnect(ar);
                    return true;
                }
            }
            catch (Exception) { return false; }
        }

        // ---------- Telegram Web in browsers: local CONNECT proxy + automatic PAC ----------

        public const int TgWebPortDefault = 1444;
        public static readonly string[] TgWebDomains = new string[] { "telegram.org", "t.me", "telegram.me", "telesco.pe" };
        const string InetSettingsKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

        [System.Runtime.InteropServices.DllImport("wininet.dll", SetLastError = true)]
        static extern bool InternetSetOption(IntPtr hInternet, int option, IntPtr buffer, int length);

        public static int TgWebPort(Dictionary<string, string> ini)
        {
            string v;
            int p;
            if (ini != null && ini.TryGetValue("tgWebPort", out v) && int.TryParse(v, out p) && p > 1023 && p < 65536) return p;
            return TgWebPortDefault;
        }

        public static string TgWebPacUrl(int port) { return "http://" + TgProxyHost + ":" + port + "/proxy.pac"; }

        // Only these names (and their subdomains) may be tunnelled.
        public static bool TgWebAllowed(string host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            string h = host.ToLowerInvariant();
            if (!Regex.IsMatch(h, "^[a-z0-9]([a-z0-9.-]*[a-z0-9])?$")) return false;
            foreach (string d in TgWebDomains)
                if (h == d || h.EndsWith("." + d, StringComparison.Ordinal)) return true;
            return false;
        }

        public static string TgWebPacScript(int port)
        {
            StringBuilder names = new StringBuilder();
            foreach (string d in TgWebDomains) names.Append(names.Length == 0 ? "" : ",").Append('"').Append(d).Append('"');
            return "function FindProxyForURL(url, host) {\r\n" +
                   "  host = host.toLowerCase();\r\n" +
                   "  if (url.substring(0, 6) != \"https:\" && url.substring(0, 4) != \"wss:\") return \"DIRECT\";\r\n" +
                   "  var d = [" + names + "];\r\n" +
                   "  for (var i = 0; i < d.length; i++)\r\n" +
                   "    if (host == d[i] || dnsDomainIs(host, \".\" + d[i])) return \"PROXY " + TgProxyHost + ":" + port + "; DIRECT\";\r\n" +
                   "  return \"DIRECT\";\r\n" +
                   "}\r\n";
        }

        static void InetNotify()
        {
            try
            {
                InternetSetOption(IntPtr.Zero, 39, IntPtr.Zero, 0); // INTERNET_OPTION_SETTINGS_CHANGED
                InternetSetOption(IntPtr.Zero, 37, IntPtr.Zero, 0); // INTERNET_OPTION_REFRESH
            }
            catch (Exception) { }
        }

        // "set" = our PAC written now, "ours" = already ours (left from a crash), "foreign" = another proxy/PAC is configured, not touched.
        public static string TgWebPacEnable(string url)
        {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(InetSettingsKey))
            {
                if (k == null) return "foreign";
                string pac = k.GetValue("AutoConfigURL") as string;
                object en = k.GetValue("ProxyEnable");
                bool proxyOn = false;
                try { proxyOn = en != null && Convert.ToInt32(en) != 0; } catch (Exception) { }
                if (!string.IsNullOrEmpty(pac)) return pac.Equals(url, StringComparison.OrdinalIgnoreCase) ? "ours" : "foreign";
                if (proxyOn) return "foreign";
                k.SetValue("AutoConfigURL", url, Microsoft.Win32.RegistryValueKind.String);
            }
            InetNotify();
            return "set";
        }

        // Removes AutoConfigURL only if it is one of ours (http://127.0.0.1:<port>/proxy.pac). True if removed.
        public static bool TgWebPacDisable()
        {
            bool removed = false;
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(InetSettingsKey, true))
            {
                if (k == null) return false;
                string pac = k.GetValue("AutoConfigURL") as string;
                if (pac != null && Regex.IsMatch(pac.Trim(), "^http://127\\.0\\.0\\.1:[0-9]+/proxy\\.pac$", RegexOptions.IgnoreCase))
                {
                    k.DeleteValue("AutoConfigURL", false);
                    removed = true;
                }
            }
            if (removed) InetNotify();
            return removed;
        }

        // ---------- misc helpers ----------

        public static string LocalVersion()
        {
            try
            {
                string bat = Path.Combine(Root, "service.bat");
                if (File.Exists(bat))
                {
                    Match m = Regex.Match(File.ReadAllText(bat), "set \"LOCAL_VERSION=([^\"]+)\"");
                    if (m.Success) return m.Groups[1].Value.Trim();
                }
            }
            catch (Exception) { }
            return "?";
        }

        public const long DefaultMaxDownload = 20L * 1024 * 1024;

        public static byte[] Download(string url, int timeoutMs)
        {
            return Download(url, timeoutMs, DefaultMaxDownload);
        }

        public static byte[] Download(string url, int timeoutMs, long maxBytes)
        {
            return HttpCall("GET", url, timeoutMs, maxBytes, null, null);
        }

        // GET/POST with a size cap. headers: User-Agent, Accept and Content-Type are mapped to the request properties.
        public static byte[] HttpCall(string method, string url, int timeoutMs, long maxBytes, string body, Dictionary<string, string> headers)
        {
            System.Net.ServicePointManager.SecurityProtocol = (System.Net.SecurityProtocolType)3072; // TLS 1.2
            System.Net.HttpWebRequest req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(url);
            req.Method = method;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.UserAgent = "ZapretGUI";
            req.Headers["Cache-Control"] = "no-cache";
            if (headers != null)
                foreach (KeyValuePair<string, string> kv in headers)
                {
                    if (kv.Key == "User-Agent") req.UserAgent = kv.Value;
                    else if (kv.Key == "Accept") req.Accept = kv.Value;
                    else if (kv.Key == "Content-Type") req.ContentType = kv.Value;
                    else req.Headers[kv.Key] = kv.Value;
                }
            if (body != null)
            {
                byte[] data = new UTF8Encoding(false).GetBytes(body);
                req.ContentLength = data.Length;
                using (Stream rs = req.GetRequestStream()) rs.Write(data, 0, data.Length);
            }
            using (System.Net.WebResponse resp = req.GetResponse())
            {
                if (resp.ContentLength > maxBytes) throw new IOException("Ответ слишком большой");
                using (Stream st = resp.GetResponseStream())
                using (MemoryStream ms = new MemoryStream())
                {
                    byte[] buf = new byte[65536];
                    int n;
                    while ((n = st.Read(buf, 0, buf.Length)) > 0)
                    {
                        ms.Write(buf, 0, n);
                        if (ms.Length > maxBytes) throw new IOException("Ответ слишком большой");
                    }
                    return ms.ToArray();
                }
            }
        }

        // Directory readable/writable only by SYSTEM and Administrators (inherited by new files).
        public static string SecureDataDir()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ZapretGUI");
            try
            {
                System.Security.AccessControl.DirectorySecurity ds = new System.Security.AccessControl.DirectorySecurity();
                ds.SetAccessRuleProtection(true, false);
                System.Security.AccessControl.InheritanceFlags inh = System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit;
                ds.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                    new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                    System.Security.AccessControl.FileSystemRights.FullControl, inh, System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
                ds.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                    new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                    System.Security.AccessControl.FileSystemRights.FullControl, inh, System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir, ds);
                else new DirectoryInfo(dir).SetAccessControl(ds);
            }
            catch (Exception) { Directory.CreateDirectory(dir); }
            return dir;
        }

        public static void OpenShell(string file, string args)
        {
            ProcessStartInfo psi = new ProcessStartInfo(file);
            if (args != null) psi.Arguments = args;
            psi.UseShellExecute = true;
            psi.WorkingDirectory = Root;
            Process.Start(psi);
        }

        // Simple key=value settings file.
        public static Dictionary<string, string> LoadIni()
        {
            Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string path = Path.Combine(Root, "ZapretGUI.ini");
                if (File.Exists(path))
                    foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                    {
                        int i = line.IndexOf('=');
                        if (i > 0) d[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                    }
            }
            catch (Exception) { }
            return d;
        }

        public static void SaveIni(Dictionary<string, string> d)
        {
            StringBuilder sb = new StringBuilder();
            foreach (KeyValuePair<string, string> kv in d) sb.AppendLine(kv.Key + "=" + kv.Value);
            File.WriteAllText(Path.Combine(Root, "ZapretGUI.ini"), sb.ToString(), new UTF8Encoding(false));
        }
    }

    // ---------- Secure DNS: Cloudflare over HTTPS (DoH) on physical adapters, with exact restore ----------

    class DnsAdapter
    {
        public string Id;      // "{GUID}"
        public string Name;    // display only, never used in commands
        public int V4Index = -1;
        public int V6Index = -1;
    }

    class DnsResult
    {
        public bool Ok;
        public List<string> Info = new List<string>();
        public List<string> Errors = new List<string>();
    }

    static class SecureDns
    {
        const string TemplateUrl = "https://cloudflare-dns.com/dns-query";
        static readonly string[] V4Servers = { "1.1.1.1", "1.0.0.1" };
        static readonly string[] V6Servers = { "2606:4700:4700::1111", "2606:4700:4700::1001" };
        const string Tcpip4 = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\";
        const string Tcpip6 = @"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters\Interfaces\";
        const string DnsParams = @"SYSTEM\CurrentControlSet\Services\Dnscache\Parameters";
        const string IfaceBase = @"SYSTEM\CurrentControlSet\Services\Dnscache\InterfaceSpecificParameters\";
        const string GlobalSection = "global";
        static readonly object Gate = new object();

        static readonly string[] ExcludedWords = { "hyper-v", "virtual", "wireguard", "wintun", "happ", "outline", "amneziawg", "zapret", "vpn", "loopback" };

        static string BackupPath() { return Path.Combine(Core.SecureDataDir(), "dns-backup.ini"); }

        // ---------- backup file: [section] + key=value ----------

        class Backup
        {
            public Dictionary<string, Dictionary<string, string>> Sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

            public static Backup Load()
            {
                Backup b = new Backup();
                string path = BackupPath();
                if (!File.Exists(path)) return b;
                Dictionary<string, string> cur = null;
                foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0) continue;
                    if (line.StartsWith("[") && line.EndsWith("]"))
                    {
                        cur = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        b.Sections[line.Substring(1, line.Length - 2)] = cur;
                        continue;
                    }
                    int i = line.IndexOf('=');
                    if (cur != null && i > 0) cur[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                }
                return b;
            }

            public void Save()
            {
                StringBuilder sb = new StringBuilder();
                foreach (KeyValuePair<string, Dictionary<string, string>> s in Sections)
                {
                    sb.AppendLine("[" + s.Key + "]");
                    foreach (KeyValuePair<string, string> kv in s.Value) sb.AppendLine(kv.Key + "=" + kv.Value);
                }
                File.WriteAllText(BackupPath(), sb.ToString(), new UTF8Encoding(false));
            }

            public bool HasAdapters()
            {
                foreach (string k in Sections.Keys) if (!k.Equals(GlobalSection, StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }
        }

        static string Get(Dictionary<string, string> d, string key)
        {
            string v;
            return d.TryGetValue(key, out v) ? v : "";
        }

        static bool ValidGuid(string id)
        {
            return id != null && Regex.IsMatch(id, @"^\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}$");
        }

        // ---------- adapters ----------

        static DnsAdapter ToAdapter(System.Net.NetworkInformation.NetworkInterface ni)
        {
            DnsAdapter a = new DnsAdapter();
            a.Id = ni.Id;
            a.Name = ni.Name;
            try
            {
                System.Net.NetworkInformation.IPInterfaceProperties ip = ni.GetIPProperties();
                if (ni.Supports(System.Net.NetworkInformation.NetworkInterfaceComponent.IPv4))
                {
                    try { a.V4Index = ip.GetIPv4Properties().Index; } catch (Exception) { }
                }
                if (ni.Supports(System.Net.NetworkInformation.NetworkInterfaceComponent.IPv6))
                {
                    try { a.V6Index = ip.GetIPv6Properties().Index; } catch (Exception) { }
                }
            }
            catch (Exception) { }
            return a;
        }

        // Up, Ethernet/Wi-Fi, with a default gateway, not virtual/VPN.
        public static List<DnsAdapter> FindAdapters()
        {
            List<DnsAdapter> r = new List<DnsAdapter>();
            foreach (System.Net.NetworkInformation.NetworkInterface ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                try
                {
                    if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                    System.Net.NetworkInformation.NetworkInterfaceType t = ni.NetworkInterfaceType;
                    if (t != System.Net.NetworkInformation.NetworkInterfaceType.Ethernet &&
                        t != System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211 &&
                        t != System.Net.NetworkInformation.NetworkInterfaceType.GigabitEthernet) continue;
                    string text = (ni.Name + " " + ni.Description).ToLowerInvariant();
                    bool bad = Regex.IsMatch(text, @"\btap\b");
                    foreach (string w in ExcludedWords) if (text.Contains(w)) bad = true;
                    if (bad) continue;
                    bool gw = false;
                    foreach (System.Net.NetworkInformation.GatewayIPAddressInformation g in ni.GetIPProperties().GatewayAddresses)
                        if (!System.Net.IPAddress.Any.Equals(g.Address) && !System.Net.IPAddress.IPv6Any.Equals(g.Address)) gw = true;
                    if (!gw) continue;
                    if (!ValidGuid(ni.Id)) continue;
                    DnsAdapter a = ToAdapter(ni);
                    if (a.V4Index < 0 && a.V6Index < 0) continue;
                    r.Add(a);
                }
                catch (Exception) { }
            }
            return r;
        }

        // Any adapter (even down) by GUID, for restore.
        static DnsAdapter FindById(string id)
        {
            foreach (System.Net.NetworkInformation.NetworkInterface ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                if (string.Equals(ni.Id, id, StringComparison.OrdinalIgnoreCase)) return ToAdapter(ni);
            return null;
        }

        // ---------- registry helpers ----------

        static string ReadNameServer(string baseKey, string id, out bool keyExists)
        {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(baseKey + id))
            {
                keyExists = k != null;
                if (k == null) return "";
                string v = k.GetValue("NameServer") as string;
                return v == null ? "" : v.Trim();
            }
        }

        static void WriteNameServer(string baseKey, string id, string value)
        {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(baseKey + id, true))
            {
                if (k != null) k.SetValue("NameServer", value, Microsoft.Win32.RegistryValueKind.String);
            }
        }

        static string DohPath(string id, bool v6, string server)
        {
            return IfaceBase + id + @"\DohInterfaceSettings\" + (v6 ? "Doh6" : "Doh") + "\\" + server;
        }

        // "-" key absent, "x" key present without DohFlags, otherwise the DohFlags number.
        static string ReadDohState(string path)
        {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(path))
            {
                if (k == null) return "-";
                object v = k.GetValue("DohFlags");
                if (v is int) return ((int)v).ToString();
                return "x";
            }
        }

        static void WriteDohFlags(string path, int flags)
        {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(path))
            {
                k.SetValue("DohFlags", flags, Microsoft.Win32.RegistryValueKind.DWord);
            }
        }

        static void RestoreDohState(string path, string state)
        {
            if (state == "-" || state.Length == 0)
            {
                Microsoft.Win32.Registry.LocalMachine.DeleteSubKeyTree(path, false);
            }
            else if (state == "x")
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(path, true))
                {
                    if (k != null) k.DeleteValue("DohFlags", false);
                }
            }
            else
            {
                int n;
                if (int.TryParse(state, out n)) WriteDohFlags(path, n);
            }
        }

        static void DeleteIfEmpty(string path)
        {
            try
            {
                bool empty;
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(path))
                {
                    if (k == null) return;
                    empty = k.SubKeyCount == 0 && k.ValueCount == 0;
                }
                if (empty) Microsoft.Win32.Registry.LocalMachine.DeleteSubKey(path, false);
            }
            catch (Exception) { }
        }

        static void CleanDohParents(string id)
        {
            string b = IfaceBase + id + @"\DohInterfaceSettings";
            DeleteIfEmpty(b + @"\Doh");
            DeleteIfEmpty(b + @"\Doh6");
            DeleteIfEmpty(b);
        }

        // ---------- netsh ----------

        static bool Netsh(string args, List<string> errors, string what)
        {
            int code;
            string o = Core.RunTool("netsh.exe", args, out code);
            if (code != 0)
            {
                string first = o;
                int nl = first.IndexOf('\n');
                if (nl > 0) first = first.Substring(0, nl);
                errors.Add(what + ": " + first.Trim() + " (код " + code + ")");
                return false;
            }
            return true;
        }

        static void Flush()
        {
            int code;
            try { Core.RunTool("ipconfig.exe", "/flushdns", out code); } catch (Exception) { }
        }

        static bool ListHas(string text, string ip)
        {
            return Regex.IsMatch(text, @"(?<![0-9A-Fa-f:.])" + Regex.Escape(ip) + @"(?![0-9A-Fa-f:.])", RegexOptions.IgnoreCase);
        }

        static List<string> ParseServers(string ns)
        {
            List<string> r = new List<string>();
            foreach (string p in ns.Split(new char[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                System.Net.IPAddress ip;
                if (System.Net.IPAddress.TryParse(p, out ip)) r.Add(ip.ToString());
            }
            return r;
        }

        // ---------- apply ----------

        static Dictionary<string, string> Snapshot(DnsAdapter a)
        {
            Dictionary<string, string> s = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            s["name"] = a.Name.Replace("\r", " ").Replace("\n", " ");
            bool ex;
            string ns4 = ReadNameServer(Tcpip4, a.Id, out ex);
            s["v4"] = a.V4Index >= 0 ? "1" : "0";
            s["v4static"] = ns4.Length > 0 ? "1" : "0";
            s["v4ns"] = ns4;
            string ns6 = ReadNameServer(Tcpip6, a.Id, out ex);
            s["v6"] = a.V6Index >= 0 ? "1" : "0";
            s["v6static"] = ns6.Length > 0 ? "1" : "0";
            s["v6ns"] = ns6;
            foreach (string sv in V4Servers) s["doh." + sv] = ReadDohState(DohPath(a.Id, false, sv));
            foreach (string sv in V6Servers) s["doh6." + sv] = ReadDohState(DohPath(a.Id, true, sv));
            return s;
        }

        static bool ApplyAdapter(DnsAdapter a, List<string> errors)
        {
            string who = "«" + a.Name + "»";
            if (a.V4Index >= 0)
            {
                string idx = a.V4Index.ToString();
                if (!Netsh("interface ipv4 set dnsservers " + idx + " static " + V4Servers[0] + " primary validate=no", errors, who + " IPv4 DNS")) return false;
                if (!Netsh("interface ipv4 add dnsservers " + idx + " " + V4Servers[1] + " index=2 validate=no", errors, who + " IPv4 DNS 2")) return false;
            }
            if (a.V6Index >= 0)
            {
                string idx = a.V6Index.ToString();
                if (!Netsh("interface ipv6 set dnsservers " + idx + " static " + V6Servers[0] + " primary validate=no", errors, who + " IPv6 DNS")) return false;
                if (!Netsh("interface ipv6 add dnsservers " + idx + " " + V6Servers[1] + " index=2 validate=no", errors, who + " IPv6 DNS 2")) return false;
            }
            try
            {
                foreach (string sv in V4Servers) WriteDohFlags(DohPath(a.Id, false, sv), 1);
                if (a.V6Index >= 0)
                    foreach (string sv in V6Servers) WriteDohFlags(DohPath(a.Id, true, sv), 1);
            }
            catch (Exception ex)
            {
                errors.Add(who + " DoH: " + ex.Message);
                return false;
            }
            return true;
        }

        static bool RegisterTemplates(Dictionary<string, string> global, bool recordExisting, List<string> errors)
        {
            int code;
            string shown = Core.RunTool("netsh.exe", "dns show encryption", out code);
            List<string> all = new List<string>(V4Servers);
            all.AddRange(V6Servers);
            foreach (string sv in all)
            {
                bool existed = ListHas(shown, sv);
                if (recordExisting) global["tpl." + sv] = existed ? "1" : "0";
                string tail = " server=" + sv + " dohtemplate=" + TemplateUrl + " autoupgrade=yes udpfallback=no";
                List<string> tmp = new List<string>();
                bool ok = Netsh("dns " + (existed ? "set" : "add") + " encryption" + tail, tmp, "Шаблон DoH " + sv);
                if (!ok) ok = Netsh("dns " + (existed ? "add" : "set") + " encryption" + tail, tmp, "Шаблон DoH " + sv);
                if (!ok) { errors.AddRange(tmp); return false; }
            }
            return true;
        }

        public static DnsResult Apply()
        {
            lock (Gate)
            {
                DnsResult res = new DnsResult();
                try
                {
                    int code;
                    Core.RunTool("netsh.exe", "dns show encryption", out code);
                    if (code != 0)
                    {
                        res.Errors.Add("Эта версия Windows не поддерживает DNS через HTTPS (нужна Windows 10 21H2 или новее / Windows 11). Настройки не изменены.");
                        return res;
                    }
                    List<DnsAdapter> adapters = FindAdapters();
                    Backup bk = Backup.Load();
                    if (adapters.Count == 0 && !bk.HasAdapters())
                    {
                        res.Errors.Add("Не найдено подходящих физических сетевых адаптеров (Ethernet/Wi-Fi со шлюзом). Настройки не изменены.");
                        return res;
                    }

                    bool newGlobal = !bk.Sections.ContainsKey(GlobalSection);
                    if (newGlobal)
                    {
                        Dictionary<string, string> g = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(DnsParams))
                        {
                            object v = k == null ? null : k.GetValue("EnableAutoDoh");
                            g["autoDoh"] = v is int ? ((int)v).ToString() : "absent";
                        }
                        bk.Sections[GlobalSection] = g;
                    }
                    // Backup is written before any change (templates are recorded inside RegisterTemplates).
                    List<string> terr = new List<string>();
                    Dictionary<string, string> glob = bk.Sections[GlobalSection];
                    if (newGlobal) bk.Save();
                    if (!RegisterTemplates(glob, newGlobal, terr))
                    {
                        res.Errors.AddRange(terr);
                        if (newGlobal) { bk.Save(); RestoreGlobal(bk, res.Errors); }
                        return res;
                    }
                    if (newGlobal) bk.Save();

                    int okCount = 0;
                    foreach (DnsAdapter a in adapters)
                    {
                        if (!bk.Sections.ContainsKey(a.Id))
                        {
                            bk.Sections[a.Id] = Snapshot(a);
                            bk.Save();
                        }
                        List<string> errs = new List<string>();
                        if (ApplyAdapter(a, errs))
                        {
                            okCount++;
                            res.Info.Add("DNS через HTTPS включён на «" + a.Name + "».");
                        }
                        else
                        {
                            res.Errors.AddRange(errs);
                            List<string> rerr = new List<string>();
                            if (RestoreAdapter(a.Id, bk.Sections[a.Id], rerr))
                            {
                                bk.Sections.Remove(a.Id);
                                bk.Save();
                                res.Errors.Add("Изменения на «" + a.Name + "» откатены.");
                            }
                            else res.Errors.AddRange(rerr);
                        }
                    }

                    if (okCount > 0)
                    {
                        try
                        {
                            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(DnsParams))
                                k.SetValue("EnableAutoDoh", 2, Microsoft.Win32.RegistryValueKind.DWord);
                        }
                        catch (Exception ex) { res.Errors.Add("EnableAutoDoh: " + ex.Message); }
                        Flush();
                        res.Ok = true;
                    }
                    else if (!bk.HasAdapters())
                    {
                        RestoreGlobal(bk, res.Errors);
                    }
                }
                catch (Exception ex)
                {
                    res.Errors.Add("Ошибка: " + ex.Message);
                }
                return res;
            }
        }

        // ---------- restore ----------

        static bool RestoreFamily(DnsAdapter a, Dictionary<string, string> s, bool v6, List<string> errors)
        {
            string fam = v6 ? "ipv6" : "ipv4";
            if (Get(s, v6 ? "v6" : "v4") != "1") return true; // protocol was not present before
            bool wasStatic = Get(s, v6 ? "v6static" : "v4static") == "1";
            List<string> list = ParseServers(Get(s, v6 ? "v6ns" : "v4ns"));
            int idx = a == null ? -1 : (v6 ? a.V6Index : a.V4Index);
            string i = idx.ToString();
            if (!wasStatic || list.Count == 0)
                return Netsh("interface " + fam + " set dnsservers " + i + " source=dhcp", errors, "Восстановление " + fam + " DNS");
            if (!Netsh("interface " + fam + " set dnsservers " + i + " static " + list[0] + " primary validate=no", errors, "Восстановление " + fam + " DNS")) return false;
            for (int n = 1; n < list.Count; n++)
                if (!Netsh("interface " + fam + " add dnsservers " + i + " " + list[n] + " index=" + (n + 1) + " validate=no", errors, "Восстановление " + fam + " DNS")) return false;
            return true;
        }

        static bool RestoreAdapter(string id, Dictionary<string, string> s, List<string> errors)
        {
            bool ok = true;
            try
            {
                if (!ValidGuid(id)) { errors.Add("Некорректный идентификатор адаптера в резервной копии."); return false; }
                DnsAdapter a = FindById(id);
                string name = Get(s, "name");
                for (int pass = 0; pass < 2; pass++)
                {
                    bool v6 = pass == 1;
                    if (Get(s, v6 ? "v6" : "v4") != "1") continue;
                    int idx = a == null ? -1 : (v6 ? a.V6Index : a.V4Index);
                    if (idx >= 0)
                    {
                        if (!RestoreFamily(a, s, v6, errors)) ok = false;
                    }
                    else
                    {
                        // adapter is absent: write the saved value straight into the registry
                        List<string> list = ParseServers(Get(s, v6 ? "v6ns" : "v4ns"));
                        string value = Get(s, v6 ? "v6static" : "v4static") == "1" ? string.Join(",", list.ToArray()) : "";
                        try { WriteNameServer(v6 ? Tcpip6 : Tcpip4, id, value); }
                        catch (Exception ex) { errors.Add("«" + name + "» реестр DNS: " + ex.Message); ok = false; }
                    }
                }
                try
                {
                    foreach (string sv in V4Servers) RestoreDohState(DohPath(id, false, sv), Get(s, "doh." + sv));
                    foreach (string sv in V6Servers) RestoreDohState(DohPath(id, true, sv), Get(s, "doh6." + sv));
                    CleanDohParents(id);
                }
                catch (Exception ex) { errors.Add("«" + name + "» ключи DoH: " + ex.Message); ok = false; }
            }
            catch (Exception ex)
            {
                errors.Add("Восстановление: " + ex.Message);
                ok = false;
            }
            return ok;
        }

        // EnableAutoDoh and the templates we added.
        static bool RestoreGlobal(Backup bk, List<string> errors)
        {
            Dictionary<string, string> g;
            if (!bk.Sections.TryGetValue(GlobalSection, out g)) return true;
            bool ok = true;
            try
            {
                string v = Get(g, "autoDoh");
                int n;
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(DnsParams))
                {
                    if (int.TryParse(v, out n)) k.SetValue("EnableAutoDoh", n, Microsoft.Win32.RegistryValueKind.DWord);
                    else if (v == "absent") k.DeleteValue("EnableAutoDoh", false);
                }
            }
            catch (Exception ex) { errors.Add("EnableAutoDoh: " + ex.Message); ok = false; }
            List<string> all = new List<string>(V4Servers);
            all.AddRange(V6Servers);
            foreach (string sv in all)
                if (Get(g, "tpl." + sv) == "0")
                    if (!Netsh("dns delete encryption server=" + sv, errors, "Удаление шаблона DoH " + sv)) ok = false;
            if (ok)
            {
                bk.Sections.Remove(GlobalSection);
                if (bk.Sections.Count == 0) { try { File.Delete(BackupPath()); } catch (Exception) { } }
                else bk.Save();
            }
            return ok;
        }

        public static DnsResult Restore()
        {
            lock (Gate)
            {
                DnsResult res = new DnsResult();
                try
                {
                    Backup bk = Backup.Load();
                    if (bk.Sections.Count == 0)
                    {
                        res.Ok = true;
                        res.Info.Add("Резервной копии DNS нет: восстанавливать нечего.");
                        return res;
                    }
                    bool all = true;
                    List<string> ids = new List<string>(bk.Sections.Keys);
                    foreach (string id in ids)
                    {
                        if (id.Equals(GlobalSection, StringComparison.OrdinalIgnoreCase)) continue;
                        List<string> errs = new List<string>();
                        string name = Get(bk.Sections[id], "name");
                        if (RestoreAdapter(id, bk.Sections[id], errs))
                        {
                            bk.Sections.Remove(id);
                            bk.Save();
                            res.Info.Add("DNS восстановлен на «" + name + "».");
                        }
                        else { all = false; res.Errors.AddRange(errs); }
                    }
                    if (all)
                    {
                        if (!RestoreGlobal(bk, res.Errors)) all = false;
                    }
                    Flush();
                    res.Ok = all;
                    if (!all) res.Errors.Add("Часть настроек не восстановлена, резервная копия сохранена: " + BackupPath());
                }
                catch (Exception ex)
                {
                    res.Errors.Add("Ошибка: " + ex.Message);
                }
                return res;
            }
        }

        // ---------- status ----------

        public static string StatusText()
        {
            try
            {
                bool on = false;
                try { on = Backup.Load().HasAdapters(); } catch (Exception) { }
                StringBuilder sb = new StringBuilder();
                sb.Append("Защищённый DNS (DoH): " + (on ? "включён" : "выключен"));
                List<DnsAdapter> found = FindAdapters();
                foreach (System.Net.NetworkInformation.NetworkInterface ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    bool match = false;
                    foreach (DnsAdapter a in found) if (string.Equals(a.Id, ni.Id, StringComparison.OrdinalIgnoreCase)) match = true;
                    if (!match) continue;
                    List<string> ips = new List<string>();
                    foreach (System.Net.IPAddress ip in ni.GetIPProperties().DnsAddresses) ips.Add(ip.ToString());
                    sb.Append("\nDNS «" + ni.Name + "»: " + (ips.Count > 0 ? string.Join(", ", ips.ToArray()) : "нет"));
                }
                return sb.ToString();
            }
            catch (Exception ex) { return "Защищённый DNS: не удалось определить (" + ex.Message + ")"; }
        }
    }

    // ---------- small JSON helpers over JavaScriptSerializer output ----------

    static class Json
    {
        public static object Parse(string text)
        {
            System.Web.Script.Serialization.JavaScriptSerializer js = new System.Web.Script.Serialization.JavaScriptSerializer();
            js.MaxJsonLength = 4 * 1024 * 1024;
            return js.DeserializeObject(text);
        }

        public static object Child(object o, string key)
        {
            Dictionary<string, object> d = o as Dictionary<string, object>;
            object v;
            if (d != null && d.TryGetValue(key, out v)) return v;
            return null;
        }

        public static object At(object o, int i)
        {
            System.Collections.IList l = o as System.Collections.IList;
            if (l != null && i >= 0 && i < l.Count) return l[i];
            return null;
        }

        public static int Count(object o)
        {
            System.Collections.IList l = o as System.Collections.IList;
            return l == null ? 0 : l.Count;
        }

        public static string Str(object o)
        {
            return o as string;
        }
    }

    // ---------- self-update from GitHub Releases (boymep/zapret) ----------

    class UpdateInfo
    {
        public string Version, Notes, ZipUrl, ShaUrl;
        public bool Newer;
    }

    static class Updater
    {
        const string ApiUrl = "https://api.github.com/repos/boymep/zapret/releases/latest";
        const string DownloadPrefix = "https://github.com/boymep/zapret/releases/download/";
        const long MaxZip = 150L * 1024 * 1024;
        const long MaxUnpacked = 800L * 1024 * 1024;

        static int[] ParseVersion(string v)
        {
            v = (v ?? "").Trim();
            if (v.StartsWith("v") || v.StartsWith("V")) v = v.Substring(1);
            string[] parts = v.Split('.');
            int[] r = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                int n;
                if (!int.TryParse(parts[i], out n)) n = 0;
                r[i] = n;
            }
            return r;
        }

        // Numeric per dot-segment, missing segments are 0.
        public static int Compare(string a, string b)
        {
            int[] x = ParseVersion(a), y = ParseVersion(b);
            int len = Math.Max(x.Length, y.Length);
            for (int i = 0; i < len; i++)
            {
                int p = i < x.Length ? x[i] : 0;
                int q = i < y.Length ? y[i] : 0;
                if (p != q) return p < q ? -1 : 1;
            }
            return 0;
        }

        public static bool IsNewer(string local, string remote)
        {
            if (!Regex.IsMatch(local ?? "", @"^[vV]?\d+(\.\d+)*$")) return true;
            return Compare(remote, local) > 0;
        }

        // Queries the latest release; throws on any problem.
        public static UpdateInfo Check()
        {
            Dictionary<string, string> h = new Dictionary<string, string>();
            h["User-Agent"] = "ZapretGUI";
            h["Accept"] = "application/vnd.github+json";
            string json = Encoding.UTF8.GetString(Core.HttpCall("GET", ApiUrl, 10000, 4 * 1024 * 1024, null, h));
            object root = Json.Parse(json);
            string tag = Json.Str(Json.Child(root, "tag_name"));
            if (string.IsNullOrEmpty(tag)) throw new Exception("В ответе GitHub нет tag_name");
            string ver = tag.StartsWith("v") || tag.StartsWith("V") ? tag.Substring(1) : tag;
            if (!Regex.IsMatch(ver, @"^\d+(\.\d+){0,5}$")) throw new Exception("Неожиданный тег релиза: " + tag);

            UpdateInfo info = new UpdateInfo();
            info.Version = ver;
            info.Notes = Json.Str(Json.Child(root, "body")) ?? "";
            string zipName = "zapret-" + ver + ".zip";
            object assets = Json.Child(root, "assets");
            for (int i = 0; i < Json.Count(assets); i++)
            {
                object a = Json.At(assets, i);
                string name = Json.Str(Json.Child(a, "name"));
                string url = Json.Str(Json.Child(a, "browser_download_url"));
                if (name == null || url == null || !url.StartsWith(DownloadPrefix, StringComparison.Ordinal)) continue;
                if (name == zipName) info.ZipUrl = url;
                else if (name == zipName + ".sha256") info.ShaUrl = url;
            }
            if (info.ZipUrl == null || info.ShaUrl == null) throw new Exception("В релизе " + tag + " нет архива или файла .sha256");
            info.Newer = IsNewer(Core.LocalVersion(), ver);
            return info;
        }

        static string Hex(byte[] b)
        {
            StringBuilder sb = new StringBuilder();
            foreach (byte x in b) sb.Append(x.ToString("x2"));
            return sb.ToString();
        }

        // Downloads, verifies and unpacks the release into the (new) directory dir. Returns the unpacked root.
        public static string Fetch(UpdateInfo info, string dir, Action<string> status)
        {
            status("Загрузка архива...");
            byte[] zip = Core.Download(info.ZipUrl, 60000, MaxZip);
            status("Проверка контрольной суммы...");
            string shaText = Encoding.UTF8.GetString(Core.Download(info.ShaUrl, 15000, 4096)).Trim();
            Match m = Regex.Match(shaText, @"^([0-9a-fA-F]{64})(\s|$)");
            if (!m.Success) throw new Exception("Некорректный файл .sha256");
            string actual;
            using (SHA256 sha = SHA256.Create()) actual = Hex(sha.ComputeHash(zip));
            if (!string.Equals(actual, m.Groups[1].Value, StringComparison.OrdinalIgnoreCase))
                throw new Exception("Контрольная сумма архива не совпала. Обновление отменено.");

            status("Распаковка...");
            Directory.CreateDirectory(dir);
            Extract(zip, dir);
            string root = dir;
            if (!File.Exists(Path.Combine(root, "ZapretGUI.exe")))
            {
                string[] subs = Directory.GetDirectories(dir);
                if (subs.Length == 1 && File.Exists(Path.Combine(subs[0], "ZapretGUI.exe"))) root = subs[0];
            }
            if (!File.Exists(Path.Combine(root, "ZapretGUI.exe")) || !(File.Exists(Path.Combine(root, "bin\\winws2.exe")) || File.Exists(Path.Combine(root, "bin\\winws.exe"))))
                throw new Exception("В архиве нет ZapretGUI.exe или bin\\winws2.exe");
            return root;
        }

        static void Extract(byte[] zip, string dir)
        {
            string full = Path.GetFullPath(dir);
            if (!full.EndsWith("\\")) full += "\\";
            long total = 0;
            int count = 0;
            byte[] buf = new byte[65536];
            using (ZipArchive za = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
            {
                foreach (ZipArchiveEntry e in za.Entries)
                {
                    string name = e.FullName.Replace('/', '\\');
                    if (name.Length == 0 || name.EndsWith("\\")) continue;
                    if (name.IndexOf(':') >= 0) throw new Exception("Недопустимый путь в архиве: " + e.FullName);
                    string dest = Path.GetFullPath(Path.Combine(full, name));
                    if (!dest.StartsWith(full, StringComparison.OrdinalIgnoreCase)) throw new Exception("Недопустимый путь в архиве: " + e.FullName);
                    if (++count > 5000) throw new Exception("Слишком много файлов в архиве");
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    using (Stream s = e.Open())
                    using (FileStream fs = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        int n;
                        while ((n = s.Read(buf, 0, buf.Length)) > 0)
                        {
                            total += n;
                            if (total > MaxUnpacked) throw new Exception("Архив слишком большой после распаковки");
                            fs.Write(buf, 0, n);
                        }
                    }
                }
            }
        }

        // User data that an update must never overwrite.
        static bool IsPreserved(string rel)
        {
            string r = rel.ToLowerInvariant();
            if (r == "zapretgui.ini") return true;
            if (r.StartsWith("lists\\") && r.EndsWith("-user.txt")) return true;
            if (r == "lists\\ipset-all.txt") return true;
            if (r.StartsWith("utils\\") && r.EndsWith(".enabled")) return true;
            if (r.StartsWith("utils\\test results\\")) return true;
            return false;
        }

        static bool SameContent(string a, string b)
        {
            FileInfo fa = new FileInfo(a), fb = new FileInfo(b);
            if (fa.Length != fb.Length) return false;
            byte[] x = File.ReadAllBytes(a), y = File.ReadAllBytes(b);
            for (int i = 0; i < x.Length; i++) if (x[i] != y[i]) return false;
            return true;
        }

        static void CopyFile(string from, string to)
        {
            try { File.Copy(from, to, true); }
            catch (Exception ex)
            {
                if (!(ex is IOException) && !(ex is UnauthorizedAccessException)) throw;
                // Locked (e.g. the running exe): move it aside, the leftover *.old is removed on the next start.
                string old = to + ".old";
                try { if (File.Exists(old)) File.Delete(old); } catch (Exception) { }
                File.Move(to, old);
                File.Copy(from, to, true);
            }
        }

        // Copies the unpacked release over dst. Returns the number of files written.
        public static int Apply(string src, string dst, Action<string> log)
        {
            string s = src.TrimEnd('\\') + "\\";
            int written = 0;
            foreach (string f in Directory.GetFiles(s, "*", SearchOption.AllDirectories))
            {
                string rel = f.Substring(s.Length);
                if (IsPreserved(rel)) continue;
                string target = Path.Combine(dst, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                if (File.Exists(target) && SameContent(f, target)) continue;
                CopyFile(f, target);
                written++;
            }
            // Strategies removed in the new release.
            foreach (string g in Directory.GetFiles(dst, "general*.bat"))
            {
                if (File.Exists(Path.Combine(s, Path.GetFileName(g)))) continue;
                try { File.Delete(g); log("Удалена устаревшая стратегия: " + Path.GetFileName(g)); } catch (Exception) { }
            }
            log("Обновлено файлов: " + written);
            return written;
        }

        // Removes leftovers of replaced files (*.old) from earlier updates.
        public static void CleanOld(string root)
        {
            try
            {
                foreach (string f in Directory.GetFiles(root, "*.old", SearchOption.AllDirectories))
                    try { File.Delete(f); } catch (Exception) { }
            }
            catch (Exception) { }
        }
    }

    class MainForm : Form
    {
        const string MutexName = "ZapretGUI_SingleInstance_Mutex";
        const string EventName = "ZapretGUI_ShowWindow_Event";
        const int MaxLogLength = 60000;

        readonly EventWaitHandle showEvent;
        readonly bool startInTray;
        bool allowVisible;
        bool exiting;
        bool trayHintShown;
        bool loading = true;
        bool stopRequested;

        // Проверка стратегии при автоподборе: название и аргументы curl. Успех = код выхода curl 0 (любой HTTP-код подходит).
        static readonly string[][] CheckTargets =
        {
            new string[] { "YouTube TLS1.2", "--tlsv1.2 --tls-max 1.2 https://www.youtube.com" },
            new string[] { "YouTube TLS1.3", "--tlsv1.3 --tls-max 1.3 https://www.youtube.com" },
            new string[] { "i.ytimg.com", "https://i.ytimg.com" },
            new string[] { "googlevideo", "https://redirector.googlevideo.com" },
            new string[] { "Discord", "https://discord.com" },
        };
        const string CurlBaseArgs = "-I -sS -o NUL --connect-timeout 2 -m 4 ";

        // winws and the auto-selection state are guarded by winwsLock.
        // selectGen is the cancellation token: Stop() bumps it, a worker with an old generation does nothing more.
        readonly object winwsLock = new object();
        bool selecting;
        const int ReadyWaitMs = 5000;

        // Output of one winws launch: readiness marker and the last lines (for crash diagnostics).
        sealed class WinwsOut
        {
            public readonly ManualResetEvent Ready = new ManualResetEvent(false);
            readonly Queue<string> tail = new Queue<string>();
            public void Add(string line)
            {
                lock (tail) { tail.Enqueue(line); while (tail.Count > 5) tail.Dequeue(); }
            }
            public string[] Tail() { lock (tail) { return tail.ToArray(); } }
        }

        // ---------- log file ----------

        static readonly object logFileLock = new object();
        static string logFilePath;

        // Rotates a log over 1 MB and writes the date header. Never throws.
        static void InitLogFile()
        {
            try
            {
                lock (logFileLock)
                {
                    logFilePath = Path.Combine(Core.Root, "ZapretGUI.log");
                    FileInfo fi = new FileInfo(logFilePath);
                    if (fi.Exists && fi.Length > 1024 * 1024)
                    {
                        string old = logFilePath + ".1";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(logFilePath, old);
                    }
                }
                WriteLogFile("==== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + ", версия " + Core.LocalVersion() + " ====");
            }
            catch (Exception) { }
        }

        static void WriteLogFile(string text)
        {
            try
            {
                lock (logFileLock)
                {
                    if (logFilePath == null) return;
                    File.AppendAllText(logFilePath, text + "\r\n", new UTF8Encoding(true));
                }
            }
            catch (Exception) { }
        }

        // Writes to the log file only (not shown in the window).
        static void LogFileOnly(string msg)
        {
            WriteLogFile("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg);
        }
        int selectGen;
        string selectText;      // status text while selecting
        bool selectFailed;      // no strategy passed the check; the best one is running

        Process winws;
        List<Strategy> strategies;
        Strategy current;       // strategy that is (or was last) running
        string lastGood;        // ini "strategy": the last strategy that passed the check

        Button toggleButton;
        Label statusLabel;
        Label strategyValue;
        CheckBox autostartCheck, autoEnableCheck, trayCheck;
        CheckBox secureDnsCheck;
        ToolTip dnsTip;
        bool secureDnsBusy;
        ToolStripMenuItem trayDnsItem;
        CheckBox tgCheck;
        Label tgHint;
        Color tgHintColor;
        const string TgHintNormal = "Telegram Desktop и Web через встроенный прокси и Cloudflare.";
        ToolStripMenuItem trayTgItem;
        readonly object tgProxyLock = new object();
        TgProxy tgProxy;            // built-in Telegram proxy while it runs
        volatile bool tgWant;       // ini tgProxy: the proxy should run while the program runs
        string tgSecret;            // 32 hex chars, ini tgSecret
        TextBox logBox;
        NotifyIcon tray;
        ContextMenuStrip trayMenu;
        ToolStripMenuItem trayToggleItem;
        Icon iconOn, iconOff, trayOn, trayOff;
        TabControl tabs;
        TabPage listsPage;
        ListsTab listsTab;
        ServiceTab serviceTab;
        TabPage mainPage, servicePage, settingsPage;
        Label statusDot;
        CheckBox updatesCheck;
        Label versionLabel, updateStatus;
        Button updateButton;
        bool updating;
        bool checkUpdates = true;
        readonly bool afterUpdate, resumeAfter;

        public MainForm(EventWaitHandle evt, bool tray, bool afterUpdate, bool resume)
        {
            showEvent = evt;
            startInTray = tray;
            allowVisible = !tray;
            this.afterUpdate = afterUpdate;
            resumeAfter = resume;
            InitLogFile();
            BuildUi();
            BuildTray();
            IntPtr h = Handle; // make sure the handle exists so logging works before the window is shown
            LoadState();
            listsTab.Init();
            StartShowListener();
            loading = false;
            UpdateUi();
            Log("Папка: " + Core.Root);
            CheckService();
            Dictionary<string, string> ini = Core.LoadIni();
            bool auto = GetBool(ini, "autoenable", false);
#if PREVIEW
            auto = false; resumeAfter = false;
#endif
            if (auto || resumeAfter)
                BeginInvoke(new MethodInvoker(delegate { Start(); }));
            serviceTab.StartupRefresh();
            // Остатки удалённых функций (VPN, внешний tg-ws-proxy): тихо, в фоне. Затем встроенный Telegram-прокси: старый внешний мог держать порт 1443.
#if PREVIEW
            ThreadPool.QueueUserWorkItem(delegate { try { Core.RemoveLegacyVpn(delegate(string s) { Log(s); }); } catch (Exception) { } });
#else
            string tgSec = TgSecret; // UI thread: may generate and save the secret
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { Core.RemoveLegacyVpn(delegate(string s) { Log(s); }); } catch (Exception) { }
                try { TgProxyStart(tgSec); } catch (Exception ex) { Log("Telegram-прокси: " + ex.Message); }
            });
#endif
#if !PREVIEW
            if (secureDnsCheck.Checked) SecureDnsRun(true, true);
#endif
            if (afterUpdate)
            {
                Log("Обновлено до версии " + Core.LocalVersion());
                Balloon("Обновлено до версии " + Core.LocalVersion());
            }
#if !PREVIEW
            StartupUpdateCheck();
#endif
        }

        // ---------- updates ----------

        void SetUpdating(bool on, string status)
        {
            updating = on;
            updateButton.Enabled = !on;
            updateStatus.ForeColor = Color.DimGray;
            updateStatus.Text = status;
        }

        void SetUpdateText(string text)
        {
            UiPost(delegate { updateStatus.Text = text; });
        }

        // Silent check at startup: balloon + status text only, never installs.
        void StartupUpdateCheck()
        {
            if (!checkUpdates) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    UpdateInfo info = Updater.Check();
                    if (!info.Newer) return;
                    UiPost(delegate
                    {
                        if (updating) return;
                        updateStatus.ForeColor = Color.FromArgb(185, 120, 0);
                        updateStatus.Text = "Доступна версия " + info.Version;
                        Balloon("Доступна новая версия: " + info.Version + " (установлена " + Core.LocalVersion() + ")");
                    });
                }
                catch (Exception) { }
            });
        }

        public void CheckForUpdates()
        {
            if (updating) return;
            SetUpdating(true, "Проверка обновлений...");
            ThreadPool.QueueUserWorkItem(delegate
            {
                UpdateInfo info = null;
                string err = null;
                try { info = Updater.Check(); }
                catch (Exception ex) { err = ex.Message; }
                UiPost(delegate { OnCheckDone(info, err); });
            });
        }

        void OnCheckDone(UpdateInfo info, string err)
        {
            if (err != null)
            {
                SetUpdating(false, "Не удалось проверить обновления");
                Log("Обновления: " + err);
                MessageBox.Show(this, "Не удалось проверить обновления:\n" + err, "Zapret GUI", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!info.Newer)
            {
                SetUpdating(false, "Установлена последняя версия");
                return;
            }
            string notes = (info.Notes ?? "").Trim();
            if (notes.Length > 800) notes = notes.Substring(0, 800) + "...";
            DialogResult r = MessageBox.Show(this,
                "Доступна версия " + info.Version + " (установлена " + Core.LocalVersion() + ").\n\n" + notes + "\n\nУстановить сейчас?",
                "Zapret GUI", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (r != DialogResult.Yes || !listsTab.ConfirmDiscard())
            {
                SetUpdating(false, "Доступна версия " + info.Version);
                return;
            }
            BeginInstall(info);
        }

        void BeginInstall(UpdateInfo info)
        {
            SetUpdating(true, "Загрузка...");
            Log("Обновление до версии " + info.Version + "...");
            ThreadPool.QueueUserWorkItem(delegate
            {
                string tmp = Path.Combine(Path.GetTempPath(), "zapret-upd-" + Path.GetRandomFileName());
                string err = null;
                bool wasOn = false;
                try
                {
                    string src = Updater.Fetch(info, tmp, delegate(string s) { SetUpdateText(s); Log(s); });
                    if (Core.ServiceState("zapret") != null)
                        throw new Exception("Установлена служба zapret. Удалите её на вкладке «Сервис» (расширенные настройки) и повторите обновление.");
                    SetUpdateText("Установка...");
                    UiInvoke(delegate { wasOn = IsActive; StopBypass(); });
                    Updater.Apply(src, Core.Root, delegate(string s) { Log(s); });
                }
                catch (Exception ex) { err = ex.Message; }
                finally { try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch (Exception) { } }
                UiPost(delegate { OnInstallDone(err, wasOn); });
            });
        }

        void OnInstallDone(string err, bool wasOn)
        {
            if (err == null)
            {
                try
                {
                    string exe = Path.Combine(Core.Root, "ZapretGUI.exe");
                    string args = "--wait-pid " + Process.GetCurrentProcess().Id + " --after-update" + (Visible ? "" : " --tray") + (wasOn ? " --resume" : "");
                    ProcessStartInfo psi = new ProcessStartInfo(exe, args);
                    psi.WorkingDirectory = Core.Root;
                    psi.UseShellExecute = false;
                    Process.Start(psi);
                    Log("Перезапуск после обновления...");
                    ExitApp();
                    return;
                }
                catch (Exception ex) { err = "Не удалось запустить новую версию: " + ex.Message; }
            }
            SetUpdating(false, "Ошибка обновления");
            Log("Обновление не выполнено: " + err);
            MessageBox.Show(this, "Обновление не выполнено:\n" + err, "Zapret GUI", MessageBoxButtons.OK, MessageBoxIcon.Error);
            if (wasOn && !IsActive) Start();
        }

#if PREVIEW
        public void PreviewTab(int i) { tabs.SelectedIndex = i; }
        public void PreviewSize(int w, int h) { ClientSize = new Size(w, h); }
#endif

        public bool CheckUpdatesEnabled
        {
            get { return checkUpdates; }
            set { checkUpdates = value; SaveState(); }
        }

        // ---------- API for the Lists / Service tabs ----------

        // Re-runs the auto-selection starting from the current strategy (fast path when it still passes).
        public void RestartIfRunning()
        {
            if (!IsActive) return;
            Log("Перезапуск обхода...");
            Strategy from = current;
            Stop(true);
            BeginSelect(from);
        }

        public void StopBypass()
        {
            if (IsActive) Stop(false);
        }

        // Bypass is on or a strategy is being selected.
        public bool IsActive
        {
            get { return IsRunning || selecting; }
        }

        public void Balloon(string text)
        {
            if (tray != null) tray.ShowBalloonTip(5000, "Zapret GUI", text, ToolTipIcon.Info);
        }

        public void UiInvoke(MethodInvoker action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired) Invoke(action); else action();
        }

        public void UiPost(MethodInvoker action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(action); } catch (Exception) { }
        }

        // ---------- Telegram through the built-in proxy (TgProxy -> Cloudflare Worker) ----------
        // Runs while the program runs (if enabled), independent of the bypass.

        string TgSecret
        {
            get
            {
                if (!Core.IsTgSecret(tgSecret)) { tgSecret = Core.NewTgSecret(); SaveState(); }
                return tgSecret;
            }
        }

        // UI thread: the check box in the main window and the tray item.
        void SetTgProxy(bool on)
        {
            tgWant = on;
            if (tgCheck.Checked != on) tgCheck.Checked = on;
            trayTgItem.Checked = on;
            UpdateTgHint();
            SaveState();
            string secret = TgSecret;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { if (on) TgProxyStart(secret); else TgProxyStop(); }
                catch (Exception ex) { Log("Telegram-прокси: " + ex.Message); }
            });
        }

        // Any thread. Starts the proxy on 127.0.0.1:1443; a busy port is logged, not thrown.
        void TgProxyStart(string secret)
        {
            lock (tgProxyLock)
            {
                if (!tgWant || exiting || tgProxy != null) return;
                List<string> workers = Core.TgWorkers(Core.LoadIni());
                string busy = null;
                // A few tries: right after an update the previous ZapretGUI.exe may still hold the port.
                for (int i = 0; i < 5; i++)
                {
                    if (i > 0) Thread.Sleep(1000);
                    if (!tgWant || exiting) return;
                    if (Core.TgProxyPortAnswers()) { busy = "порт " + Core.TgProxyPort + " уже занят другой программой"; continue; }
                    TgProxy p = new TgProxy(Core.HexBytes(secret), Core.TgProxyPort, workers, Log);
                    try { p.Start(); }
                    catch (SocketException ex)
                    {
                        p.Stop();
                        busy = ex.SocketErrorCode == SocketError.AddressAlreadyInUse || ex.SocketErrorCode == SocketError.AccessDenied
                            ? "порт " + Core.TgProxyPort + " уже занят другой программой" : ex.Message;
                        continue;
                    }
                    tgProxy = p;
                    Log("Telegram-прокси запущен: " + Core.TgProxyHost + ":" + Core.TgProxyPort + ", через " + string.Join(", ", workers.ToArray()) + ".");
                    TgWebStart(p);
                    return;
                }
                Log("Telegram-прокси не запущен: " + busy + ". Если у вас отдельно запущен TgWsProxy, закройте его и снова включите «Telegram-прокси».");
            }
        }

        // Under tgProxyLock. Browser part: the CONNECT proxy for Telegram Web and, if Windows has no proxy/PAC, our automatic PAC.
        void TgWebStart(TgProxy p)
        {
            try
            {
                Dictionary<string, string> ini = Core.LoadIni();
                int port = Core.TgWebPort(ini);
                try { p.StartWeb(port); }
                catch (SocketException ex)
                {
                    Log("Telegram Web: не удалось занять порт " + port + " (" + ex.Message + "), браузер не трогаю.");
                    return;
                }
                Log("Telegram Web: прокси для браузера запущен на " + Core.TgProxyHost + ":" + port + ".");
                Thread watch = new Thread(delegate() { TgWebPacWatch(p, port); });
                watch.IsBackground = true;
                watch.Start();
                string r = Core.TgWebPacEnable(Core.TgWebPacUrl(port));
                if (r == "foreign")
                {
                    Log("Telegram Web: в Windows уже настроен другой прокси, браузер не трогаю.");
                    return;
                }
                ini["tgWebPac"] = "1";
                try { Core.SaveIni(ini); } catch (Exception) { }
                Log(r == "set" ? "Telegram Web: в Windows включена автонастройка прокси (только для telegram.org, t.me)." : "Telegram Web: автонастройка прокси Windows уже была наша.");
            }
            catch (Exception ex) { Log("Telegram Web: " + ex.Message); }
        }

        // Other programs (VPN clients) may clear the Windows proxy settings while we run, so our PAC is put back.
        // A foreign proxy/PAC is still never touched. Ends when this proxy instance is stopped.
        void TgWebPacWatch(TgProxy p, int port)
        {
            DateTime lastLog = DateTime.MinValue;
            while (true)
            {
                Thread.Sleep(5000);
                lock (tgProxyLock)
                {
                    if (exiting || tgProxy != p) return;
                    try
                    {
                        if (Core.TgWebPacEnable(Core.TgWebPacUrl(port)) != "set") continue;
                        Dictionary<string, string> ini = Core.LoadIni();
                        if (!ini.ContainsKey("tgWebPac")) { ini["tgWebPac"] = "1"; Core.SaveIni(ini); }
                    }
                    catch (Exception) { continue; }
                }
                if ((DateTime.UtcNow - lastLog).TotalMinutes < 10) continue;
                lastLog = DateTime.UtcNow;
                Log("Telegram Web: другая программа убрала автонастройку прокси Windows, вернул её.");
            }
        }

        // Removes our PAC from Windows settings (a foreign one is never touched).
        void TgWebPacOff()
        {
            try
            {
                if (Core.TgWebPacDisable()) Log("Telegram Web: автонастройка прокси Windows убрана.");
                Dictionary<string, string> ini = Core.LoadIni();
                if (ini.Remove("tgWebPac")) Core.SaveIni(ini);
            }
            catch (Exception) { }
        }

        // Any thread. Closes the listener and every open connection.
        void TgProxyStop()
        {
            lock (tgProxyLock)
            {
                TgProxy p = tgProxy;
                tgProxy = null;
                TgWebPacOff();
                if (p == null) return;
                p.Stop();
                if (!exiting) Log("Telegram-прокси остановлен.");
            }
        }

        // Adds the proxy to Telegram Desktop via the tg:// link; without a tg:// handler the link goes to the clipboard.
        void ConnectTelegram()
        {
            if (!tgWant) SetTgProxy(true);
            string link = Core.TgProxyLink(TgSecret);
            try
            {
                Process.Start(link);
                Log("Ссылка прокси открыта в Telegram. Нажмите в Telegram «Подключить».");
            }
            catch (Exception ex)
            {
                try { Clipboard.SetText(link); }
                catch (Exception) { }
                Log("Не удалось открыть ссылку tg:// (" + ex.Message + "). Ссылка скопирована в буфер обмена.");
                MessageBox.Show(this, "Не удалось открыть Telegram по ссылке. Возможно, Telegram Desktop не установлен.\n\n" +
                    "Ссылка скопирована в буфер обмена. Вставьте её в любой чат Telegram и нажмите на неё:\n" + link,
                    "Zapret GUI", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        protected override void SetVisibleCore(bool value)
        {
            base.SetVisibleCore(allowVisible && value);
        }

        // ---------- UI ----------

        void BuildUi()
        {
            Text = "Zapret GUI";
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96f, 96f);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(660, Math.Min(780, Screen.PrimaryScreen.WorkingArea.Height - 60));
            MinimumSize = new Size(600, 640);
            Padding = new Padding(8);

            tabs = new TabControl();
            tabs.Dock = DockStyle.Fill;
            mainPage = new TabPage("Главная");
            mainPage.UseVisualStyleBackColor = true;
            mainPage.Padding = new Padding(12);
            settingsPage = new TabPage("Настройки");
            settingsPage.UseVisualStyleBackColor = true;
            settingsPage.Padding = new Padding(12);
            listsPage = new TabPage("Списки");
            listsPage.UseVisualStyleBackColor = true;
            servicePage = new TabPage("Сервис");
            servicePage.UseVisualStyleBackColor = true;
            tabs.TabPages.Add(mainPage);
            tabs.TabPages.Add(settingsPage);
            tabs.TabPages.Add(listsPage);
            tabs.TabPages.Add(servicePage);
            Controls.Add(tabs);
            // Leaving the Lists tab with unsaved edits asks first.
            tabs.Selecting += delegate(object s, TabControlCancelEventArgs e)
            {
                if (listsTab != null && tabs.SelectedTab == listsPage && e.TabPage != listsPage && !listsTab.ConfirmDiscard())
                    e.Cancel = true;
            };

            listsTab = new ListsTab(this);
            listsTab.Dock = DockStyle.Fill;
            listsPage.Controls.Add(listsTab);
            serviceTab = new ServiceTab(this);
            serviceTab.Dock = DockStyle.Fill;
            servicePage.Controls.Add(serviceTab);

            BuildMainPage();
            BuildSettingsPage();

            Resize += delegate
            {
                if (WindowState == FormWindowState.Minimized && !exiting) HideToTray();
            };
            FormClosing += OnFormClosing;
        }

        // ---- layout helpers (shared by Главная and Настройки): every setting is a card on one grid ----

        static readonly Color HintColor = Color.FromArgb(110, 115, 122);
        static readonly Color LineColor = Color.FromArgb(222, 226, 231);
        const int CardPad = 0;      // inner padding of a card (flat cards: none)
        const int Gap = 8;          // between consecutive cards and below headers
        const int SectionGap = 16;  // before a section header
        const int LineGap = 4;      // between lines inside a card
        const int TextInset = 4;    // GDI text starts this many px right of the control edge; labels are shifted back
        const int CheckIndent = 22; // hint text starts under the check box caption

        readonly List<Label> wrapLabels = new List<Label>();

        // Vertical stack of full-width rows; hint labels inside wrap to its width.
        TableLayoutPanel NewStack()
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.ColumnCount = 1;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            t.Margin = new Padding(0);
            t.SizeChanged += delegate { ApplyWrap(t); };
            return t;
        }

        void AddStack(TableLayoutPanel t, Control c, Padding margin)
        {
            c.Margin = margin;
            c.Dock = DockStyle.Fill;
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.Controls.Add(c, 0, t.RowStyles.Count - 1);
        }

        // Section title (Segoe UI Semibold 10pt) with a 1px separator underneath.
        void SectionHeader(TableLayoutPanel t, string text, int top)
        {
            Panel p = new Panel();
            p.Height = 26;
            Panel line = new Panel();
            line.Dock = DockStyle.Bottom;
            line.Height = 1;
            line.BackColor = LineColor;
            Label l = new Label();
            l.SetBounds(-4, 0, 204, 25); // -3: cancel the label text inset so the title aligns with the cards
            l.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            l.Text = text;
            l.Font = new Font("Segoe UI Semibold", 10f);
            l.TextAlign = ContentAlignment.BottomLeft;
            l.Padding = new Padding(0, 0, 0, 3);
            p.Controls.Add(l);
            p.Controls.Add(line);
            AddStack(t, p, new Padding(0, top, 0, Gap));
        }

        // Gray 8.5pt description; wraps to the card width (see ApplyWrap).
        Label Hint(string text, int indent)
        {
            Label l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.ForeColor = HintColor;
            l.Font = new Font("Segoe UI", 8.5f);
            l.Tag = indent;
            l.Margin = new Padding(Math.Max(0, indent - TextInset), LineGap, 0, 0);
            wrapLabels.Add(l);
            return l;
        }

        void ApplyWrap(TableLayoutPanel stack)
        {
            float scale;
            using (Graphics g = CreateGraphics()) scale = g.DpiX / 96f;
            foreach (Label l in wrapLabels)
            {
                if (!IsInside(l, stack)) continue;
                int w = stack.ClientSize.Width - (int)((2 * CardPad + (int)l.Tag) * scale) - 2;
                if (w < 100) w = 100;
                l.MaximumSize = new Size(w, 0);
            }
        }

        static bool IsInside(Control c, Control root)
        {
            while (c != null) { if (c == root) return true; c = c.Parent; }
            return false;
        }

        // One setting card: full width, flat (no background, no inner padding).
        TableLayoutPanel NewCard(TableLayoutPanel stack)
        {
            TableLayoutPanel card = new TableLayoutPanel();
            card.ColumnCount = 1;
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            card.AutoSize = true;
            card.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            card.Padding = new Padding(CardPad);
            AddStack(stack, card, new Padding(0, 0, 0, Gap));
            return card;
        }

        void CardRow(TableLayoutPanel card, Control c)
        {
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(c, 0, card.RowStyles.Count - 1);
        }

        // Card with a check box (title = check box text) and a gray hint aligned with the caption.
        TableLayoutPanel CheckCard(TableLayoutPanel stack, CheckBox c, string hint)
        {
            TableLayoutPanel card = NewCard(stack);
            c.Margin = new Padding(0);
            c.Anchor = AnchorStyles.Left;
            c.Font = new Font("Segoe UI Semibold", 9f);
            CardRow(card, c);
            CardRow(card, Hint(hint, CheckIndent));
            return card;
        }

        // Card with title, control and hint stacked vertically.
        void ValueCard(TableLayoutPanel stack, string title, Control c, string hint)
        {
            TableLayoutPanel card = NewCard(stack);
            Label t = new Label();
            t.Text = title;
            t.AutoSize = true;
            t.Font = new Font("Segoe UI Semibold", 9f);
            t.Margin = new Padding(0, 0, 0, LineGap);
            CardRow(card, t);
            card.Padding = new Padding(CardPad - TextInset, CardPad, CardPad, CardPad); // GDI text is inset by TextInset px: shift the card padding and the control by the same amount so all visible left edges match
            c.Margin = new Padding(TextInset, 0, 0, 0);
            if (c is ComboBox) c.Dock = DockStyle.Fill; else c.Anchor = AnchorStyles.Left;
            CardRow(card, c);
            CardRow(card, Hint(hint, 0));
        }

        void BuildMainPage()
        {
            TableLayoutPanel outer = new TableLayoutPanel();
            outer.Dock = DockStyle.Fill;
            outer.ColumnCount = 1;
            outer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            mainPage.Controls.Add(outer);

            // 1. update bar
            FlowLayoutPanel ur = new FlowLayoutPanel();
            ur.AutoSize = true;
            ur.WrapContents = false;
            ur.Anchor = AnchorStyles.Left;
            updateButton = new Button();
            updateButton.AutoSize = true;
            updateButton.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            updateButton.Text = "Проверить обновления";
            updateButton.Margin = new Padding(TextInset, 0, 0, 0);
            updateButton.Padding = new Padding(6, 0, 6, 0);
            updateButton.Click += delegate { CheckForUpdates(); };
            versionLabel = new Label();
            versionLabel.AutoSize = true;
            versionLabel.Margin = new Padding(12, 7, 0, 0);
            versionLabel.Text = "Версия " + Core.LocalVersion();
            updateStatus = new Label();
            updateStatus.AutoSize = true;
            updateStatus.ForeColor = Color.DimGray;
            updateStatus.Margin = new Padding(12, 7, 0, 0);
            ur.Controls.Add(updateButton);
            ur.Controls.Add(versionLabel);
            ur.Controls.Add(updateStatus);
ur.Margin = new Padding(0);            TableLayoutPanel top = NewStack();            top.AutoSize = true;            top.Dock = DockStyle.Fill;            SectionHeader(top, "Обновления", 0);            TableLayoutPanel ucard = NewCard(top);            ucard.Padding = new Padding(CardPad - TextInset, CardPad, CardPad, CardPad);            CardRow(ucard, ur);            outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));            outer.Controls.Add(top, 0, 0);

            // scrollable area with the cards (the log below stays visible)
            Panel scroll = new Panel();
            scroll.Dock = DockStyle.Fill;
            scroll.AutoScroll = true;
            scroll.Margin = new Padding(0);
            outer.RowStyles.Add(new RowStyle(SizeType.Absolute, 100));
            outer.Controls.Add(scroll, 0, 1);
            TableLayoutPanel t = NewStack();
            t.Dock = DockStyle.Top;
            t.AutoSize = true;
            scroll.Controls.Add(t);

            // 2. bypass
            SectionHeader(t, "Обход", SectionGap - Gap);
            // one line "Стратегия: ALT11", hint below
            TableLayoutPanel scard = NewCard(t);
            scard.Padding = new Padding(CardPad - TextInset, CardPad, CardPad, CardPad);
            FlowLayoutPanel srow = new FlowLayoutPanel();
            srow.AutoSize = true;
            srow.WrapContents = false;
            srow.Anchor = AnchorStyles.Left;
            srow.Margin = new Padding(0, 0, 0, LineGap);
            Label stitle = new Label();
            stitle.Text = "Стратегия:";
            stitle.AutoSize = true;
            stitle.Font = new Font("Segoe UI Semibold", 9f);
            stitle.Margin = new Padding(0);
            strategyValue = new Label();
            strategyValue.AutoSize = true;
            strategyValue.Margin = new Padding(0);
            srow.Controls.Add(stitle);
            srow.Controls.Add(strategyValue);
            CardRow(scard, srow);
            CardRow(scard, Hint("Подбирается сама при включении обхода: сначала последняя рабочая, затем остальные, пока YouTube и Discord не откроются.", 0));

            // 4. services
            SectionHeader(t, "Доступ к сервисам", SectionGap - Gap);
            secureDnsCheck = NewCheck("Защищённый DNS");
            secureDnsCheck.Click += delegate { SecureDnsRun(secureDnsCheck.Checked, false); };
            dnsTip = new ToolTip();
            dnsTip.AutoPopDelay = 30000;
            dnsTip.SetToolTip(secureDnsCheck, "Провайдер может подменять DNS-ответы (например, для youtube.com). Включает DNS через HTTPS 1.1.1.1 для всей Windows. При выключении прежние настройки DNS восстанавливаются.");
            CheckCard(t, secureDnsCheck, "Если YouTube не открывается с ошибкой DNS. Windows переключается на DNS через HTTPS (Cloudflare).");
            tgCheck = NewCheck("Telegram-прокси");
            tgCheck.Click += delegate { SetTgProxy(tgCheck.Checked); };
            // compact card: check box and the button on one line, a short hint below (keeps the log tall)
            TableLayoutPanel tgCard = NewCard(t);
            FlowLayoutPanel tgRow = new FlowLayoutPanel();
            tgRow.AutoSize = true;
            tgRow.WrapContents = false;
            tgRow.Anchor = AnchorStyles.Left;
            tgRow.Margin = new Padding(0);
            tgCheck.Margin = new Padding(0, 3, 0, 0);
            tgCheck.Font = new Font("Segoe UI Semibold", 9f);
            Button tgLink = new Button();
            tgLink.AutoSize = true;
            tgLink.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            tgLink.Text = "Подключить Telegram";
            tgLink.Padding = new Padding(6, 0, 6, 0);
            tgLink.Margin = new Padding(16, 0, 0, 0);
            tgLink.Click += delegate { ConnectTelegram(); };
            tgRow.Controls.Add(tgCheck);
            tgRow.Controls.Add(tgLink);
            CardRow(tgCard, tgRow);
            tgHint = Hint(TgHintNormal, CheckIndent);
            tgHintColor = tgHint.ForeColor;
            CardRow(tgCard, tgHint);

            // 4. log (stays visible), then the toggle button and the centered status line
            Panel head = new Panel();
            head.Height = 26;
            Panel line = new Panel();
            line.Dock = DockStyle.Bottom;
            line.Height = 1;
            line.BackColor = LineColor;
            Label hl = new Label();
            hl.SetBounds(-4, 0, 204, 25);
            hl.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            hl.Text = "Журнал";
            hl.Font = new Font("Segoe UI Semibold", 10f);
            hl.TextAlign = ContentAlignment.BottomLeft;
            hl.Padding = new Padding(0, 0, 0, 3);
            head.Controls.Add(hl);
            head.Controls.Add(line);
            head.Dock = DockStyle.Fill;
            head.Margin = new Padding(0, SectionGap - Gap, 0, Gap); // the last card already has a Gap margin below it
            outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            outer.Controls.Add(head, 0, 2);
            logBox = new TextBox();
            logBox.Multiline = true;
            logBox.ReadOnly = true;
            logBox.ScrollBars = ScrollBars.Vertical;
            logBox.Font = new Font("Consolas", 8.5f);
            logBox.BackColor = Color.White;
            logBox.BorderStyle = BorderStyle.FixedSingle;
            logBox.MaxLength = 0;
            logBox.Dock = DockStyle.Fill;
            logBox.Margin = new Padding(0);
            outer.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            outer.Controls.Add(logBox, 0, 3);

            toggleButton = new Button();
            toggleButton.Dock = DockStyle.Fill;
            toggleButton.Height = 52;
            toggleButton.Font = new Font("Segoe UI", 14f, FontStyle.Bold);
            toggleButton.FlatStyle = FlatStyle.Flat;
            toggleButton.FlatAppearance.BorderSize = 0;
            toggleButton.ForeColor = Color.White;
            toggleButton.Margin = new Padding(0, SectionGap, 0, Gap);
            toggleButton.Click += delegate { Toggle(); };
            outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            outer.Controls.Add(toggleButton, 0, 4);

            Panel statusRow = new Panel();
            statusRow.Height = 24;
            statusRow.Dock = DockStyle.Fill;
            statusRow.Margin = new Padding(0);
            statusDot = new Label();
            statusDot.AutoSize = true;
            statusDot.Text = "●";
            statusDot.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
            statusLabel = new Label();
            statusLabel.AutoSize = true;
            statusLabel.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
            statusLabel.ForeColor = Color.FromArgb(40, 44, 52);
            statusRow.Controls.Add(statusDot);
            statusRow.Controls.Add(statusLabel);
            // keep dot + text centered as a unit whenever either changes or the row is resized
            MethodInvoker center = delegate
            {
                int total = statusDot.Width + statusLabel.Width;
                int x = (statusRow.ClientSize.Width - total) / 2;
                if (x < 0) x = 0;
                int y = (statusRow.ClientSize.Height - statusLabel.Height) / 2;
                statusDot.Location = new Point(x, y);
                statusLabel.Location = new Point(x + statusDot.Width - 4, y);
            };
            statusLabel.SizeChanged += delegate { center(); };
            statusRow.SizeChanged += delegate { center(); };
            outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            outer.Controls.Add(statusRow, 0, 5);

            // cards area is exactly as tall as its content (scrolls only when short of space); the log takes the rest
            MethodInvoker fit = delegate
            {
                int below = head.Height + head.Margin.Vertical + 80 + toggleButton.Height + toggleButton.Margin.Vertical + statusRow.Height + statusRow.Margin.Vertical;
                int avail = outer.ClientSize.Height - top.Height - below;
                int h = Math.Max(60, Math.Min(t.Height, avail));
                if ((int)outer.RowStyles[1].Height != h) outer.RowStyles[1].Height = h;
                // scroll bar only when the cards do not fit; otherwise reset any offset left by focus scrolling
                bool need = t.Height > h;
                if (!need && scroll.AutoScrollPosition != Point.Empty) scroll.AutoScrollPosition = Point.Empty;
                if (scroll.AutoScroll != need) scroll.AutoScroll = need;
            };
            outer.SizeChanged += delegate { fit(); };
            outer.Layout += delegate { fit(); };
            t.SizeChanged += delegate { fit(); };
        }

        void BuildSettingsPage()
        {
            TableLayoutPanel t = NewStack();
            t.Dock = DockStyle.Top;
            t.AutoSize = true;
            settingsPage.Controls.Add(t);
            SectionHeader(t, "Запуск и поведение", 0);
            autostartCheck = NewCheck("Запускать вместе с Windows");
            autoEnableCheck = NewCheck("Включать обход при запуске");
            trayCheck = NewCheck("Сворачивать в трей при закрытии");
            trayCheck.Checked = true;
            updatesCheck = NewCheck("Проверять обновления при запуске");
            autostartCheck.Click += OnAutostartClick;
            autoEnableCheck.CheckedChanged += delegate { SaveState(); };
            trayCheck.CheckedChanged += delegate { SaveState(); };
            updatesCheck.Click += delegate
            {
                CheckUpdatesEnabled = updatesCheck.Checked;
                Log("Проверка обновлений при запуске: " + (updatesCheck.Checked ? "включена." : "выключена."));
            };
            CheckCard(t, autostartCheck, "Программа стартует при входе в Windows (через планировщик задач, с правами администратора).");
            CheckCard(t, autoEnableCheck, "Обход включается сам, как только программа запустилась.");
            CheckCard(t, trayCheck, "Кнопка закрытия окна прячет программу в область уведомлений, обход продолжает работать.");

SectionHeader(t, "Обновления", SectionGap - Gap);            CheckCard(t, updatesCheck, "При запуске программа тихо проверит наличие новой версии и покажет уведомление.");
        }

        CheckBox NewCheck(string text)
        {
            CheckBox c = new CheckBox();
            c.Text = text;
            c.AutoSize = true;
            c.Margin = new Padding(0, 4, 0, 0);
            return c;
        }

        void BuildTray()
        {
            iconOn = AppIcons.Make(true);
            iconOff = AppIcons.Make(false);
            trayOn = AppIcons.MakeSmall(true);
            trayOff = AppIcons.MakeSmall(false);
            Icon = iconOff;

            trayMenu = new ContextMenuStrip();
            ToolStripMenuItem show = new ToolStripMenuItem("Показать");
            show.Click += delegate { ShowWindow(); };
            trayToggleItem = new ToolStripMenuItem("Включить обход");
            trayToggleItem.Click += delegate { Toggle(); };
            ToolStripMenuItem exit = new ToolStripMenuItem("Выход");
            exit.Click += delegate { ExitApp(); };
            trayMenu.Items.Add(show);
            trayMenu.Items.Add(trayToggleItem);
            trayDnsItem = new ToolStripMenuItem("Защищённый DNS (DoH)");
            trayDnsItem.CheckOnClick = true;
            trayDnsItem.Click += delegate { secureDnsCheck.Checked = trayDnsItem.Checked; SecureDnsRun(trayDnsItem.Checked, false); };
            trayMenu.Items.Add(trayDnsItem);
            trayTgItem = new ToolStripMenuItem("Telegram-прокси");
            trayTgItem.CheckOnClick = true;
            trayTgItem.Click += delegate { SetTgProxy(trayTgItem.Checked); };
            trayMenu.Items.Add(trayTgItem);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(exit);

            tray = new NotifyIcon();
            tray.ContextMenuStrip = trayMenu;
            tray.Icon = trayOff;
            tray.Text = "Обход: выключен";
            tray.Visible = true;
            tray.DoubleClick += delegate { ShowWindow(); };
        }

        // ---------- window visibility ----------

        void StartShowListener()
        {
            Thread t = new Thread(delegate()
            {
                while (true)
                {
                    try
                    {
                        showEvent.WaitOne();
                        if (exiting) return;
                        BeginInvoke(new MethodInvoker(ShowWindow));
                    }
                    catch (Exception) { return; }
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        void ShowWindow()
        {
            allowVisible = true;
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
        }

        void HideToTray()
        {
            Hide();
            if (!trayHintShown)
            {
                trayHintShown = true;
                tray.ShowBalloonTip(3000, "Zapret GUI", "Программа работает в трее.", ToolTipIcon.Info);
            }
        }

        void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing && trayCheck.Checked)
            {
                e.Cancel = true;
                HideToTray();
            }
            else if (!exiting)
            {
                if (!listsTab.ConfirmDiscard()) { e.Cancel = true; return; }
                exiting = true;
                Cleanup();
            }
        }

        void ExitApp()
        {
            if (exiting) return;
            if (!listsTab.ConfirmDiscard()) return;
            exiting = true;
            Cleanup();
            Application.Exit();
        }

        void Cleanup()
        {
            SaveState();
            try { Stop(false); } catch (Exception) { }
            try { TgProxyStop(); } catch (Exception) { }
            try { showEvent.Set(); } catch (Exception) { }
            tray.Visible = false;
            tray.Dispose();
        }

        // ---------- state ----------

        static bool GetBool(Dictionary<string, string> d, string key, bool def)
        {
            string v;
            if (!d.TryGetValue(key, out v)) return def;
            return v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        // ---------- secure DNS (DoH via Cloudflare) ----------

        void SecureDnsRun(bool want, bool silent)
        {
            if (secureDnsBusy) return;
            secureDnsBusy = true;
            secureDnsCheck.Enabled = false;
            trayDnsItem.Enabled = false;
            Log(want ? "Защищённый DNS: включение..." : "Защищённый DNS: восстановление прежних настроек...");
            Thread th = new Thread((ThreadStart)delegate
            {
                DnsResult r;
                try { r = want ? SecureDns.Apply() : SecureDns.Restore(); }
                catch (Exception ex) { r = new DnsResult(); r.Errors.Add("Ошибка: " + ex.Message); }
                UiPost(delegate { SecureDnsDone(want, silent, r); });
            });
            th.IsBackground = true;
            th.Start();
        }

        void SecureDnsDone(bool want, bool silent, DnsResult r)
        {
            foreach (string s in r.Info) Log(s);
            foreach (string s in r.Errors) Log("[!] " + s);
            bool state;
            if (r.Ok) state = want;
            else if (want) state = silent; // silent startup failure: keep the setting and retry next launch
            else state = true;             // restore failed: backup is kept, setting stays on
            secureDnsCheck.Checked = state;
            trayDnsItem.Checked = state;
            secureDnsCheck.Enabled = true;
            trayDnsItem.Enabled = true;
            secureDnsBusy = false;
            SaveState();
            if (r.Errors.Count > 0)
            {
                string text = "Защищённый DNS: " + string.Join("\n", r.Errors.ToArray());
                if (silent) Balloon("Защищённый DNS: ошибка, подробности в журнале.");
                else MessageBox.Show(this, text, "Zapret GUI", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else if (!silent)
                Balloon(want ? "Защищённый DNS включён." : "Прежние настройки DNS восстановлены.");
            if (r.Ok) Log(want ? "Защищённый DNS включён." : "Прежние настройки DNS восстановлены.");
        }

        void LoadState()
        {
            Dictionary<string, string> ini = Core.LoadIni();
            strategies = Core.LoadStrategies();
            string saved;
            ini.TryGetValue("strategy", out saved);
            lastGood = string.IsNullOrEmpty(saved) ? null : saved;
            current = FindStrategy(lastGood);
            if (current == null && strategies.Count > 0) current = strategies[0];

            autoEnableCheck.Checked = GetBool(ini, "autoenable", false);
            trayCheck.Checked = GetBool(ini, "closeToTray", true);
            secureDnsCheck.Checked = GetBool(ini, "secureDns", false);
            trayDnsItem.Checked = secureDnsCheck.Checked;
            tgWant = GetBool(ini, "tgProxy", true);
            tgCheck.Checked = tgWant;
            trayTgItem.Checked = tgWant;
            string sec;
            if (ini.TryGetValue("tgSecret", out sec) && Core.IsTgSecret(sec)) tgSecret = sec;
            checkUpdates = GetBool(ini, "check_updates", true); // default on; replaces the old utils\check_updates.enabled flag
            updatesCheck.Checked = checkUpdates;
            try
            {
                string oldFlag = Path.Combine(Core.Root, "utils\\check_updates.enabled");
                if (File.Exists(oldFlag)) File.Delete(oldFlag);
            }
            catch (Exception) { }
            autostartCheck.Checked = QueryTask();

            if (strategies.Count == 0) Log("Нет файлов general*.bat в " + Core.Root);
        }

        void SaveState()
        {
            if (loading) return;
            try
            {
                Dictionary<string, string> d = Core.LoadIni();
                d.Remove("advanced");
                d["check_updates"] = checkUpdates ? "1" : "0";
                d["strategy"] = lastGood ?? "";
                d["autoenable"] = autoEnableCheck.Checked ? "1" : "0";
                d["closeToTray"] = trayCheck.Checked ? "1" : "0";
                d.Remove("gamefilter"); d.Remove("tgEnabled"); d.Remove("ytEnabled"); d.Remove("tgWebEnabled");
                d["tgProxy"] = tgWant ? "1" : "0";
                if (Core.IsTgSecret(tgSecret)) d["tgSecret"] = tgSecret;
                d["secureDns"] = secureDnsCheck.Checked ? "1" : "0";
                d["wasRunning"] = IsRunning ? "1" : "0";
                Core.SaveIni(d);
            }
            catch (Exception ex) { Log("Не удалось сохранить настройки: " + ex.Message); }
        }

        public bool IsRunning
        {
            get
            {
                Process p = winws;
                try { return p != null && !p.HasExited; }
                catch (Exception) { return false; }
            }
        }

        void UpdateUi()
        {
            bool on = IsRunning;
            bool sel = selecting;
            bool active = on || sel;
            toggleButton.Text = sel ? "ОТМЕНИТЬ" : (on ? "ВЫКЛЮЧИТЬ" : "ВКЛЮЧИТЬ");
            toggleButton.BackColor = active ? Color.FromArgb(198, 40, 40) : Color.FromArgb(46, 125, 50);
            string name = current != null ? current.Display : "";
            string status;
            if (sel) status = selectText ?? "Подбор стратегии…";
            else if (on) status = "Обход включён — стратегия " + name;
            else status = "Обход выключен";
            statusLabel.Text = status;
            statusDot.ForeColor = sel ? Color.FromArgb(205, 140, 0) : (on ? Color.FromArgb(46, 160, 70) : Color.FromArgb(150, 150, 150));
            strategyValue.Text = sel ? "подбирается…" : (current != null ? current.Display : "нет стратегий");
            Icon ic = on ? iconOn : iconOff;
            Icon = ic;
            tray.Icon = on ? trayOn : trayOff;
            string tip = sel ? status : (on ? "Обход: включён" : "Обход: выключен");
            if (tip.Length > 63) tip = tip.Substring(0, 63); // NotifyIcon.Text limit
            tray.Text = tip;
            trayToggleItem.Text = sel ? "Отменить подбор стратегии" : (on ? "Выключить обход" : "Включить обход");
            toggleButton.Enabled = true;
            UpdateTgHint();
        }

        // The ISP often blocks the Cloudflare Worker too, so without the bypass the Telegram proxy may have no connection.
        void UpdateTgHint()
        {
            bool warn = tgWant && !IsActive;
            tgHint.Text = warn ? "Включите обход: без него Telegram может не работать." : TgHintNormal;
            tgHint.ForeColor = warn ? Color.FromArgb(185, 120, 0) : tgHintColor;
        }

        Strategy FindStrategy(string fileName)
        {
            if (string.IsNullOrEmpty(fileName) || strategies == null) return null;
            foreach (Strategy s in strategies)
                if (string.Equals(s.FileName, fileName, StringComparison.OrdinalIgnoreCase)) return s;
            return null;
        }

        // ---------- events ----------

        void OnAutostartClick(object sender, EventArgs e)
        {
            bool want = autostartCheck.Checked;
            bool ok = want ? CreateTask() : DeleteTask();
            if (!ok) autostartCheck.Checked = QueryTask();
        }

        // Enabled: stop (or cancel the selection). Disabled: start the auto-selection.
        void Toggle()
        {
            if (IsActive) Stop(false); else Start();
        }

        // ---------- log ----------

        public void Log(string msg)
        {
            string line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg;
            WriteLogFile(line);
            line += "\r\n";
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new MethodInvoker(delegate { AppendLog(line); })); } catch (Exception) { }
            }
            else AppendLog(line);
        }

        void AppendLog(string line)
        {
            if (logBox.TextLength > MaxLogLength)
                logBox.Text = logBox.Text.Substring(logBox.TextLength - MaxLogLength / 2);
            logBox.AppendText(line);
        }

        // ---------- winws control ----------

        void CheckService()
        {
            try
            {
                int code;
                string o = Core.RunTool("sc.exe", "query zapret", out code);
                if (o.IndexOf("RUNNING", StringComparison.OrdinalIgnoreCase) >= 0)
                    Log("Предупреждение: служба zapret запущена. Удалите её на вкладке «Сервис», иначе возможен конфликт.");
            }
            catch (Exception) { }
        }

        void PrepareEnvironment()
        {
            try { Core.EnsureUserLists(); }
            catch (Exception ex) { Log("Не удалось создать пользовательские списки: " + ex.Message); }

            try
            {
                if (!Core.TimestampsEnabled())
                {
                    Core.EnableTimestamps();
                    Log("Включены TCP timestamps.");
                }
            }
            catch (Exception ex) { Log("netsh: " + ex.Message); }
        }

        void KillOthers()
        {
            Core.KillWinws(Log);
        }

        // Every "enable bypass" entry point ends up here.
        void Start()
        {
            BeginSelect(FindStrategy(lastGood));
        }

        // Starts the auto-selection on a worker thread: 'first' (or the first strategy) is tried first,
        // then all others in list order. A second call while selecting or running is ignored.
        void BeginSelect(Strategy first)
        {
            if (exiting || selecting || IsRunning) return;
            if (strategies.Count == 0)
            {
                MessageBox.Show(this, "Нет стратегий (general*.bat).", "Zapret GUI", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!File.Exists(Path.Combine(Core.BinDir, "winws2.exe")) && !File.Exists(Path.Combine(Core.BinDir, "winws.exe")))
            {
                Log("Файл не найден: " + Path.Combine(Core.BinDir, "winws2.exe"));
                MessageBox.Show(this, "Файл bin\\winws2.exe не найден.\nЗапускайте программу из папки zapret.", "Zapret GUI", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            List<Strategy> order = new List<Strategy>();
            if (first != null && strategies.Contains(first)) order.Add(first);
            foreach (Strategy s in strategies) if (!order.Contains(s)) order.Add(s);

            int gen;
            lock (winwsLock)
            {
                gen = ++selectGen;
                selecting = true;
                selectFailed = false;
                stopRequested = false;
            }
            selectText = "Подбор стратегии…";
            Log("Подбор стратегии: сначала " + order[0].Display + ".");
            UpdateUi();
            ThreadPool.QueueUserWorkItem(delegate { SelectWorker(gen, order); });
        }

        bool SelectAlive(int gen)
        {
            lock (winwsLock) { return !exiting && gen == selectGen; }
        }

        // Worker thread. Touches winws only under winwsLock and only while its generation is current.
        void SelectWorker(int gen, List<Strategy> order)
        {
            try
            {
                PrepareEnvironment();
                lock (winwsLock)
                {
                    if (exiting || gen != selectGen) return;
                    KillOthers();
                }
                string curl = Path.Combine(Environment.GetEnvironmentVariable("SystemRoot") ?? "C:\\Windows", "System32\\curl.exe");
                bool canCheck = File.Exists(curl);
                if (!canCheck) Log("curl.exe не найден (" + curl + "): проверка стратегий пропущена.");

                Strategy best = null;
                int bestScore = -1;
                for (int i = 0; i < order.Count; i++)
                {
                    if (!SelectAlive(gen)) return;
                    Strategy s = order[i];
                    string text = "Подбор стратегии… (" + (i + 1) + "/" + order.Count + ": " + s.Display + ")";
                    UiPost(delegate { if (selecting && gen == selectGen) { selectText = text; UpdateUi(); } });

                    WinwsOut wo = new WinwsOut();
                    Process p = LaunchWinws(gen, s, wo);
                    if (p == null) continue;
                    if (!WaitReady(gen, p, wo))
                    {
                        if (!SelectAlive(gen)) return;
                        Log("Стратегия " + s.Display + ": winws2.exe сразу завершился.");
                        LogTail(wo);
                        DropCandidate(p);
                        continue;
                    }
                    if (!canCheck)
                    {
                        FinishSelect(gen, s, "Стратегия: " + s.Display + " (без проверки: нет curl.exe)", false, false);
                        return;
                    }
                    List<string> failed;
                    int passed = RunChecks(curl, out failed);
                    if (!SelectAlive(gen)) return; // Stop() already killed the candidate
                    // Every check failed on name resolution: the network/DNS is still settling (e.g. a VPN was just
                    // turned off or secure DNS was just applied), not the strategy's fault. Wait and re-check it once.
                    if (passed == 0 && failed.Count > 0 && failed.TrueForAll(f => f.Contains("curl 6") || f.Contains("Resolving timed out")) && !p.HasExited)
                    {
                        Log("Стратегия " + s.Display + ": сайты не находятся по DNS, сеть ещё не готова. Повтор через 2 с.");
                        Thread.Sleep(2000);
                        if (!SelectAlive(gen)) return;
                        passed = RunChecks(curl, out failed);
                        if (!SelectAlive(gen)) return;
                    }
                    if (passed == CheckTargets.Length && !p.HasExited)
                    {
                        FinishSelect(gen, s, "Стратегия: " + s.Display + " (проверка пройдена)", false, true);
                        return;
                    }
                    Log("Стратегия " + s.Display + ": проверка не пройдена (" + passed + " из " + CheckTargets.Length + "): " +
                        (failed.Count > 0 ? string.Join("; ", failed.ToArray()) : "winws2.exe завершился"));
                    if (p.HasExited) LogTail(wo);
                    if (passed > bestScore) { bestScore = passed; best = s; }
                    DropCandidate(p);
                }

                if (!SelectAlive(gen)) return;
                if (best != null)
                {
                    WinwsOut wo = new WinwsOut();
                    Process p = LaunchWinws(gen, best, wo);
                    if (p != null && WaitReady(gen, p, wo))
                    {
                        FinishSelect(gen, best, "[!] Ни одна стратегия не прошла проверку. Запущена " + best.Display +
                            " (пройдено " + bestScore + " из " + CheckTargets.Length + " проверок).", true, false);
                        return;
                    }
                    if (p != null) { if (SelectAlive(gen)) LogTail(wo); DropCandidate(p); }
                }
                FinishSelect(gen, null, "[!] Не удалось запустить ни одну стратегию.", true, false);
            }
            catch (Exception ex)
            {
                Log("Ошибка подбора стратегии: " + ex.Message);
                lock (winwsLock) { if (gen != selectGen) return; }
                FinishSelect(gen, null, null, true, false);
            }
        }

        // Waits (up to ReadyWaitMs) until winws prints "capture is started". Returns false if the process
        // exited or the selection was cancelled; true if it is ready or the wait timed out.
        bool WaitReady(int gen, Process p, WinwsOut wo)
        {
            DateTime end = DateTime.UtcNow.AddMilliseconds(ReadyWaitMs);
            while (true)
            {
                if (wo.Ready.WaitOne(100)) break;
                if (!SelectAlive(gen)) return false;
                if (p.HasExited) return false;
                if (DateTime.UtcNow >= end)
                {
                    Log("winws2.exe не сообщил о готовности за " + (ReadyWaitMs / 1000) + " с, проверка запускается всё равно.");
                    break;
                }
            }
            return !p.HasExited;
        }

        // Appends the last output lines of a crashed candidate to the UI log.
        void LogTail(WinwsOut wo)
        {
            try { foreach (string l in wo.Tail()) Log("  winws2: " + l); } catch (Exception) { }
        }

        // Starts winws with the strategy and makes it the current process. Returns null if parsing/starting failed
        // or the selection was cancelled. Never shows UI.
        Process LaunchWinws(int gen, Strategy s, WinwsOut wo)
        {
            string problem, exeName;
            string args = Core.ParseBat(Path.Combine(Core.Root, s.FileName), out problem, out exeName);
            if (args == null || problem != null)
            {
                Log("Ошибка разбора " + s.FileName + ": " + problem);
                return null;
            }
            string exe = Path.Combine(Core.BinDir, exeName);
            if (!File.Exists(exe))
            {
                Log("Не найден файл " + exe + ". Обновите zapret до версии 2.x целиком.");
                return null;
            }
            if (exeName.Equals("winws2.exe", StringComparison.OrdinalIgnoreCase) && !Directory.Exists(Core.LuaDir))
            {
                Log("Не найдена папка lua (" + Core.LuaDir + "). Обновите zapret до версии 2.x целиком.");
                return null;
            }
            ProcessStartInfo psi = new ProcessStartInfo(exe, args);
            psi.WorkingDirectory = Core.BinDir;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;

            Process p = new Process();
            p.StartInfo = psi;
            p.EnableRaisingEvents = true;
            DataReceivedEventHandler onLine = delegate(object o, DataReceivedEventArgs e)
            {
                if (string.IsNullOrEmpty(e.Data)) return;
                wo.Add(e.Data);
                if (e.Data.IndexOf("capture is started", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    try { wo.Ready.Set(); } catch (Exception) { }
                }
                // While selecting, candidate output goes to the log file only.
                if (selecting) LogFileOnly(e.Data); else Log(e.Data);
            };
            p.OutputDataReceived += onLine;
            p.ErrorDataReceived += onLine;
            p.Exited += OnWinwsExited;
            lock (winwsLock)
            {
                if (exiting || gen != selectGen) return null;
                try
                {
                    p.Start();
                    stopRequested = false;
                    winws = p;
                }
                catch (Exception ex)
                {
                    Log("Ошибка запуска " + s.Display + ": " + ex.Message);
                    return null;
                }
            }
            try { p.BeginOutputReadLine(); p.BeginErrorReadLine(); } catch (Exception) { }
            Log("Проверка стратегии " + s.Display + " (PID " + p.Id + ")");
            return p;
        }

        // Stops a failed candidate. It is detached from 'winws' first, so the watchdog ignores its exit.
        void DropCandidate(Process p)
        {
            lock (winwsLock) { if (winws == p) winws = null; }
            try { if (!p.HasExited) { p.Kill(); p.WaitForExit(3000); } }
            catch (Exception) { }
        }

        // Ends the selection on the UI thread (if it was not cancelled meanwhile). s == null: nothing is running.
        void FinishSelect(int gen, Strategy s, string message, bool failed, bool verified)
        {
            UiPost(delegate
            {
                lock (winwsLock)
                {
                    if (gen != selectGen || !selecting) return;
                    selecting = false;
                }
                selectText = null;
                if (s != null)
                {
                    current = s;
                    selectFailed = failed;
                    if (verified) lastGood = s.FileName;
                }
                if (message != null) Log(message);
                if (s == null && failed) Balloon("Не удалось включить обход, подробности в журнале.");
                if (s != null && !IsRunning)
                {
                    // winws died after the check, while the watchdog was muted by 'selecting'
                    lock (winwsLock) { winws = null; }
                    Log("winws2.exe завершился.");
                    Balloon("winws2.exe завершился, обход выключен.");
                }
                SaveState();
                UpdateUi();
            });
        }

        // Runs all CheckTargets in parallel; returns how many succeeded, 'failed' gets "name — curl N: error" for the rest.
        static int RunChecks(string curl, out List<string> failed)
        {
            int n = CheckTargets.Length;
            string[] err = new string[n];
            Thread[] threads = new Thread[n];
            for (int i = 0; i < n; i++)
            {
                int k = i;
                threads[i] = new Thread(delegate()
                {
                    string e = CurlCheck(curl, CheckTargets[k][1]);
                    // YouTube WS (lua wssize_first_retry) resets the first connection on purpose and expects
                    // the client to reconnect, as browsers do. Retry once on a reset (curl 35/56), not on timeouts.
                    if (e != null && (e.StartsWith("curl 35") || e.StartsWith("curl 56")))
                    {
                        Thread.Sleep(300);
                        e = CurlCheck(curl, CheckTargets[k][1]);
                    }
                    err[k] = e;
                });
                threads[i].IsBackground = true;
                threads[i].Start();
            }
            foreach (Thread t in threads) t.Join();
            failed = new List<string>();
            int passed = 0;
            for (int i = 0; i < n; i++) { if (err[i] == null) passed++; else failed.Add(CheckTargets[i][0] + " — " + err[i]); }
            return passed;
        }

        // Returns null on success, otherwise "curl N: first stderr line".
        static string CurlCheck(string curl, string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(curl, CurlBaseArgs + args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardError = true;
                using (Process p = new Process())
                {
                    p.StartInfo = psi;
                    string firstErr = null;
                    p.ErrorDataReceived += delegate(object o, DataReceivedEventArgs e)
                    {
                        if (!string.IsNullOrEmpty(e.Data) && firstErr == null) firstErr = e.Data.Trim();
                    };
                    p.Start();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(8000))
                    {
                        try { p.Kill(); } catch (Exception) { }
                        return "curl не завершился за 8 с";
                    }
                    p.WaitForExit(); // flush the redirected stderr
                    if (p.ExitCode == 0) return null;
                    string msg = firstErr ?? "";
                    Match m = Regex.Match(msg, @"^curl: \(\d+\)\s*"); // "curl: (35) text" -> "text"
                    if (m.Success) msg = msg.Substring(m.Length);
                    return "curl " + p.ExitCode + (msg.Length > 0 ? ": " + msg : "");
                }
            }
            catch (Exception ex) { return "ошибка запуска curl: " + ex.Message; }
        }

        // Stops winws and cancels a running selection. UI thread only.
        void Stop(bool quiet)
        {
            Process p;
            bool wasSelecting;
            lock (winwsLock)
            {
                wasSelecting = selecting;
                selecting = false;
                selectGen++;        // cancels the worker
                stopRequested = true;
                p = winws;
                winws = null;
            }
            selectText = null;
            try
            {
                if (p != null && !p.HasExited)
                {
                    p.Kill();
                    p.WaitForExit(3000);
                    if (!quiet && !wasSelecting) Log("Обход выключен.");
                }
            }
            catch (Exception ex) { Log("Ошибка остановки: " + ex.Message); }
            if (wasSelecting && !quiet) Log("Подбор стратегии отменён, обход выключен.");
            selectFailed = false;
            if (!exiting)
            {
                SaveState();
                UpdateUi();
            }
        }

        // Watchdog: called on a thread-pool thread when winws exits. Muted during selection (the worker handles it).
        void OnWinwsExited(object sender, EventArgs e)
        {
            Process p = sender as Process;
            if (exiting || p == null) return;
            lock (winwsLock) { if (stopRequested || selecting || p != winws) return; }
            int code = -1;
            try { code = p.ExitCode; } catch (Exception) { }
            try
            {
                BeginInvoke(new MethodInvoker(delegate
                {
                    lock (winwsLock)
                    {
                        if (p != winws || selecting) return;
                        winws = null;
                    }
                    Log("winws2.exe завершился (код " + code + ")");
                    SaveState();
                    UpdateUi();
                    tray.ShowBalloonTip(5000, "Zapret GUI", "winws2.exe завершился (код " + code + ")", ToolTipIcon.Warning);
                }));
            }
            catch (Exception) { }
        }

        // ---------- autostart (Task Scheduler) ----------

        bool QueryTask()
        {
            try
            {
                int code;
                Core.RunTool("schtasks.exe", "/Query /TN " + Core.TaskName, out code);
                return code == 0;
            }
            catch (Exception) { return false; }
        }

        bool CreateTask()
        {
            string tmp = null;
            try
            {
                // Random name in a directory only SYSTEM/Administrators can write: nobody can swap the XML before schtasks reads it.
                tmp = Path.Combine(Core.SecureDataDir(), Path.GetRandomFileName() + ".xml");
                string user = SecurityElement.Escape(WindowsIdentity.GetCurrent().Name);
                string exe = SecurityElement.Escape(Application.ExecutablePath);
                string dir = SecurityElement.Escape(Core.Root);
                string xml =
"<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
"<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
"  <RegistrationInfo><Description>Zapret GUI</Description></RegistrationInfo>\r\n" +
"  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + user + "</UserId><Delay>PT10S</Delay></LogonTrigger></Triggers>\r\n" +
"  <Principals><Principal id=\"Author\"><UserId>" + user + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
"  <Settings>\r\n" +
"    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
"    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
"    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
"    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
"    <StartWhenAvailable>true</StartWhenAvailable>\r\n" +
"    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
"    <Enabled>true</Enabled>\r\n" +
"  </Settings>\r\n" +
"  <Actions Context=\"Author\"><Exec><Command>" + exe + "</Command><Arguments>--tray</Arguments><WorkingDirectory>" + dir + "</WorkingDirectory></Exec></Actions>\r\n" +
"</Task>\r\n";
                using (FileStream fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] pre = Encoding.Unicode.GetPreamble();
                    byte[] data = Encoding.Unicode.GetBytes(xml);
                    fs.Write(pre, 0, pre.Length);
                    fs.Write(data, 0, data.Length);
                }
                int code;
                string o = Core.RunTool("schtasks.exe", "/Create /TN " + Core.TaskName + " /XML \"" + tmp + "\" /F", out code);
                if (code != 0) { Log("schtasks /Create: " + o); return false; }
                Log("Автозапуск включён (задача " + Core.TaskName + ").");
                return true;
            }
            catch (Exception ex) { Log("Ошибка создания автозапуска: " + ex.Message); return false; }
            finally { try { if (tmp != null) File.Delete(tmp); } catch (Exception) { } }
        }

        bool DeleteTask()
        {
            return Core.DeleteTask(Log);
        }
    }

    // One entry of the "Списки" tab.
    class ListEntry
    {
        public string File, Title, Description;
        public bool Editable;
        public ListEntry(string file, string title, string description, bool editable)
        {
            File = file; Title = title; Description = description; Editable = editable;
        }
        public override string ToString() { return Title; }
    }

    class ListsTab : UserControl
    {
        const int MaxShownLines = 5000;

        class LoadResult
        {
            public string Text = "";
            public int Total;
            public bool Truncated;
            public bool Missing;
            public string Error;
        }

        readonly MainForm main;
        ListBox listBox;
        Label titleLabel, descLabel, countLabel;
        TextBox editor;
        Button saveBtn, saveRestartBtn, notepadBtn;
        ListEntry shown;
        int shownIndex = -1;
        int loadToken;
        bool loading;
        bool suppressSelect;
        bool dirty;
        int lastTotal;
        bool lastTruncated;

        public bool Dirty { get { return dirty; } }

        public ListsTab(MainForm owner)
        {
            main = owner;
            Padding = new Padding(8);

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.ColumnCount = 2;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38f));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62f));
            root.RowCount = 1;
            Controls.Add(root);

            listBox = new ListBox();
            listBox.Dock = DockStyle.Fill;
            listBox.IntegralHeight = false;
            listBox.HorizontalScrollbar = true;
            listBox.DrawMode = DrawMode.OwnerDrawFixed;
            listBox.ItemHeight = 20;
            listBox.DrawItem += DrawListItem;
            listBox.Margin = new Padding(0, 0, 8, 0);
            listBox.Items.Add(new ListEntry("list-general-user.txt", "Мои сайты",
                "Домены для обхода, по одному в строке.", true));
            listBox.Items.Add(new ListEntry("list-exclude-user.txt", "Исключённые сайты",
                "Домены, которые обход не затрагивает.", true));
            listBox.Items.Add(new ListEntry("ipset-exclude-user.txt", "Исключённые IP / подсети",
                "IP-адреса и подсети вне обхода, например серверы игр.", true));
            listBox.Items.Add(new ListEntry("list-general.txt", "Общий список сайтов",
                "Основной список доменов из zapret.", false));
            listBox.Items.Add(new ListEntry("list-google.txt", "Список Google",
                "Домены Google и YouTube из zapret.", false));
            listBox.Items.Add(new ListEntry("list-exclude.txt", "Встроенные исключения",
                "Домены вне обхода, из zapret.", false));
            listBox.Items.Add(new ListEntry("ipset-exclude.txt", "Встроенные IP-исключения",
                "IP-подсети вне обхода, из zapret.", false));
            listBox.Items.Add(new ListEntry("ipset-all.txt", "IPSet (все адреса)",
                "IP-подсети для обхода. Режим задаётся на вкладке «Сервис».", false));
            listBox.SelectedIndexChanged += OnSelect;
            root.Controls.Add(listBox, 0, 0);

            TableLayoutPanel right = new TableLayoutPanel();
            right.Dock = DockStyle.Fill;
            right.ColumnCount = 1;
            right.RowCount = 5;
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.Absolute, 68f));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(right, 1, 0);

            titleLabel = new Label();
            titleLabel.AutoSize = true;
            titleLabel.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
            titleLabel.Margin = new Padding(3, 0, 3, 4);
            right.Controls.Add(titleLabel, 0, 0);

            descLabel = new Label();
            descLabel.Dock = DockStyle.Fill;
            descLabel.AutoSize = false;
            descLabel.Margin = new Padding(3, 0, 3, 0);
            right.Controls.Add(descLabel, 0, 1);

            countLabel = new Label();
            countLabel.AutoSize = true;
            countLabel.ForeColor = Color.DimGray;
            countLabel.Margin = new Padding(3, 0, 3, 4);
            right.Controls.Add(countLabel, 0, 2);

            editor = new TextBox();
            editor.Multiline = true;
            editor.ScrollBars = ScrollBars.Both;
            editor.WordWrap = false;
            editor.AcceptsReturn = true;
            editor.Font = new Font("Consolas", 10f);
            editor.Dock = DockStyle.Fill;
            editor.MaxLength = int.MaxValue;
            editor.TextChanged += OnEditorChanged;
            right.Controls.Add(editor, 0, 3);

            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.AutoSize = true;
            buttons.Dock = DockStyle.Fill;
            buttons.Margin = new Padding(0, 6, 0, 0);
            saveBtn = MakeButton("Сохранить");
            saveBtn.Click += delegate { Save(); };
            saveRestartBtn = MakeButton("Сохранить и перезапустить обход");
            saveRestartBtn.Click += delegate
            {
                if (Save()) { if (main.IsActive) main.RestartIfRunning(); else main.Log("Обход выключен, перезапуск не требуется."); }
            };
            notepadBtn = MakeButton("Открыть в Блокноте");
            notepadBtn.Click += delegate
            {
                if (shown == null) return;
                try { Core.OpenShell("notepad.exe", "\"" + Path.Combine(Core.ListsDir, shown.File) + "\""); }
                catch (Exception ex) { main.Log("Не удалось открыть Блокнот: " + ex.Message); }
            };
            buttons.Controls.Add(saveBtn);
            buttons.Controls.Add(saveRestartBtn);
            buttons.Controls.Add(notepadBtn);
            right.Controls.Add(buttons, 0, 4);

        }

        // Called once the main window has a handle (loading posts results back to the UI thread).
        public void Init()
        {
            try { Core.EnsureUserLists(); } catch (Exception) { }
            listBox.SelectedIndex = 0;
        }

        // Read-only files are drawn in gray.
        void DrawListItem(object sender, DrawItemEventArgs e)
        {
            e.DrawBackground();
            if (e.Index < 0) return;
            ListEntry it = (ListEntry)listBox.Items[e.Index];
            bool sel = (e.State & DrawItemState.Selected) != 0;
            Color c = sel ? SystemColors.HighlightText : (it.Editable ? listBox.ForeColor : Color.Gray);
            TextRenderer.DrawText(e.Graphics, it.Title, listBox.Font, e.Bounds, c, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            e.DrawFocusRectangle();
        }

        static Button MakeButton(string text)
        {
            Button b = new Button();
            b.Text = text;
            b.AutoSize = true;
            b.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            b.Padding = new Padding(6, 2, 6, 2);
            return b;
        }

        // Returns false if the user cancelled; true if it is fine to leave the current file.
        public bool ConfirmDiscard()
        {
            if (!dirty || shown == null) return true;
            DialogResult r = MessageBox.Show(this, "Сохранить изменения в «" + shown.Title + "»?", "Zapret GUI",
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel) return false;
            if (r == DialogResult.Yes) return Save();
            dirty = false;
            return true;
        }

        void OnSelect(object sender, EventArgs e)
        {
            if (suppressSelect) return;
            if (listBox.SelectedIndex < 0) return;
            if (dirty && !ConfirmDiscard())
            {
                suppressSelect = true;
                listBox.SelectedIndex = shownIndex;
                suppressSelect = false;
                return;
            }
            shownIndex = listBox.SelectedIndex;
            LoadEntry((ListEntry)listBox.SelectedItem);
        }

        void OnEditorChanged(object sender, EventArgs e)
        {
            if (loading || shown == null || !shown.Editable) return;
            dirty = true;
            UpdateTitle();
            UpdateCount(editor.Lines.Length, false);
        }

        void UpdateTitle()
        {
            titleLabel.Text = shown == null ? "" : shown.Title + (dirty ? " *" : "");
        }

        void UpdateCount(int total, bool truncated)
        {
            lastTotal = total;
            lastTruncated = truncated;
            if (truncated)
                countLabel.Text = "Показаны первые " + MaxShownLines + " строк из " + total + " (только чтение)  |  " + shown.File;
            else
                countLabel.Text = "Строк: " + total + (shown.Editable ? "" : " (только чтение)") + "  |  " + shown.File;
        }

        void LoadEntry(ListEntry entry)
        {
            int token = ++loadToken;
            shown = entry;
            dirty = false;
            loading = true;
            editor.ReadOnly = true;
            editor.Text = "Загрузка...";
            UpdateTitle();
            descLabel.Text = entry.Description;
            countLabel.Text = entry.File;
            saveBtn.Enabled = false;
            saveRestartBtn.Enabled = false;
            string path = Path.Combine(Core.ListsDir, entry.File);
            bool editable = entry.Editable;
            ThreadPool.QueueUserWorkItem(delegate
            {
                LoadResult res = ReadList(path, editable);
                main.UiPost(delegate
                {
                    if (token != loadToken) return;
                    editor.Text = res.Error != null ? "Ошибка чтения: " + res.Error : res.Text;
                    editor.ReadOnly = !editable || res.Error != null;
                    loading = false;
                    dirty = false;
                    saveBtn.Enabled = editable;
                    saveRestartBtn.Enabled = editable;
                    notepadBtn.Enabled = true;
                    UpdateTitle();
                    UpdateCount(res.Total, res.Truncated);
                    if (res.Missing) countLabel.Text = "Файл не найден: " + entry.File;
                    editor.SelectionStart = 0;
                    editor.SelectionLength = 0;
                });
            });
        }

        static LoadResult ReadList(string path, bool all)
        {
            LoadResult r = new LoadResult();
            try
            {
                if (!File.Exists(path)) { r.Missing = true; return r; }
                StringBuilder sb = new StringBuilder();
                using (StreamReader sr = new StreamReader(path, Encoding.UTF8, true))
                {
                    string line;
                    while ((line = sr.ReadLine()) != null)
                    {
                        r.Total++;
                        if (all || r.Total <= MaxShownLines) sb.Append(line).Append("\r\n");
                    }
                }
                r.Truncated = !all && r.Total > MaxShownLines;
                r.Text = sb.ToString();
            }
            catch (Exception ex) { r.Error = ex.Message; }
            return r;
        }

        bool Save()
        {
            if (shown == null || !shown.Editable) return true;
            try
            {
                string text = editor.Text.Replace("\r\n", "\n").Replace("\n", "\r\n");
                bool placeholder = text.Trim().Length == 0;
                if (placeholder) text = Core.UserListPlaceholder(shown.File);
                else if (!text.EndsWith("\r\n")) text += "\r\n";
                Directory.CreateDirectory(Core.ListsDir);
                File.WriteAllText(Path.Combine(Core.ListsDir, shown.File), text, new UTF8Encoding(false));
                dirty = false;
                if (placeholder)
                {
                    loading = true;
                    editor.Text = text;
                    loading = false;
                    MessageBox.Show(this, "Файл не должен быть пустым, записана строка-заглушка.", "Zapret GUI",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                UpdateTitle();
                UpdateCount(editor.Lines.Length, false);
                main.Log("Сохранён список: " + shown.File);
                return true;
            }
            catch (Exception ex)
            {
                main.Log("Ошибка сохранения " + shown.File + ": " + ex.Message);
                MessageBox.Show(this, "Не удалось сохранить файл:\n" + ex.Message, "Zapret GUI", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }
    }

    class Fix
    {
        public string Prompt;
        public MethodInvoker Run;
        public Fix(string prompt, MethodInvoker run) { Prompt = prompt; Run = run; }
    }

    class ServiceTab : UserControl
    {
        const string Repo = "https://github.com/boymep/zapret/";
        const string IpsetUrl = "https://raw.githubusercontent.com/boymep/zapret/main/.service/ipset-service.txt";
        const string HostsUrl = "https://raw.githubusercontent.com/boymep/zapret/main/.service/hosts";
        const string IpsetPlaceholder = "203.0.113.113/32";

        readonly MainForm main;
        Panel scroll;
        TableLayoutPanel stack;
        RichTextBox results;
        Label statusText, fakesCurrentLabel, ipsetModeLabel;
        RadioButton rbLoaded, rbNone, rbAny;
        ComboBox fakeTypeBox, fakeFileBox;
        readonly List<Control> ops = new List<Control>();
        readonly List<Control> wide = new List<Control>(); // controls whose width follows the panel (word wrap)
        readonly List<string> fakePaths = new List<string>();
        bool busy;

        public ServiceTab(MainForm owner)
        {
            main = owner;

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.ColumnCount = 1;
            root.RowCount = 2;
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 62f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 38f));
            Controls.Add(root);

            scroll = new Panel();
            scroll.Dock = DockStyle.Fill;
            scroll.AutoScroll = true;
            scroll.SizeChanged += delegate { ApplyWidths(); };
            root.Controls.Add(scroll, 0, 0);

            stack = new TableLayoutPanel();
            stack.Dock = DockStyle.Top;
            stack.AutoSize = true;
            stack.ColumnCount = 1;
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            scroll.Controls.Add(stack);

            results = new RichTextBox();
            results.ReadOnly = true;
            results.Dock = DockStyle.Fill;
            results.Font = new Font("Consolas", 9f);
            results.BackColor = Color.White;
            results.DetectUrls = false;
            results.Margin = new Padding(3, 6, 3, 3);
            root.Controls.Add(results, 0, 1);

            BuildStatus();
            BuildRemove();
            BuildIpset();
            BuildIpsetUpdate();
            BuildHosts();
            BuildUpdates();
            BuildFakes();
            BuildDiagnostics();
            BuildTests();
        }

        // ---------- layout helpers ----------

        FlowLayoutPanel Section(string title)
        {
            GroupBox g = new GroupBox();
            g.Text = title;
            g.Dock = DockStyle.Fill;
            g.AutoSize = true;
            g.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            g.Padding = new Padding(8, 4, 8, 8);
            g.Margin = new Padding(3, 3, 3, 6);
            FlowLayoutPanel f = new FlowLayoutPanel();
            f.Dock = DockStyle.Top;
            f.AutoSize = true;
            f.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            f.FlowDirection = FlowDirection.TopDown;
            f.WrapContents = false;
            g.Controls.Add(f);
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.Controls.Add(g, 0, stack.RowStyles.Count - 1);
            return f;
        }

        Label Desc(FlowLayoutPanel sec, string text)
        {
            Label l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.Margin = new Padding(3, 0, 3, 6);
            sec.Controls.Add(l);
            wide.Add(l);
            return l;
        }

        FlowLayoutPanel Row(FlowLayoutPanel sec)
        {
            FlowLayoutPanel r = new FlowLayoutPanel();
            r.AutoSize = true;
            r.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            r.WrapContents = true;
            r.Margin = new Padding(0, 0, 0, 2);
            sec.Controls.Add(r);
            wide.Add(r);
            return r;
        }

        Button Btn(Control parent, string text, EventHandler click)
        {
            Button b = new Button();
            b.Text = text;
            b.AutoSize = true;
            b.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            b.Padding = new Padding(6, 2, 6, 2);
            b.Click += click;
            parent.Controls.Add(b);
            ops.Add(b);
            return b;
        }

        void ApplyWidths()
        {
            float scale;
            using (Graphics g = CreateGraphics()) scale = g.DpiX / 96f;
            int w = scroll.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - (int)(52 * scale);
            if (w < 120) w = 120;
            foreach (Control c in wide) c.MaximumSize = new Size(w, 0);
        }

        // ---------- output / async ----------

        void Out(string line)
        {
            main.Log(line);
            main.UiPost(delegate { AppendResult(line); });
        }

        void AppendResult(string line)
        {
            Color c = Color.Black;
            if (line.StartsWith("[OK]")) c = Color.FromArgb(30, 130, 50);
            else if (line.StartsWith("[!]")) c = Color.FromArgb(185, 120, 0);
            else if (line.StartsWith("[X]")) c = Color.FromArgb(190, 40, 40);
            else if (line.StartsWith("==")) c = Color.FromArgb(40, 80, 160);
            if (results.TextLength > 80000) results.Clear();
            results.SelectionStart = results.TextLength;
            results.SelectionLength = 0;
            results.SelectionColor = c;
            results.AppendText(line + "\r\n");
            results.SelectionColor = Color.Black;
            results.ScrollToCaret();
        }

        void SetBusy(bool value)
        {
            busy = value;
            foreach (Control c in ops) c.Enabled = !value;
            UseWaitCursor = value;
        }

        // Runs work on a pool thread with the buttons disabled; done runs on the UI thread.
        void RunAsync(string title, MethodInvoker work, MethodInvoker done)
        {
            if (busy) return;
            SetBusy(true);
            Out("== " + title + " ==");
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { work(); }
                catch (Exception ex) { Out("[X] Ошибка: " + ex.Message); }
                main.UiPost(delegate
                {
                    SetBusy(false);
                    if (done != null)
                    {
                        try { done(); } catch (Exception ex) { Out("[X] Ошибка: " + ex.Message); }
                    }
                });
            });
        }

        bool Confirm(string text)
        {
            return MessageBox.Show(this, text, "Zapret GUI", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        }

        // ---------- Windows service helpers ----------

        // null if the service does not exist, otherwise RUNNING / STOPPED / ...
        static string ServiceState(string name)
        {
            return Core.ServiceState(name);
        }

        static string StateRu(string state)
        {
            if (state == null) return "не установлена";
            if (state == "RUNNING") return "работает";
            if (state == "STOPPED") return "остановлена";
            if (state == "STOP_PENDING") return "останавливается";
            return state;
        }

        static bool DeleteService(string name)
        {
            int code;
            Core.RunTool("net.exe", "stop \"" + name + "\"", out code);
            Core.RunTool("sc.exe", "delete \"" + name + "\"", out code);
            return code == 0;
        }

        static bool WinwsRunning()
        {
            Process[] p = Core.FindWinws();
            bool r = p.Length > 0;
            foreach (Process x in p) x.Dispose();
            return r;
        }

        static void KillByName(string name)
        {
            foreach (Process p in Process.GetProcessesByName(name))
            {
                try { p.Kill(); p.WaitForExit(3000); } catch (Exception) { }
                finally { p.Dispose(); }
            }
        }

        // ---------- 1. State ----------

        void BuildStatus()
        {
            FlowLayoutPanel s = Section("Состояние");
            statusText = Desc(s, "Загрузка...");
            Btn(Row(s), "Обновить", delegate { RefreshAll(); });
        }

        void RefreshAll()
        {
            RunAsync("Обновление состояния", delegate
            {
                string zapret = ServiceState("zapret");
                string divert = ServiceState("WinDivert");
                string bfe = ServiceState("BFE");
                bool winws = WinwsRunning();
                bool ts = false;
                try { ts = Core.TimestampsEnabled(); } catch (Exception) { }
                string sb = "Служба zapret: " + StateRu(zapret) + "\n" +
                    "Служба WinDivert: " + StateRu(divert) + "\n" +
                    "Процесс winws2.exe: " + (winws ? "запущен" : "не запущен") + "\n" +
                    "TCP timestamps: " + (ts ? "включены" : "выключены") + "\n" +
                    "Base Filtering Engine (BFE): " + StateRu(bfe) + "\n" + SecureDns.StatusText();
                string mode = IpsetMode();
                int fakeCount = ReadFakes();
                main.UiPost(delegate
                {
                    statusText.Text = sb;
                    rbLoaded.Checked = mode == "loaded";
                    rbNone.Checked = mode == "none";
                    rbAny.Checked = mode == "any";
                    ipsetModeLabel.Text = "Текущий режим: " + IpsetModeRu(mode);
                });
                Out("[OK] Состояние обновлено.");
                if (zapret == "RUNNING") Out("[!] Служба zapret: запущена. Удалите её, иначе возможен конфликт.");
            }, null);
        }

        // ---------- 2. Remove services ----------

        void BuildRemove()
        {
            FlowLayoutPanel s = Section("Службы");
            Desc(s, "Установка службы не требуется: её заменяет автозапуск. " +
                "Кнопка удаляет ранее установленные службы.");
            Btn(Row(s), "Удалить службы", delegate
            {
                if (!Confirm("Будут удалены службы zapret и WinDivert и завершён winws2.exe. Продолжить?")) return;
                main.StopBypass();
                RunAsync("Удаление служб", delegate
                {
                    string st = ServiceState("zapret");
                    if (st == null) Out("[OK] Служба zapret не установлена.");
                    else Out(DeleteService("zapret") ? "[OK] Служба zapret удалена." : "[X] Не удалось удалить службу zapret.");
                    if (WinwsRunning()) { KillByName("winws2"); KillByName("winws"); Out("[OK] Процесс winws2.exe завершён."); }
                    if (ServiceState("WinDivert") != null)
                    {
                        DeleteService("WinDivert");
                        Out(ServiceState("WinDivert") == null ? "[OK] Служба WinDivert удалена." : "[X] Не удалось удалить службу WinDivert.");
                    }
                    DeleteService("WinDivert14");
                    Out("[OK] Готово.");
                }, null);
            });
        }

        // ---------- 3. IPSet mode ----------

        static string IpsetFile { get { return Path.Combine(Core.ListsDir, "ipset-all.txt"); } }

        static string IpsetMode()
        {
            try
            {
                FileInfo fi = new FileInfo(IpsetFile);
                if (!fi.Exists || fi.Length == 0) return "any";
                using (StreamReader sr = new StreamReader(fi.FullName, Encoding.UTF8, true))
                {
                    string line;
                    while ((line = sr.ReadLine()) != null)
                        if (line.IndexOf(IpsetPlaceholder, StringComparison.Ordinal) >= 0) return "none";
                }
                return "loaded";
            }
            catch (Exception) { return "any"; }
        }

        static string IpsetModeRu(string m)
        {
            if (m == "loaded") return "список";
            if (m == "none") return "заглушка";
            return "любые IP";
        }

        RadioButton Radio(FlowLayoutPanel s, string text, string desc)
        {
            RadioButton r = new RadioButton();
            r.Text = text;
            r.AutoSize = true;
            r.Margin = new Padding(3, 2, 3, 0);
            s.Controls.Add(r);
            ops.Add(r);
            Label l = Desc(s, desc);
            l.Margin = new Padding(24, 0, 3, 4);
            l.ForeColor = Color.DimGray;
            return r;
        }

        void BuildIpset()
        {
            FlowLayoutPanel s = Section("Режим IPSet");
            ipsetModeLabel = Desc(s, "Текущий режим: ...");
            rbLoaded = Radio(s, "Список (loaded)", "Обход для IP-адресов из ipset-all.txt. Обычный режим.");
            rbNone = Radio(s, "Заглушка (none)", "В файле одна заглушка, обход только по доменам. Список сохраняется в резервную копию.");
            rbAny = Radio(s, "Любые IP (any)", "Пустой файл: обход для всех IP-адресов. Нужна резервная копия, чтобы вернуться.");
            Btn(Row(s), "Применить", delegate { ApplyIpsetMode(); });
        }

        void ApplyIpsetMode()
        {
            string target = rbLoaded.Checked ? "loaded" : (rbNone.Checked ? "none" : "any");
            RunAsync("IPSet: режим " + IpsetModeRu(target), delegate
            {
                string cur = IpsetMode();
                string list = IpsetFile;
                string backup = list + ".backup";
                if (cur == target) { Out("[OK] Режим уже выбран."); return; }
                if (target == "loaded")
                {
                    if (!File.Exists(backup)) { Out("[X] Нет резервной копии. Сначала обновите список IPSet."); return; }
                    if (File.Exists(list)) File.Delete(list);
                    File.Move(backup, list);
                }
                else
                {
                    if (cur == "loaded")
                    {
                        if (File.Exists(backup)) File.Delete(backup);
                        File.Move(list, backup);
                    }
                    File.WriteAllText(list, target == "none" ? IpsetPlaceholder + "\r\n" : "");
                }
                Out("[OK] Режим IPSet: " + IpsetModeRu(target));
                main.UiPost(delegate { main.RestartIfRunning(); });
            }, delegate { RefreshAll(); });
        }

        // ---------- 4. IPSet update ----------

        void BuildIpsetUpdate()
        {
            FlowLayoutPanel s = Section("Список IPSet");
            Desc(s, "Загрузка актуального ipset-all.txt из репозитория zapret.");
            Btn(Row(s), "Обновить список IPSet", delegate
            {
                RunAsync("Обновление списка IPSet", delegate
                {
                    Out("Загрузка...");
                    byte[] data = Core.Download(IpsetUrl, 15000);
                    if (data.Length == 0) { Out("[X] Получен пустой файл."); return; }
                    Directory.CreateDirectory(Core.ListsDir);
                    File.WriteAllBytes(IpsetFile, data);
                    Out("[OK] Список обновлён (" + (data.Length / 1024) + " КБ).");
                    main.UiPost(delegate { main.RestartIfRunning(); });
                }, delegate { RefreshAll(); });
            });
        }

        // ---------- 5. Hosts ----------

        void BuildHosts()
        {
            FlowLayoutPanel s = Section("Файл hosts");
            Desc(s, "Сравнение hosts с эталонным файлом из репозитория zapret. " +
                "При расхождении открываются Блокнот и папка hosts.");
            Btn(Row(s), "Проверить hosts", delegate
            {
                if (!Confirm("Эталонный hosts будет загружен и сравнён с системным (C:\\Windows\\System32\\drivers\\etc\\hosts).\n" +
                    "При расхождении откроются Блокнот и папка hosts, изменения вносятся вручную.\n" +
                    "\nПродолжить?")) return;
                string temp = Path.Combine(Path.GetTempPath(), "zapret_hosts.txt");
                string hostsFile = Path.Combine(Environment.GetEnvironmentVariable("SystemRoot") ?? "C:\\Windows", "System32\\drivers\\etc\\hosts");
                bool needs = false;
                RunAsync("Проверка hosts", delegate
                {
                    string url = HostsUrl + "?t=" + new Random().Next(100000000, 999999999);
                    byte[] data = Core.Download(url, 15000);
                    File.WriteAllBytes(temp, data);
                    string[] lines = Array.FindAll(File.ReadAllLines(temp, Encoding.UTF8), delegate(string x) { return x.Trim().Length > 0; });
                    if (lines.Length == 0) { Out("[X] Скачанный файл пуст."); return; }
                    string hosts = File.Exists(hostsFile) ? File.ReadAllText(hostsFile) : "";
                    if (hosts.IndexOf(lines[0], StringComparison.Ordinal) < 0) { Out("[!] В hosts нет первой строки эталона."); needs = true; }
                    if (hosts.IndexOf(lines[lines.Length - 1], StringComparison.Ordinal) < 0) { Out("[!] В hosts нет последней строки эталона."); needs = true; }
                    if (needs) Out("[!] hosts устарел. Скопируйте записи из Блокнота в hosts.");
                    else { Out("[OK] hosts актуален."); File.Delete(temp); }
                }, delegate
                {
                    if (!needs) return;
                    try
                    {
                        Core.OpenShell("notepad.exe", "\"" + temp + "\"");
                        Core.OpenShell("explorer.exe", "/select,\"" + hostsFile + "\"");
                    }
                    catch (Exception ex) { Out("[X] Не удалось открыть файлы: " + ex.Message); }
                });
            });
        }

        // ---------- 6. Updates ----------

        void BuildUpdates()
        {
            // Update settings moved to the "Настройки" tab; the update button lives on "Главная".
        }

        public void StartupRefresh()
        {
            RefreshAll();
        }

        // ---------- 7. Replace active fakes ----------

        void BuildFakes()
        {
            FlowLayoutPanel s = Section("Активные фейки");
            Desc(s, "Файлы ACTIVE_DISCORD_UDP.bin и ACTIVE_GAME_UDP.bin можно заменить другим .bin из папки bin.");
            fakesCurrentLabel = Desc(s, "Текущие: ...");
            FlowLayoutPanel row = Row(s);
            fakeTypeBox = new ComboBox();
            fakeTypeBox.DropDownStyle = ComboBoxStyle.DropDownList;
            fakeTypeBox.Items.AddRange(new object[] { "Discord UDP", "GameFilter UDP" });
            fakeTypeBox.SelectedIndex = 0;
            fakeTypeBox.Width = 130;
            fakeFileBox = new ComboBox();
            fakeFileBox.DropDownStyle = ComboBoxStyle.DropDownList;
            fakeFileBox.Width = 230;
            row.Controls.Add(fakeTypeBox);
            row.Controls.Add(fakeFileBox);
            ops.Add(fakeTypeBox);
            ops.Add(fakeFileBox);
            Btn(row, "Заменить", delegate { ReplaceFake(); });
        }

        static string Sha256(string path)
        {
            using (FileStream fs = File.OpenRead(path))
            using (System.Security.Cryptography.SHA256 h = System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(h.ComputeHash(fs));
        }

        // Fills the fake list; runs on a worker thread, updates the UI through UiPost. Returns the file count.
        int ReadFakes()
        {
            string bin = Core.BinDir;
            List<string> names = new List<string>();
            List<string> paths = new List<string>();
            List<string> hashes = new List<string>();
            string curDiscord = "(не найден)", curGame = "(не найден)";
            try
            {
                if (Directory.Exists(bin))
                {
                    string dh = null, gh = null;
                    string f1 = Path.Combine(bin, "ACTIVE_DISCORD_UDP.bin");
                    string f2 = Path.Combine(bin, "ACTIVE_GAME_UDP.bin");
                    if (File.Exists(f1)) dh = Sha256(f1);
                    if (File.Exists(f2)) gh = Sha256(f2);
                    string[] files = Directory.GetFiles(bin, "*.bin");
                    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                    foreach (string f in files)
                    {
                        string n = Path.GetFileNameWithoutExtension(f);
                        if (n.StartsWith("ACTIVE_", StringComparison.OrdinalIgnoreCase)) continue;
                        string h = Sha256(f);
                        names.Add(n); paths.Add(f); hashes.Add(h);
                        if (dh != null && h == dh) curDiscord = n;
                        if (gh != null && h == gh) curGame = n;
                    }
                }
            }
            catch (Exception ex) { Out("[X] Не удалось прочитать фейки: " + ex.Message); }
            main.UiPost(delegate
            {
                fakePaths.Clear();
                fakePaths.AddRange(paths);
                fakeFileBox.Items.Clear();
                foreach (string n in names) fakeFileBox.Items.Add(n);
                if (fakeFileBox.Items.Count > 0) fakeFileBox.SelectedIndex = 0;
                fakesCurrentLabel.Text = "Discord UDP: " + curDiscord + "; GameFilter UDP: " + curGame;
            });
            return names.Count;
        }

        void ReplaceFake()
        {
            int idx = fakeFileBox.SelectedIndex;
            if (idx < 0 || idx >= fakePaths.Count) { Out("[X] Файл не выбран."); return; }
            string src = fakePaths[idx];
            bool discord = fakeTypeBox.SelectedIndex == 0;
            string dst = Path.Combine(Core.BinDir, discord ? "ACTIVE_DISCORD_UDP.bin" : "ACTIVE_GAME_UDP.bin");
            if (!Confirm("Заменить " + (discord ? "ACTIVE_DISCORD_UDP.bin" : "ACTIVE_GAME_UDP.bin") + " файлом «" + Path.GetFileName(src) + "»?")) return;
            RunAsync("Замена активного фейка", delegate
            {
                if (File.Exists(dst)) File.Delete(dst);
                File.Copy(src, dst, true);
                Out("[OK] Активный фейк заменён: " + Path.GetFileName(src));
                main.UiPost(delegate { main.RestartIfRunning(); });
            }, delegate { RefreshAll(); });
        }

        // ---------- 8. Diagnostics ----------

        void BuildDiagnostics()
        {
            FlowLayoutPanel s = Section("Диагностика");
            Desc(s, "Проверка служб-конфликтов, прокси, DNS, hosts и пути установки. " +
                "Для исправимых проблем предлагается исправление.");
            FlowLayoutPanel row = Row(s);
            Btn(row, "Запустить диагностику", delegate { RunDiagnostics(); });
            Btn(row, "Очистить кэш Discord", delegate { ClearDiscord(); });
        }

        void RunDiagnostics()
        {
            List<Fix> fixes = new List<Fix>();
            RunAsync("Диагностика", delegate { Diagnose(fixes); }, delegate
            {
                List<Fix> chosen = new List<Fix>();
                foreach (Fix f in fixes) if (Confirm(f.Prompt)) chosen.Add(f);
                if (chosen.Count == 0) return;
                RunAsync("Исправление проблем", delegate { foreach (Fix f in chosen) f.Run(); Out("[OK] Готово."); }, null);
            });
        }

        void Diagnose(List<Fix> fixes)
        {
            Out("[OK] Папка zapret: " + Core.Root);

            string bfe = ServiceState("BFE");
            if (bfe == "RUNNING") Out("[OK] Base Filtering Engine");
            else Out("[X] Base Filtering Engine: служба не запущена. Запустите её, без неё zapret не работает.");

            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
                {
                    object en = k == null ? null : k.GetValue("ProxyEnable");
                    if (en != null && Convert.ToInt32(en) == 1)
                    {
                        Out("[!] Системный прокси: включён (" + k.GetValue("ProxyServer") + "). Отключите, если он не нужен.");
                        
                    }
                    else Out("[OK] Системный прокси");
                }
            }
            catch (Exception ex) { Out("[!] Системный прокси: не удалось проверить. " + ex.Message); }

            bool ts = Core.TimestampsEnabled();
            if (ts) Out("[OK] TCP timestamps");
            else
            {
                Out("[!] TCP timestamps: выключены. Включите.");
                fixes.Add(new Fix("Будут включены TCP timestamps. Продолжить?", delegate
                {
                    Out(Core.EnableTimestamps() ? "[OK] TCP timestamps включены." : "[X] Не удалось включить TCP timestamps.");
                }));
            }

            int code;
            string scAll = Core.RunTool("sc.exe", "query", out code);
            string[] scLines = scAll.Split('\n');

            Process[] ag = Process.GetProcessesByName("AdguardSvc");
            if (ag.Length > 0) Out("[X] Adguard: процесс найден. Он нарушает работу Discord, закройте или удалите Adguard (https://github.com/Flowseal/zapret-discord-youtube/issues/417).");
            else Out("[OK] Adguard");

            if (scAll.IndexOf("Killer", StringComparison.OrdinalIgnoreCase) >= 0)
                Out("[X] Killer: службы найдены. Конфликтуют с zapret, отключите или удалите.");
            else Out("[OK] Killer");

            bool intel = false;
            foreach (string l in scLines)
                if (Regex.IsMatch(l, "Intel", RegexOptions.IgnoreCase) && Regex.IsMatch(l, "Connectivity", RegexOptions.IgnoreCase) && Regex.IsMatch(l, "Network", RegexOptions.IgnoreCase)) intel = true;
            if (intel) Out("[X] Intel Connectivity Network Service: служба найдена. Конфликтует с zapret, отключите её.");
            else Out("[OK] Intel Connectivity Network Service");

            if (scAll.IndexOf("TracSrvWrapper", StringComparison.OrdinalIgnoreCase) >= 0 || scAll.IndexOf("EPWD", StringComparison.OrdinalIgnoreCase) >= 0)
                Out("[X] Check Point: службы найдены. Конфликтуют с zapret, удалите Check Point.");
            else Out("[OK] Check Point");

            if (scAll.IndexOf("SmartByte", StringComparison.OrdinalIgnoreCase) >= 0)
                Out("[X] SmartByte: службы найдены. Конфликтуют с zapret, отключите в services.msc.");
            else Out("[OK] SmartByte");

            if (Regex.IsMatch(Core.Root, "[\u0430-\u044F\u0410-\u042F\u0451\u0401]"))
            {
                Out("[!] Путь установки: есть кириллица. Если обход не работает, перенесите zapret, например в C:\\zapret.");
                
            }
            else Out("[OK] Путь установки");

            string od = Environment.GetEnvironmentVariable("OneDrive");
            if (!string.IsNullOrEmpty(od) && (Core.Root + "\\").StartsWith(od + "\\", StringComparison.OrdinalIgnoreCase))
            {
                Out("[X] OneDrive: zapret лежит в папке OneDrive. Перенесите его, например в C:\\zapret.");
                
            }
            else Out("[OK] OneDrive");

            bool sys = false;
            try { sys = Directory.Exists(Core.BinDir) && Directory.GetFiles(Core.BinDir, "*.sys").Length > 0; } catch (Exception) { }
            if (sys) Out("[OK] WinDivert64.sys");
            else Out("[X] WinDivert64.sys: файл не найден в папке bin. Восстановите файлы zapret.");

            List<string> vpn = new List<string>();
            foreach (string l in scLines)
            {
                if (l.IndexOf("VPN", StringComparison.OrdinalIgnoreCase) < 0) continue;
                int c = l.IndexOf(':');
                if (c >= 0) { string v = l.Substring(c + 1).Trim(); if (v.Length > 0 && !vpn.Contains(v)) vpn.Add(v); }
            }
            if (vpn.Count > 0)
            {
                Out("[!] VPN: найдены службы (" + string.Join(", ", vpn.ToArray()) + "). Могут конфликтовать с zapret, отключите VPN.");
                
            }
            else Out("[OK] VPN");

            if (HasDoh()) Out("[OK] Защищённый DNS");
            else
            {
                Out("[!] Защищённый DNS: не настроен. Включите DoH в браузере или в параметрах Windows.");
                
            }

            try
            {
                string hostsFile = Path.Combine(Environment.GetEnvironmentVariable("SystemRoot") ?? "C:\\Windows", "System32\\drivers\\etc\\hosts");
                if (File.Exists(hostsFile))
                {
                    string h = File.ReadAllText(hostsFile);
                    if (h.IndexOf("youtube.com", StringComparison.OrdinalIgnoreCase) >= 0 || h.IndexOf("youtu.be", StringComparison.OrdinalIgnoreCase) >= 0)
                        Out("[!] hosts: есть записи youtube.com / youtu.be. Они мешают доступу к YouTube, удалите их.");
                    else Out("[OK] hosts");
                }
            }
            catch (Exception ex) { Out("[!] hosts: не удалось прочитать. " + ex.Message); }

            string wd = ServiceState("WinDivert");
            if (!WinwsRunning() && (wd == "RUNNING" || wd == "STOP_PENDING"))
            {
                Out("[!] WinDivert: служба активна при остановленном winws2.exe. Удалите службу.");
                fixes.Add(new Fix("Будет удалена служба WinDivert (при необходимости и GoodbyeDPI). Продолжить?", delegate
                {
                    DeleteService("WinDivert");
                    if (ServiceState("WinDivert") == null) { Out("[OK] Служба WinDivert удалена."); return; }
                    Out("[X] Не удалось удалить службу WinDivert. Поиск конфликтующих служб...");
                    if (ServiceState("GoodbyeDPI") == null)
                    {
                        Out("[X] Конфликтующих служб нет. Проверьте, не использует ли WinDivert другая программа.");
                        return;
                    }
                    Out(DeleteService("GoodbyeDPI") ? "[OK] Служба GoodbyeDPI удалена." : "[X] Не удалось удалить службу GoodbyeDPI.");
                    DeleteService("WinDivert");
                    Out(ServiceState("WinDivert") == null ? "[OK] Служба WinDivert удалена." : "[X] Службу WinDivert по-прежнему не удалить.");
                }));
            }

            List<string> found = new List<string>();
            foreach (string n in new string[] { "GoodbyeDPI", "discordfix_zapret", "winws1", "winws2" })
                if (ServiceState(n) != null) found.Add(n);
            if (found.Count > 0)
            {
                string names = string.Join(" ", found.ToArray());
                Out("[X] Другие обходы: найдены службы " + names + ". Удалите их.");
                fixes.Add(new Fix("Будут удалены службы: " + names + ". Продолжить?", delegate
                {
                    foreach (string n in found)
                        Out(DeleteService(n) ? "[OK] Служба удалена: " + n : "[X] Не удалось удалить службу: " + n);
                    DeleteService("WinDivert");
                    DeleteService("WinDivert14");
                }));
            }
            else Out("[OK] Другие обходы");
        }

        static bool HasDoh()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Dnscache\InterfaceSpecificParameters"))
                    return k != null && DohIn(k);
            }
            catch (Exception) { return false; }
        }

        static bool DohIn(Microsoft.Win32.RegistryKey key)
        {
            object v = key.GetValue("DohFlags");
            try { if (v != null && Convert.ToInt64(v) > 0) return true; } catch (Exception) { }
            foreach (string sub in key.GetSubKeyNames())
                using (Microsoft.Win32.RegistryKey s = key.OpenSubKey(sub))
                    if (s != null && DohIn(s)) return true;
            return false;
        }

        void ClearDiscord()
        {
            if (!Confirm("Будет очищен кэш Discord (Stable, PTB, Canary, Development) и закрыт запущенный Discord. Продолжить?")) return;
            RunAsync("Очистка кэша Discord", delegate
            {
                string appdata = Environment.GetEnvironmentVariable("APPDATA") ?? "";
                string[,] items = new string[,]
                {
                    { "Discord", "Discord", "discord" },
                    { "DiscordPTB", "Discord PTB", "discordptb" },
                    { "DiscordCanary", "Discord Canary", "discordcanary" },
                    { "DiscordDevelopment", "Discord Development", "discorddevelopment" }
                };
                bool any = false;
                for (int i = 0; i < items.GetLength(0); i++)
                {
                    string dir = Path.Combine(appdata, items[i, 2]);
                    if (!Directory.Exists(dir)) continue;
                    any = true;
                    if (Process.GetProcessesByName(items[i, 0]).Length > 0)
                    {
                        KillByName(items[i, 0]);
                        Out("[OK] " + items[i, 1] + " закрыт.");
                    }
                    foreach (string sub in new string[] { "Cache", "Code Cache", "GPUCache" })
                    {
                        string p = Path.Combine(dir, sub);
                        if (!Directory.Exists(p)) { Out("[!] Нет папки: " + p); continue; }
                        try { Directory.Delete(p, true); Out("[OK] Удалено: " + p); }
                        catch (Exception ex) { Out("[X] Не удалось удалить " + p + ": " + ex.Message); }
                    }
                }
                if (!any) Out("[X] Discord не найден.");
            }, null);
        }

        // ---------- 9. Tests ----------

        void BuildTests()
        {
            FlowLayoutPanel s = Section("Тесты");
            Desc(s, "Интерактивная проверка стратегий (utils\\test zapret.ps1) в окне PowerShell.");
            Btn(Row(s), "Запустить тесты", delegate
            {
                string script = Path.Combine(Core.Root, "utils\\test zapret.ps1");
                if (!File.Exists(script)) { Out("[X] Не найден файл: " + script); return; }
                try
                {
                    Core.OpenShell("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\"");
                    Out("[OK] Тесты запущены в окне PowerShell.");
                }
                catch (Exception ex) { Out("[X] Не удалось запустить PowerShell: " + ex.Message); }
            });
        }
    }

    // ZapretGUI.exe --cleanup: headless removal of everything the GUI leaves on the system (used by unlocker.bat).
    // Does not touch the "zapret" Windows service (the bat handles it). Exit code 0 = ok, 1 = something failed.
    static class CleanupMode
    {
        static readonly StringBuilder log = new StringBuilder();

        static void L(string msg)
        {
            log.Append("[").Append(DateTime.Now.ToString("HH:mm:ss")).Append("] ").Append(msg).Append("\r\n");
        }

        public static int Run()
        {
            bool ok = true;
            L("Очистка запущена.");
            try { if (!Core.KillWinws(L)) ok = false; }
            catch (Exception ex) { ok = false; L("winws: " + ex.Message); }

            try { Core.RemoveLegacyVpn(L); }
            catch (Exception ex) { L("Остатки VPN/TG: " + ex.Message); }

            try { L(Core.TgWebPacDisable() ? "Автонастройка прокси Telegram Web убрана из Windows." : "Автонастройки прокси Telegram Web в Windows нет."); }
            catch (Exception ex) { L("Автонастройка прокси Telegram Web: " + ex.Message); }

            try
            {
                DnsResult r = SecureDns.Restore();
                foreach (string s in r.Info) L(s);
                foreach (string s in r.Errors) L("[!] " + s);
                if (!r.Ok || r.Errors.Count > 0) ok = false;
            }
            catch (Exception ex) { ok = false; L("DNS: " + ex.Message); }

            try
            {
                int code;
                Core.RunTool("schtasks.exe", "/Query /TN " + Core.TaskName, out code);
                if (code == 0) { if (!Core.DeleteTask(L)) ok = false; }
                else L("Задача автозапуска не найдена.");
            }
            catch (Exception ex) { ok = false; L("Автозапуск: " + ex.Message); }

            try { if (!RemoveWinDivert()) ok = false; }
            catch (Exception ex) { ok = false; L("WinDivert: " + ex.Message); }

            L(ok ? "Готово." : "Завершено с ошибками.");
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ZapretGUI");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "cleanup.log"), log.ToString(), new UTF8Encoding(true));
            }
            catch (Exception) { }
            return ok ? 0 : 1;
        }

        static bool RemoveWinDivert()
        {
            if (Core.ServiceState("zapret") == "RUNNING")
            {
                L("Служба zapret запущена: драйвер WinDivert оставлен.");
                return true;
            }
            bool ok = true;
            foreach (string name in new string[] { "WinDivert", "WinDivert14" })
            {
                if (Core.ServiceState(name) == null) continue;
                int code;
                string o = Core.RunTool("sc.exe", "stop " + name, out code);
                L("sc stop " + name + ": код " + code);
                for (int i = 0; i < 20 && Core.ServiceState(name) == "RUNNING"; i++) Thread.Sleep(250);
                o = Core.RunTool("sc.exe", "delete " + name, out code);
                L("sc delete " + name + ": код " + code);
                if (code != 0 && code != 1060 && code != 1072) { ok = false; L(o.Trim()); }
            }
            return ok;
        }
    }

    // App icon: white "Z" on a rounded square, green = bypass on, gray = off. Each size is drawn separately
    // (not scaled) and packed into an in-memory .ico, so Windows picks the exact size for the tray, title bar and taskbar.
    static class AppIcons
    {
        public static readonly Color OnColor = Color.FromArgb(0x2E, 0xA0, 0x43);
        public static readonly Color OffColor = Color.FromArgb(0x6E, 0x76, 0x81);
        static readonly int[] Sizes = { 16, 20, 24, 32, 40, 48, 64 };

        public static Bitmap Render(Color bg, int s)
        {
            Bitmap bmp = new Bitmap(s, s, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.Half; // integer coordinates = pixel edges, so the bars stay sharp
                float r = s * 0.22f;
                using (GraphicsPath p = new GraphicsPath())
                {
                    float d = r * 2;
                    p.AddArc(0, 0, d, d, 180, 90);
                    p.AddArc(s - d, 0, d, d, 270, 90);
                    p.AddArc(s - d, s - d, d, d, 0, 90);
                    p.AddArc(0, s - d, d, d, 90, 90);
                    p.CloseFigure();
                    using (Brush b = new SolidBrush(bg)) g.FillPath(b, p);
                }
                int inset = (int)Math.Round(s * 0.2);
                int t = Math.Max(2, (int)Math.Round(s * 0.14)); // stroke thickness
                float x0 = inset, x1 = s - inset, y0 = inset, y1 = s - inset;
                float w = x1 - x0, h = (y1 - t) - (y0 + t);
                float dx = (float)(t * Math.Sqrt(w * w + h * h) / h); // horizontal width of the diagonal for an even stroke
                PointF[] z =
                {
                    new PointF(x0, y0), new PointF(x1, y0), new PointF(x1, y0 + t), new PointF(x0 + dx, y1 - t),
                    new PointF(x1, y1 - t), new PointF(x1, y1), new PointF(x0, y1), new PointF(x0, y1 - t),
                    new PointF(x1 - dx, y0 + t), new PointF(x0, y0 + t)
                };
                g.FillPolygon(Brushes.White, z);
            }
            return bmp;
        }

        // Sizes of gui\app.ico, the exe file icon (see --write-ico).
        static readonly int[] FileIconSizes = { 16, 20, 24, 32, 40, 48, 64, 256 };

        // --write-ico <path>: writes the exe file icon (active style). gui\app.ico in the repo is produced this way.
        public static int WriteIco(string path)
        {
            File.WriteAllBytes(path, BuildIco(OnColor, FileIconSizes));
            return 0;
        }

        public static byte[] BuildIco(Color bg)
        {
            return BuildIco(bg, Sizes);
        }

        // .ico with 32-bit BGRA DIB entries; 256 px entries are stored as PNG.
        public static byte[] BuildIco(Color bg, int[] sizes)
        {
            List<byte[]> images = new List<byte[]>();
            foreach (int s in sizes)
            {
                if (s >= 256)
                {
                    using (Bitmap big = Render(bg, s))
                    using (MemoryStream pm = new MemoryStream())
                    {
                        big.Save(pm, System.Drawing.Imaging.ImageFormat.Png);
                        images.Add(pm.ToArray());
                    }
                    continue;
                }
                using (Bitmap bmp = Render(bg, s))
                using (MemoryStream ms = new MemoryStream())
                using (BinaryWriter w = new BinaryWriter(ms))
                {
                    int maskRow = ((s + 31) / 32) * 4;
                    w.Write(40); w.Write(s); w.Write(s * 2); w.Write((short)1); w.Write((short)32);
                    w.Write(0); w.Write(s * s * 4 + maskRow * s); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
                    for (int y = s - 1; y >= 0; y--)
                        for (int x = 0; x < s; x++)
                        {
                            Color c = bmp.GetPixel(x, y);
                            w.Write(c.B); w.Write(c.G); w.Write(c.R); w.Write(c.A);
                        }
                    w.Write(new byte[maskRow * s]); // AND mask unused: alpha channel decides
                    w.Flush();
                    images.Add(ms.ToArray());
                }
            }
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)images.Count);
                int offset = 6 + 16 * images.Count;
                for (int i = 0; i < images.Count; i++)
                {
                    int s = sizes[i];
                    w.Write((byte)(s >= 256 ? 0 : s)); w.Write((byte)(s >= 256 ? 0 : s)); w.Write((byte)0); w.Write((byte)0);
                    w.Write((short)1); w.Write((short)32); w.Write(images[i].Length); w.Write(offset);
                    offset += images[i].Length;
                }
                foreach (byte[] img in images) w.Write(img);
                w.Flush();
                return ms.ToArray();
            }
        }

        // Multi-size icon (window / taskbar).
        public static Icon Make(bool on)
        {
            return new Icon(new MemoryStream(BuildIco(on ? OnColor : OffColor)));
        }

        // Exact size for the notification area at the current DPI.
        public static Icon MakeSmall(bool on)
        {
            return new Icon(new MemoryStream(BuildIco(on ? OnColor : OffColor)), SystemInformation.SmallIconSize);
        }

        // --icon-preview <dir>: PNGs of both states at 16/32/48 (taken back out of the .ico) and a 4x combined sheet.
        public static int Preview(string dir)
        {
            Directory.CreateDirectory(dir);
            int[] sizes = { 16, 32, 48 };
            const int scale = 4, cell = 48 * scale + 24;
            Color[] bgs = { Color.FromArgb(243, 243, 243), Color.FromArgb(32, 32, 32) };
            using (Bitmap sheet = new Bitmap(cell * 6, cell * 2))
            using (Graphics g = Graphics.FromImage(sheet))
            {
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                for (int row = 0; row < 2; row++)
                {
                    using (Brush b = new SolidBrush(bgs[row])) g.FillRectangle(b, 0, row * cell, cell * 6, cell);
                    int col = 0;
                    foreach (bool on in new bool[] { true, false })
                    {
                        byte[] ico = BuildIco(on ? OnColor : OffColor);
                        foreach (int s in sizes)
                        {
                            using (Icon ic = new Icon(new MemoryStream(ico), s, s))
                            using (Bitmap bmp = ic.ToBitmap())
                            {
                                if (row == 0) bmp.Save(Path.Combine(dir, "icon_" + (on ? "on" : "off") + "_" + s + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                                int x = col * cell + (cell - s * scale) / 2, y = row * cell + (cell - s * scale) / 2;
                                g.DrawImage(bmp, new Rectangle(x, y, s * scale, s * scale));
                            }
                            col++;
                        }
                    }
                }
                sheet.Save(Path.Combine(dir, "icons_preview.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            return 0;
        }
    }

    // ---------- built-in Telegram proxy through a Cloudflare Worker ----------
    // Telegram Desktop speaks obfuscated2 MTProto to 127.0.0.1:1443 (secret "dd..."). Each connection is decrypted,
    // re-encrypted with a fresh relay init and sent over a WebSocket to the Cloudflare Worker
    // (wss://<worker>/apiws?dst=<DC IP>&dc=<n>, see cfworker/worker.js), which relays raw TCP to the DC on port 443.
    // Port of Flowseal/tg-ws-proxy (tg_ws_proxy.py, bridge.py, pool.py _CfWorkerPool, raw_websocket.py), worker path only:
    // no direct kws WebSockets, no plain TCP fallback.

    // WebSocket handshake answered with something other than 101.
    sealed class WsHandshakeException : IOException
    {
        public readonly int Status;
        public WsHandshakeException(int status, string message) : base(message) { Status = status; }
    }

    // AES-256-CTR with a 128-bit big-endian counter, built on AES-ECB.
    sealed class AesCtr : IDisposable
    {
        readonly SymmetricAlgorithm aes;
        readonly ICryptoTransform ecb;
        readonly byte[] counter = new byte[16];
        byte[] ks = new byte[0];
        int ksPos;

        public AesCtr(byte[] key, int keyOff, byte[] iv, int ivOff)
        {
            aes = new AesCryptoServiceProvider();
            aes.Mode = CipherMode.ECB;
            aes.Padding = PaddingMode.None;
            byte[] k = new byte[32];
            Buffer.BlockCopy(key, keyOff, k, 0, 32);
            aes.Key = k;
            ecb = aes.CreateEncryptor();
            Buffer.BlockCopy(iv, ivOff, counter, 0, 16);
        }

        // XORs data in place with the key stream.
        public void Apply(byte[] data, int off, int len)
        {
            int i = 0;
            while (i < len)
            {
                if (ksPos >= ks.Length) Refill(len - i);
                int n = Math.Min(len - i, ks.Length - ksPos);
                for (int j = 0; j < n; j++) data[off + i + j] ^= ks[ksPos + j];
                ksPos += n;
                i += n;
            }
        }

        void Refill(int need)
        {
            int blocks = Math.Max(1, Math.Min((need + 15) / 16, 4096));
            byte[] ctrs = new byte[blocks * 16];
            for (int b = 0; b < blocks; b++)
            {
                Buffer.BlockCopy(counter, 0, ctrs, b * 16, 16);
                for (int c = 15; c >= 0; c--) { if (++counter[c] != 0) break; }
            }
            if (ks.Length != ctrs.Length) ks = new byte[ctrs.Length];
            ecb.TransformBlock(ctrs, 0, ctrs.Length, ks, 0);
            ksPos = 0;
        }

        public void Skip(int n) { Apply(new byte[n], 0, n); }

        public void Dispose()
        {
            try { ecb.Dispose(); aes.Dispose(); } catch (Exception) { }
        }
    }

    // Client WebSocket over TLS to host:443 (SNI and Host = host, certificate fully verified) (raw_websocket.py).
    sealed class RawWs
    {
        const int OpCont = 0x0, OpBinary = 0x2, OpClose = 0x8, OpPing = 0x9, OpPong = 0xA;
        const int MaxMessage = 16 * 1024 * 1024;
        static readonly RandomNumberGenerator Rng = new RNGCryptoServiceProvider();

        readonly TcpClient tcp;
        readonly Stream s;
        readonly object wlock = new object();
        readonly MemoryStream frag = new MemoryStream();
        public readonly DateTime Created = DateTime.UtcNow;
        public readonly string Host;
        volatile bool closed;

        RawWs(TcpClient tcp, Stream s, string host) { this.tcp = tcp; this.s = s; Host = host; }

        // Self-test benchmark only: a WebSocket over an already connected plain TCP socket.
        public static RawWs ForBench(TcpClient tcp) { return new RawWs(tcp, tcp.GetStream(), "bench"); }

        public bool Closed { get { return closed; } }

        // Throws WsHandshakeException when the server answers, but not with 101; other exceptions for network/TLS errors.
        [ThreadStatic] public static string LastTiming; // self-test: "dns/tcp/tls/ws" ms of the last Connect on this thread

        public static RawWs Connect(string host, string path, int timeoutMs)
        {
            TcpClient tcp = new TcpClient(AddressFamily.InterNetwork);
            Stopwatch sw = Stopwatch.StartNew();
            long tDns = 0, tTcp = 0, tTls = 0;
            try
            {
                IPAddress[] ips = Dns.GetHostAddresses(host);
                tDns = sw.ElapsedMilliseconds;
                IAsyncResult ar = tcp.BeginConnect(ips, 443, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) throw new TimeoutException("нет ответа за " + (timeoutMs / 1000) + " с");
                tcp.EndConnect(ar);
                tTcp = sw.ElapsedMilliseconds;
                TgProxy.SetSockOpts(tcp);
                tcp.ReceiveTimeout = timeoutMs;
                tcp.SendTimeout = timeoutMs;
                SslStream ssl = new SslStream(tcp.GetStream(), false);
                ssl.AuthenticateAsClient(host, null, (SslProtocols)3072, false); // TLS 1.2
                tTls = sw.ElapsedMilliseconds;

                byte[] keyRaw = new byte[16];
                Rng.GetBytes(keyRaw);
                string req = "GET " + path + " HTTP/1.1\r\n" +
                    "Host: " + host + "\r\n" +
                    "Upgrade: websocket\r\n" +
                    "Connection: Upgrade\r\n" +
                    "Sec-WebSocket-Key: " + Convert.ToBase64String(keyRaw) + "\r\n" +
                    "Sec-WebSocket-Version: 13\r\n" +
                    "User-Agent: Mozilla/5.0\r\n\r\n";
                byte[] rb = Encoding.ASCII.GetBytes(req);
                ssl.Write(rb, 0, rb.Length);
                ssl.Flush();

                string first = null;
                while (true)
                {
                    string line = ReadLine(ssl);
                    if (line == null || line.Length == 0) break;
                    if (first == null) first = line;
                }
                if (first == null) throw new IOException("WS: пустой ответ");
                string[] parts = first.Split(new char[] { ' ' }, 3);
                int status = 0;
                if (parts.Length >= 2) int.TryParse(parts[1], out status);
                LastTiming = tDns + "/" + (tTcp - tDns) + "/" + (tTls - tTcp) + "/" + (sw.ElapsedMilliseconds - tTls);
                if (status != 101) throw new WsHandshakeException(status, "HTTP " + status);
                tcp.ReceiveTimeout = 0;
                tcp.SendTimeout = 0;
                return new RawWs(tcp, ssl, host);
            }
            catch (Exception)
            {
                try { tcp.Close(); } catch (Exception) { }
                throw;
            }
        }

        // Connect with a hedge: if the first attempt has not finished in hedgeMs, a second one starts in parallel and
        // the first to succeed wins (the other is closed). Cuts the rare multi-second TLS handshakes to Cloudflare.
        // An HTTP answer (e.g. 403/429) from the first attempt is returned at once, without a second request.
        public static RawWs ConnectHedged(string host, string path, int timeoutMs, int hedgeMs)
        {
            object lk = new object();
            RawWs winner = null;
            Exception lastEx = null;
            int pending = 0;
            bool finished = false;
            ManualResetEvent done = new ManualResetEvent(false);
            ThreadStart attempt = delegate
            {
                RawWs ws = null;
                Exception err = null;
                try { ws = Connect(host, path, timeoutMs); }
                catch (Exception ex) { err = ex; }
                lock (lk)
                {
                    pending--;
                    if (ws != null)
                    {
                        if (winner == null && !finished) { winner = ws; done.Set(); }
                        else ws.Close();
                    }
                    else
                    {
                        if (lastEx == null || err is WsHandshakeException) lastEx = err;
                        if (pending == 0 && winner == null) done.Set();
                    }
                }
            };
            lock (lk) pending = 1;
            StartThread(attempt);
            if (!done.WaitOne(hedgeMs))
            {
                lock (lk)
                {
                    if (winner == null && pending > 0) { pending++; StartThread(attempt); }
                }
            }
            done.WaitOne(timeoutMs * 2 + 1000);
            lock (lk)
            {
                finished = true;
                if (winner != null) return winner;
                if (lastEx != null) throw lastEx;
                throw new TimeoutException("нет ответа за " + (timeoutMs / 1000) + " с");
            }
        }

        // Blocking network work runs on its own threads: the ThreadPool adds threads slowly under load.
        public static void StartThread(ThreadStart f)
        {
            Thread t = new Thread(f);
            t.IsBackground = true;
            t.Start();
        }

        static string ReadLine(Stream st)
        {
            StringBuilder sb = new StringBuilder();
            while (true)
            {
                int b = st.ReadByte();
                if (b < 0) return sb.Length > 0 ? sb.ToString() : null;
                if (b == '\n') return sb.ToString().TrimEnd('\r');
                if (sb.Length > 8192) throw new IOException("WS: слишком длинный заголовок");
                sb.Append((char)b);
            }
        }

        static byte[] BuildFrame(int opcode, byte[] data, int off, int len)
        {
            int hl = 2 + (len < 126 ? 0 : (len < 65536 ? 2 : 8)) + 4;
            byte[] f = new byte[hl + len];
            f[0] = (byte)(0x80 | opcode);
            int p = 2;
            if (len < 126) f[1] = (byte)(0x80 | len);
            else if (len < 65536) { f[1] = 0x80 | 126; f[2] = (byte)(len >> 8); f[3] = (byte)len; p = 4; }
            else
            {
                f[1] = 0x80 | 127;
                long l = len;
                for (int i = 0; i < 8; i++) f[2 + i] = (byte)(l >> (56 - 8 * i));
                p = 10;
            }
            byte[] mask = new byte[4];
            Rng.GetBytes(mask);
            Buffer.BlockCopy(mask, 0, f, p, 4);
            p += 4;
            for (int i = 0; i < len; i++) f[p + i] = (byte)(data[off + i] ^ mask[i & 3]);
            return f;
        }

        void WriteRaw(byte[] f)
        {
            lock (wlock)
            {
                s.Write(f, 0, f.Length);
                s.Flush();
            }
        }

        public void Send(byte[] data)
        {
            if (closed) throw new IOException("WebSocket closed");
            WriteRaw(BuildFrame(OpBinary, data, 0, data.Length));
        }

        public void SendBatch(List<byte[]> parts)
        {
            if (closed) throw new IOException("WebSocket closed");
            if (parts.Count == 1) { Send(parts[0]); return; }
            MemoryStream ms = new MemoryStream();
            foreach (byte[] p in parts)
            {
                byte[] f = BuildFrame(OpBinary, p, 0, p.Length);
                ms.Write(f, 0, f.Length);
            }
            WriteRaw(ms.ToArray());
        }

        void ReadExact(byte[] buf, int len)
        {
            int got = 0;
            while (got < len)
            {
                int n = s.Read(buf, got, len - got);
                if (n <= 0) throw new EndOfStreamException("WS: соединение закрыто");
                got += n;
            }
        }

        // Next complete message, or null when the server closed the WebSocket.
        public byte[] Recv()
        {
            byte[] hdr = new byte[8];
            while (!closed)
            {
                ReadExact(hdr, 2);
                bool fin = (hdr[0] & 0x80) != 0;
                int opcode = hdr[0] & 0x0F;
                bool masked = (hdr[1] & 0x80) != 0;
                long length = hdr[1] & 0x7F;
                if (length == 126) { ReadExact(hdr, 2); length = (hdr[0] << 8) | hdr[1]; }
                else if (length == 127)
                {
                    ReadExact(hdr, 8);
                    length = 0;
                    for (int i = 0; i < 8; i++) length = (length << 8) | hdr[i];
                }
                if (length > MaxMessage || length < 0) throw new IOException("WS: слишком большой кадр (" + length + ")");
                byte[] mask = null;
                if (masked) { mask = new byte[4]; ReadExact(mask, 4); }
                byte[] payload = new byte[length];
                ReadExact(payload, (int)length);
                if (mask != null) for (int i = 0; i < payload.Length; i++) payload[i] ^= mask[i & 3];

                if (opcode == OpClose)
                {
                    closed = true;
                    try { WriteRaw(BuildFrame(OpClose, payload, 0, Math.Min(2, payload.Length))); } catch (Exception) { }
                    return null;
                }
                if (opcode == OpPing)
                {
                    try { WriteRaw(BuildFrame(OpPong, payload, 0, payload.Length)); } catch (Exception) { }
                    continue;
                }
                if (opcode == OpPong) continue;
                if (opcode == OpCont || opcode == 0x1 || opcode == OpBinary)
                {
                    if (fin && frag.Length == 0) return payload;
                    frag.Write(payload, 0, payload.Length);
                    if (frag.Length > MaxMessage) throw new IOException("WS: слишком большое сообщение");
                    if (!fin) continue;
                    byte[] msg = frag.ToArray();
                    frag.SetLength(0);
                    return msg;
                }
            }
            return null;
        }

        // Idle socket in the pool: too old, closed, or the server sent something / hung up.
        public bool IsStale(DateTime now, double maxAgeSec)
        {
            if (closed || (now - Created).TotalSeconds >= maxAgeSec) return true;
            try { return !tcp.Connected || tcp.Client.Poll(0, SelectMode.SelectRead); }
            catch (Exception) { return true; }
        }

        public void Close()
        {
            if (!closed)
            {
                closed = true;
                try { WriteRaw(BuildFrame(OpClose, new byte[0], 0, 0)); } catch (Exception) { }
            }
            try { tcp.Close(); } catch (Exception) { }
        }
    }

    // Splits the re-encrypted client stream into MTProto transport packets, one WS frame each (bridge.py MsgSplitter).
    sealed class MsgSplitter
    {
        readonly uint proto;
        byte[] cbuf = new byte[0], pbuf = new byte[0];
        int len;
        bool disabled;

        public MsgSplitter(uint proto) { this.proto = proto; }

        public List<byte[]> Split(byte[] chunk, byte[] plain)
        {
            List<byte[]> parts = new List<byte[]>();
            if (chunk.Length == 0) return parts;
            if (disabled) { parts.Add(chunk); return parts; }
            if (len + chunk.Length > cbuf.Length)
            {
                int cap = Math.Max(len + chunk.Length, cbuf.Length * 2);
                Array.Resize(ref cbuf, cap);
                Array.Resize(ref pbuf, cap);
            }
            Buffer.BlockCopy(chunk, 0, cbuf, len, chunk.Length);
            Buffer.BlockCopy(plain, 0, pbuf, len, plain.Length);
            len += chunk.Length;

            int off = 0;
            while (off < len)
            {
                int pl = NextPacketLen(off, len - off);
                if (pl < 0) break;            // incomplete
                if (pl == 0)                  // unknown framing: pass the rest through as is from now on
                {
                    parts.Add(Slice(off, len - off));
                    off = len;
                    disabled = true;
                    break;
                }
                parts.Add(Slice(off, pl));
                off += pl;
            }
            if (off > 0)
            {
                Buffer.BlockCopy(cbuf, off, cbuf, 0, len - off);
                Buffer.BlockCopy(pbuf, off, pbuf, 0, len - off);
                len -= off;
            }
            return parts;
        }

        public byte[] Flush()
        {
            if (len == 0) return null;
            byte[] t = Slice(0, len);
            len = 0;
            return t;
        }

        byte[] Slice(int off, int n)
        {
            byte[] r = new byte[n];
            Buffer.BlockCopy(cbuf, off, r, 0, n);
            return r;
        }

        // -1 = need more data, 0 = cannot parse, otherwise the packet length.
        int NextPacketLen(int off, int avail)
        {
            if (avail <= 0) return -1;
            if (proto == TgProxy.ProtoAbridged)
            {
                int first = pbuf[off];
                long payload;
                int header;
                if (first == 0x7F || first == 0xFF)
                {
                    if (avail < 4) return -1;
                    payload = (pbuf[off + 1] | (pbuf[off + 2] << 8) | (pbuf[off + 3] << 16)) * 4L;
                    header = 4;
                }
                else
                {
                    payload = (first & 0x7F) * 4L;
                    header = 1;
                }
                if (payload <= 0) return 0;
                long pl = header + payload;
                if (pl > int.MaxValue) return 0;
                return avail < pl ? -1 : (int)pl;
            }
            if (proto == TgProxy.ProtoIntermediate || proto == TgProxy.ProtoPadded)
            {
                if (avail < 4) return -1;
                long payload = (uint)(pbuf[off] | (pbuf[off + 1] << 8) | (pbuf[off + 2] << 16) | (pbuf[off + 3] << 24)) & 0x7FFFFFFF;
                if (payload <= 0) return 0;
                long pl = 4 + payload;
                if (pl > int.MaxValue) return 0;
                return avail < pl ? -1 : (int)pl;
            }
            return 0;
        }
    }

    sealed class TgProxy
    {
        public const uint ProtoAbridged = 0xEFEFEFEF, ProtoIntermediate = 0xEEEEEEEE, ProtoPadded = 0xDDDDDDDD;
        const int HandshakeLen = 64, SkipLen = 8, PrekeyLen = 32, IvLen = 16, ProtoTagPos = 56, DcIdxPos = 60;
        const int BufSize = 256 * 1024;
        const int ConnectTimeoutMs = 10000;
        const double PoolMaxAge = 90.0;      // pool.py _CfWorkerPool uses 100 s max age
        const int PoolSize = 2;              // warm sockets per active DC: Telegram opens media connections in bursts
        const int HedgeMs = 1500;            // a second parallel attempt if the worker has not answered by then
        const double PoolActiveSec = 600.0;  // keep a warm socket only for DCs Telegram used in the last 10 minutes
        const double WorkerCooldown = 60.0;  // a failing worker is skipped for a minute (only when there is another one)

        // utils.py DC_DEFAULT_IPS; media DCs (negative index) use the same address. 203 = media CDN.
        public static readonly Dictionary<int, string> DcIps = new Dictionary<int, string>
        {
            { 1, "149.154.175.50" }, { 2, "149.154.167.51" }, { 3, "149.154.175.100" },
            { 4, "149.154.167.91" }, { 5, "149.154.171.5" }, { 203, "91.105.192.100" }
        };
        static readonly RandomNumberGenerator Rng = new RNGCryptoServiceProvider();

        readonly byte[] secret;
        readonly int wantPort;
        readonly List<string> workers;
        readonly Action<string> log;
        TcpListener listener;
        volatile bool stopping;
        readonly ManualResetEvent stopEvt = new ManualResetEvent(false);
        readonly object sync = new object();
        readonly HashSet<TcpClient> clients = new HashSet<TcpClient>();
        readonly HashSet<RawWs> sessions = new HashSet<RawWs>();

        // pool and worker state, guarded by sync
        readonly Dictionary<int, Queue<RawWs>> idle = new Dictionary<int, Queue<RawWs>>();
        readonly HashSet<int> refilling = new HashSet<int>();
        readonly Dictionary<int, int> refillFailures = new Dictionary<int, int>();
        readonly Dictionary<int, DateTime> refillAfter = new Dictionary<int, DateTime>();
        readonly Dictionary<int, DateTime> lastUse = new Dictionary<int, DateTime>();
        readonly Dictionary<string, DateTime> pausedUntil = new Dictionary<string, DateTime>();
        readonly Dictionary<string, DateTime> nextFailLog = new Dictionary<string, DateTime>();
        string preferred; // the worker that answered last

        // log throttling: first connection of each kind is logged, the rest goes into the minute summary
        readonly HashSet<string> seenRoutes = new HashSet<string>();
        int statConn, statWs, statFail, statBad;
        int poolHits; // total, for the self-test
        DateTime nextStats = DateTime.UtcNow.AddSeconds(60);

        public int Port { get; private set; }
        public int WebPort { get; private set; }
        TcpListener webListener;

        public TgProxy(byte[] secret, int port, List<string> workers, Action<string> log)
        {
            this.secret = secret;
            this.wantPort = port;
            this.workers = new List<string>(workers);
            this.log = log;
        }

        void L(string msg) { try { log("TG-прокси: " + msg); } catch (Exception) { } }

        public static void SetSockOpts(TcpClient c)
        {
            try { c.NoDelay = true; } catch (Exception) { }
            try { c.ReceiveBufferSize = BufSize; c.SendBufferSize = BufSize; } catch (Exception) { }
        }

        static string DcTag(int dc, bool media) { return "DC" + dc + (media ? " медиа" : ""); }

        public static string WorkerPath(string ip, int dc) { return "/apiws?dst=" + ip + "&dc=" + dc; }

        // Throws SocketException (AddressAlreadyInUse) if the port is taken.
        public void Start()
        {
            listener = new TcpListener(IPAddress.Loopback, wantPort);
            listener.ExclusiveAddressUse = true;
            listener.Server.NoDelay = true;
            listener.Start(128);
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Thread t = new Thread(AcceptLoop);
            t.IsBackground = true;
            t.Name = "tgproxy-accept";
            t.Start();
            Thread m = new Thread(Maintenance);
            m.IsBackground = true;
            m.Name = "tgproxy-pool";
            m.Start();
        }

        public void Stop()
        {
            stopping = true;
            stopEvt.Set();
            try { if (listener != null) listener.Stop(); } catch (Exception) { }
            try { if (webListener != null) webListener.Stop(); } catch (Exception) { }
            List<TcpClient> cs;
            List<RawWs> ws;
            lock (sync)
            {
                cs = new List<TcpClient>(clients);
                ws = new List<RawWs>(sessions);
                foreach (Queue<RawWs> q in idle.Values) ws.AddRange(q);
                clients.Clear();
                sessions.Clear();
                idle.Clear();
            }
            foreach (TcpClient c in cs) { try { c.Close(); } catch (Exception) { } }
            foreach (RawWs w in ws) { try { w.Close(); } catch (Exception) { } }
        }

        void AcceptLoop()
        {
            while (!stopping)
            {
                TcpClient c;
                try { c = listener.AcceptTcpClient(); }
                catch (Exception ex)
                {
                    if (stopping) return;
                    L("ошибка приёма соединения: " + ex.Message);
                    Thread.Sleep(1000);
                    continue;
                }
                lock (sync)
                {
                    if (stopping) { try { c.Close(); } catch (Exception) { } return; }
                    clients.Add(c);
                    statConn++;
                }
                Thread t = new Thread(delegate() { HandleClient(c); });
                t.IsBackground = true;
                t.Start();
            }
        }

        // ---- worker connections ----

        // Workers to try now: the last good one first, paused ones skipped.
        List<string> AvailableWorkers()
        {
            List<string> r = new List<string>();
            DateTime now = DateTime.UtcNow;
            lock (sync)
            {
                if (preferred != null) r.Add(preferred);
                foreach (string w in workers) if (!r.Contains(w)) r.Add(w);
                r.RemoveAll(delegate(string w) { DateTime u; return pausedUntil.TryGetValue(w, out u) && now < u; });
            }
            return r;
        }

        // pool.py report_failure: 429 = the free plan's daily request limit, the worker is useless until 00:00 UTC.
        void ReportFailure(string worker, Exception ex)
        {
            WsHandshakeException h = ex as WsHandshakeException;
            DateTime now = DateTime.UtcNow;
            DateTime until = DateTime.MinValue;
            string why;
            if (h != null && h.Status == 429)
            {
                until = now.Date.AddDays(1);
                why = "исчерпан дневной лимит запросов Cloudflare, Telegram заработает после 03:00 по Москве";
            }
            else
            {
                why = h != null ? "ответ HTTP " + h.Status : ex.Message;
                if (workers.Count > 1 && (h == null || h.Status >= 500)) until = now.AddSeconds(WorkerCooldown);
            }
            bool logIt;
            lock (sync)
            {
                if (until > now) pausedUntil[worker] = until;
                if (preferred == worker) preferred = null;
                DateTime next;
                logIt = stopping ? false : !(nextFailLog.TryGetValue(worker, out next) && now < next);
                if (logIt) nextFailLog[worker] = now.AddSeconds(60);
            }
            if (logIt) L("нет связи с Cloudflare Worker " + worker + ": " + why + ".");
        }

        // A new WebSocket through the first worker that answers, or null.
        RawWs ConnectWorker(int dc, string ip) { return ConnectWorkerPath(WorkerPath(ip, dc)); }

        RawWs ConnectWorkerPath(string path)
        {
            foreach (string w in AvailableWorkers())
            {
                if (stopping) return null;
                try
                {
                    RawWs ws = RawWs.ConnectHedged(w, path, ConnectTimeoutMs, HedgeMs);
                    bool back;
                    lock (sync)
                    {
                        back = nextFailLog.Remove(w);
                        preferred = w;
                    }
                    if (back && !stopping) L("связь с Cloudflare Worker " + w + " восстановлена.");
                    return ws;
                }
                catch (Exception ex) { ReportFailure(w, ex); }
            }
            return null;
        }

        // ---- pool (pool.py _CfWorkerPool, one idle socket per DC) ----

        RawWs PoolGet(int dc)
        {
            DateTime now = DateTime.UtcNow;
            List<RawWs> stale = new List<RawWs>();
            RawWs hit = null;
            lock (sync)
            {
                lastUse[dc] = now;
                Queue<RawWs> q;
                if (!idle.TryGetValue(dc, out q)) { q = new Queue<RawWs>(); idle[dc] = q; }
                while (q.Count > 0)
                {
                    RawWs w = q.Dequeue();
                    if (w.IsStale(now, PoolMaxAge)) { stale.Add(w); continue; }
                    hit = w;
                    poolHits++;
                    break;
                }
            }
            foreach (RawWs w in stale) w.Close();
            ScheduleRefill(dc);
            return hit;
        }

        void ScheduleRefill(int dc)
        {
            string ip;
            if (stopping || !DcIps.TryGetValue(dc, out ip)) return;
            DateTime now = DateTime.UtcNow;
            lock (sync)
            {
                DateTime t;
                if (refilling.Contains(dc) || (refillAfter.TryGetValue(dc, out t) && now < t)) return;
                if (!lastUse.TryGetValue(dc, out t) || (now - t).TotalSeconds > PoolActiveSec) return;
                Queue<RawWs> q;
                if (!idle.TryGetValue(dc, out q)) { q = new Queue<RawWs>(); idle[dc] = q; }
                if (q.Count >= PoolSize) return;
                refilling.Add(dc);
            }
            RawWs.StartThread(delegate
            {
                // fill the bucket up to PoolSize, one connection at a time
                while (true)
                {
                    RawWs ws = null;
                    try { ws = ConnectWorker(dc, ip); } catch (Exception) { }
                    lock (sync)
                    {
                        Queue<RawWs> q;
                        bool more = false;
                        if (ws != null)
                        {
                            if (stopping || !idle.TryGetValue(dc, out q)) { ws.Close(); ws = null; }
                            else { q.Enqueue(ws); more = q.Count < PoolSize; }
                            refillFailures.Remove(dc);
                            refillAfter.Remove(dc);
                        }
                        else if (!stopping)
                        {
                            int f;
                            refillFailures.TryGetValue(dc, out f);
                            f++;
                            refillFailures[dc] = f;
                            refillAfter[dc] = DateTime.UtcNow.AddSeconds(Math.Min(Math.Pow(2, Math.Min(f - 1, 12)), 3600.0));
                        }
                        if (!more || stopping) { refilling.Remove(dc); return; }
                    }
                }
            });
        }

        // Rotation loop: drops stale idle sockets, keeps active DCs warm, writes the minute summary.
        void Maintenance()
        {
            while (!stopEvt.WaitOne(5000))
            {
                DateTime now = DateTime.UtcNow;
                List<RawWs> stale = new List<RawWs>();
                List<int> dcs;
                lock (sync)
                {
                    foreach (Queue<RawWs> q in idle.Values)
                    {
                        int n = q.Count;
                        for (int i = 0; i < n; i++)
                        {
                            RawWs w = q.Dequeue();
                            if (w.IsStale(now, PoolMaxAge)) stale.Add(w); else q.Enqueue(w);
                        }
                    }
                    dcs = new List<int>(lastUse.Keys);
                }
                foreach (RawWs w in stale) w.Close();
                foreach (int dc in dcs) ScheduleRefill(dc);
                if (now >= nextStats)
                {
                    nextStats = now.AddSeconds(60);
                    int c, w2, f, b;
                    lock (sync)
                    {
                        c = statConn; w2 = statWs; f = statFail; b = statBad;
                        statConn = statWs = statFail = statBad = 0;
                    }
                    if (c > 0)
                        L("за минуту соединений: " + c + " (через Worker " + w2 + (f > 0 ? ", без связи " + f : "") + (b > 0 ? ", неверный секрет " + b : "") + ").");
                }
            }
        }

        // ---- per-connection handling (tg_ws_proxy.py _handle_client) ----

        static void ReadExact(Stream s, byte[] buf, int len)
        {
            int got = 0;
            while (got < len)
            {
                int n = s.Read(buf, got, len - got);
                if (n <= 0) throw new EndOfStreamException();
                got += n;
            }
        }

        static byte[] Sha256Of(byte[] a, int off, int len, byte[] b)
        {
            byte[] buf = new byte[len + b.Length];
            Buffer.BlockCopy(a, off, buf, 0, len);
            Buffer.BlockCopy(b, 0, buf, len, b.Length);
            using (SHA256 sha = SHA256.Create()) return sha.ComputeHash(buf);
        }

        static uint ReadU32(byte[] b, int off) { return (uint)(b[off] | (b[off + 1] << 8) | (b[off + 2] << 16) | (b[off + 3] << 24)); }

        // Random 64-byte init that cannot be mistaken for another protocol (utils.py RESERVED_*).
        public static byte[] RandomInit()
        {
            byte[] r = new byte[HandshakeLen];
            while (true)
            {
                Rng.GetBytes(r);
                if (r[0] == 0xEF) continue;
                uint start = (uint)((r[0] << 24) | (r[1] << 16) | (r[2] << 8) | r[3]);
                if (start == 0x48454144 || start == 0x504F5354 || start == 0x47455420 || start == 0xEEEEEEEE ||
                    start == 0xDDDDDDDD || start == 0x16030102 || start == 0x4F505449) continue;
                if (r[4] == 0 && r[5] == 0 && r[6] == 0 && r[7] == 0) continue;
                return r;
            }
        }

        // _generate_relay_init: plain obfuscated2 init (no secret) with the client's proto tag and DC index.
        static byte[] RelayInit(byte[] protoTag, int dcIdx)
        {
            byte[] rnd = RandomInit();
            byte[] enc = (byte[])rnd.Clone();
            using (AesCtr c = new AesCtr(rnd, SkipLen, rnd, SkipLen + PrekeyLen)) c.Apply(enc, 0, HandshakeLen);
            byte[] tail = new byte[8];
            Buffer.BlockCopy(protoTag, 0, tail, 0, 4);
            tail[4] = (byte)(dcIdx & 0xFF);
            tail[5] = (byte)((dcIdx >> 8) & 0xFF);
            byte[] r2 = new byte[2];
            Rng.GetBytes(r2);
            tail[6] = r2[0];
            tail[7] = r2[1];
            byte[] result = (byte[])rnd.Clone();
            for (int i = 0; i < 8; i++) result[ProtoTagPos + i] = (byte)(tail[i] ^ enc[ProtoTagPos + i] ^ rnd[ProtoTagPos + i]);
            return result;
        }

        sealed class Ctx
        {
            public AesCtr CltDec, CltEnc, TgEnc, TgDec;
            public void Dispose() { CltDec.Dispose(); CltEnc.Dispose(); TgEnc.Dispose(); TgDec.Dispose(); }
        }

        // _build_crypto_ctx
        Ctx BuildCtx(byte[] hs, byte[] relay)
        {
            Ctx x = new Ctx();
            x.CltDec = new AesCtr(Sha256Of(hs, SkipLen, PrekeyLen, secret), 0, hs, SkipLen + PrekeyLen);
            byte[] rev = new byte[PrekeyLen + IvLen];
            for (int i = 0; i < rev.Length; i++) rev[i] = hs[SkipLen + PrekeyLen + IvLen - 1 - i];
            x.CltEnc = new AesCtr(Sha256Of(rev, 0, PrekeyLen, secret), 0, rev, PrekeyLen);
            x.CltDec.Skip(HandshakeLen);

            x.TgEnc = new AesCtr(relay, SkipLen, relay, SkipLen + PrekeyLen);
            byte[] rrev = new byte[PrekeyLen + IvLen];
            for (int i = 0; i < rrev.Length; i++) rrev[i] = relay[SkipLen + PrekeyLen + IvLen - 1 - i];
            x.TgDec = new AesCtr(rrev, 0, rrev, PrekeyLen);
            x.TgEnc.Skip(HandshakeLen);
            return x;
        }

        void LogRouteOnce(string route, string text)
        {
            bool first;
            lock (sync) first = seenRoutes.Add(route);
            if (first) L(text);
        }

        void HandleClient(TcpClient c)
        {
            Ctx ctx = null;
            try
            {
                SetSockOpts(c);
                NetworkStream cs = c.GetStream();
                byte[] hs = new byte[HandshakeLen];
                c.ReceiveTimeout = 10000;
                ReadExact(cs, hs, HandshakeLen);
                c.ReceiveTimeout = 0;

                // _try_handshake
                byte[] dec = (byte[])hs.Clone();
                using (AesCtr d = new AesCtr(Sha256Of(hs, SkipLen, PrekeyLen, secret), 0, hs, SkipLen + PrekeyLen)) d.Apply(dec, 0, HandshakeLen);
                uint tag = ReadU32(dec, ProtoTagPos);
                if (tag != ProtoAbridged && tag != ProtoIntermediate && tag != ProtoPadded)
                {
                    bool first;
                    lock (sync) { statBad++; first = seenRoutes.Add("bad"); }
                    if (first) L("неверное рукопожатие (другой секрет или протокол). Удалите прокси в Telegram и подключите заново.");
                    byte[] sink = new byte[4096];
                    while (cs.Read(sink, 0, sink.Length) > 0) { }
                    return;
                }
                short dcIdx = (short)(dec[DcIdxPos] | (dec[DcIdxPos + 1] << 8));
                int dc = Math.Abs((int)dcIdx);
                bool media = dcIdx < 0;
                if (dc >= 10000)
                {
                    LogRouteOnce("test", "тестовые серверы Telegram через этот прокси не работают, соединение закрыто.");
                    return;
                }
                string ip;
                if (!DcIps.TryGetValue(dc, out ip))
                {
                    lock (sync) statFail++;
                    LogRouteOnce("unknown|" + dc, "DC" + dc + ": неизвестный дата-центр, соединение закрыто.");
                    return;
                }
                byte[] protoTag = new byte[4];
                Buffer.BlockCopy(dec, ProtoTagPos, protoTag, 0, 4);

                byte[] relay = RelayInit(protoTag, media ? -dc : dc);
                ctx = BuildCtx(hs, relay);

                RawWs ws = PoolGet(dc);
                if (ws == null) ws = ConnectWorker(dc, ip);
                if (ws == null)
                {
                    lock (sync) statFail++;
                    LogRouteOnce("fail|" + dc + "|" + media, DcTag(dc, media) + ": нет связи с Telegram через Cloudflare Worker.");
                    return;
                }
                lock (sync)
                {
                    statWs++;
                    if (stopping) { ws.Close(); return; }
                    sessions.Add(ws);
                }
                LogRouteOnce("ws|" + dc + "|" + media, DcTag(dc, media) + " -> " + ws.Host + ".");
                try
                {
                    ws.Send(relay);
                    BridgeWs(c, cs, ws, ctx, new MsgSplitter(tag));
                }
                finally
                {
                    lock (sync) sessions.Remove(ws);
                    ws.Close();
                }
            }
            catch (Exception) { } // client gone, timeouts, shutdown: not worth a log line each
            finally
            {
                lock (sync) clients.Remove(c);
                try { c.Close(); } catch (Exception) { }
                if (ctx != null) ctx.Dispose();
            }
        }

        // bridge_ws_reencrypt: client -> decrypt -> encrypt -> WS frames; WS -> decrypt -> encrypt -> client.
        void BridgeWs(TcpClient c, NetworkStream cs, RawWs ws, Ctx ctx, MsgSplitter splitter)
        {
            Thread up = new Thread(delegate()
            {
                try
                {
                    byte[] buf = new byte[65536];
                    while (true)
                    {
                        int n = cs.Read(buf, 0, buf.Length);
                        if (n <= 0)
                        {
                            byte[] tail = splitter.Flush();
                            if (tail != null) ws.Send(tail);
                            break;
                        }
                        byte[] plain = new byte[n];
                        Buffer.BlockCopy(buf, 0, plain, 0, n);
                        ctx.CltDec.Apply(plain, 0, n);
                        byte[] chunk = (byte[])plain.Clone();
                        ctx.TgEnc.Apply(chunk, 0, n);
                        List<byte[]> parts = splitter.Split(chunk, plain);
                        if (parts.Count > 0) ws.SendBatch(parts);
                    }
                }
                catch (Exception) { }
                ws.Close();
                try { c.Close(); } catch (Exception) { }
            });
            up.IsBackground = true;
            up.Start();
            try
            {
                while (true)
                {
                    byte[] data = ws.Recv();
                    if (data == null) break;
                    ctx.TgDec.Apply(data, 0, data.Length);
                    ctx.CltEnc.Apply(data, 0, data.Length);
                    cs.Write(data, 0, data.Length);
                }
            }
            catch (Exception) { }
            ws.Close();
            try { c.Close(); } catch (Exception) { }
            up.Join(5000);
        }

        // ---- Telegram Web: CONNECT proxy for browsers (127.0.0.1 only, Telegram names only, raw bytes through the worker) ----

        // Throws SocketException (AddressAlreadyInUse) if the port is taken. Port 0 = any free port (self-test).
        public void StartWeb(int port)
        {
            TcpListener l = new TcpListener(IPAddress.Loopback, port);
            l.ExclusiveAddressUse = true;
            l.Start(128);
            webListener = l;
            WebPort = ((IPEndPoint)l.LocalEndpoint).Port;
            Thread t = new Thread(delegate() { WebAcceptLoop(l); });
            t.IsBackground = true;
            t.Name = "tgweb-accept";
            t.Start();
        }

        void WebAcceptLoop(TcpListener l)
        {
            while (!stopping)
            {
                TcpClient c;
                try { c = l.AcceptTcpClient(); }
                catch (Exception ex)
                {
                    if (stopping) return;
                    L("Web: ошибка приёма соединения: " + ex.Message);
                    Thread.Sleep(1000);
                    continue;
                }
                lock (sync)
                {
                    if (stopping) { try { c.Close(); } catch (Exception) { } return; }
                    clients.Add(c);
                }
                Thread t = new Thread(delegate() { HandleWeb(c); });
                t.IsBackground = true;
                t.Start();
            }
        }

        static void WebReply(Stream s, string status, string contentType, string body, bool head)
        {
            byte[] b = body == null ? new byte[0] : Encoding.UTF8.GetBytes(body);
            StringBuilder h = new StringBuilder();
            h.Append("HTTP/1.1 ").Append(status).Append("\r\n");
            if (contentType != null) h.Append("Content-Type: ").Append(contentType).Append("\r\n");
            h.Append("Cache-Control: no-cache\r\nContent-Length: ").Append(b.Length).Append("\r\nConnection: close\r\n\r\n");
            byte[] hb = Encoding.ASCII.GetBytes(h.ToString());
            s.Write(hb, 0, hb.Length);
            if (!head && b.Length > 0) s.Write(b, 0, b.Length);
            s.Flush();
        }

        static int HeaderEnd(byte[] buf, int len)
        {
            for (int i = 3; i < len; i++)
                if (buf[i] == '\n' && buf[i - 1] == '\r' && buf[i - 2] == '\n' && buf[i - 3] == '\r') return i + 1;
            return -1;
        }

        void HandleWeb(TcpClient c)
        {
            try
            {
                SetSockOpts(c);
                NetworkStream cs = c.GetStream();
                c.ReceiveTimeout = 10000;
                byte[] buf = new byte[16384];
                int len = 0, end = -1;
                while (end < 0)
                {
                    if (len >= buf.Length) { WebReply(cs, "431 Request Header Fields Too Large", null, null, false); return; }
                    int n = cs.Read(buf, len, buf.Length - len);
                    if (n <= 0) return;
                    len += n;
                    end = HeaderEnd(buf, len);
                }
                c.ReceiveTimeout = 0;
                string line = Encoding.ASCII.GetString(buf, 0, end).Split('\n')[0].Trim();
                string[] parts = line.Split(' ');
                if (parts.Length < 2) { WebReply(cs, "400 Bad Request", null, null, false); return; }
                string method = parts[0].ToUpperInvariant(), target = parts[1];

                if (method == "GET" || method == "HEAD")
                {
                    int q = target.IndexOf('?');
                    string path = q >= 0 ? target.Substring(0, q) : target;
                    if (path == "/proxy.pac" || path == "/wpad.dat")
                        WebReply(cs, "200 OK", "application/x-ns-proxy-autoconfig", Core.TgWebPacScript(WebPort), method == "HEAD");
                    else WebReply(cs, "404 Not Found", null, null, method == "HEAD");
                    return;
                }
                if (method != "CONNECT") { WebReply(cs, "405 Method Not Allowed", null, null, false); return; }

                int ci = target.LastIndexOf(':');
                int port;
                if (ci <= 0 || !int.TryParse(target.Substring(ci + 1), out port)) { WebReply(cs, "400 Bad Request", null, null, false); return; }
                string host = target.Substring(0, ci).ToLowerInvariant();
                if (port != 443 || !Core.TgWebAllowed(host))
                {
                    LogRouteOnce("webdeny|" + host + ":" + port, "Web: " + host + ":" + port + " отклонён (разрешены только имена Telegram, порт 443).");
                    WebReply(cs, "403 Forbidden", null, null, false);
                    return;
                }

                RawWs ws = ConnectWorkerPath("/apiws?dst=" + host);
                if (ws == null)
                {
                    LogRouteOnce("webfail", "Web: нет связи с Telegram через Cloudflare Worker.");
                    WebReply(cs, "502 Bad Gateway", null, null, false);
                    return;
                }
                lock (sync)
                {
                    statWs++;
                    if (stopping) { ws.Close(); return; }
                    sessions.Add(ws);
                }
                LogRouteOnce("webws|" + host, "Web: " + host + " -> " + ws.Host + ".");
                try
                {
                    byte[] ok = Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection established\r\n\r\n");
                    cs.Write(ok, 0, ok.Length);
                    if (len > end)
                    {
                        byte[] extra = new byte[len - end];
                        Buffer.BlockCopy(buf, end, extra, 0, extra.Length);
                        ws.Send(extra);
                    }
                    BridgeRaw(c, cs, ws);
                }
                finally
                {
                    lock (sync) sessions.Remove(ws);
                    ws.Close();
                }
            }
            catch (Exception) { }
            finally
            {
                lock (sync) clients.Remove(c);
                try { c.Close(); } catch (Exception) { }
            }
        }

        // Browser TLS is end to end with Telegram: the bytes are only carried, never decrypted.
        void BridgeRaw(TcpClient c, NetworkStream cs, RawWs ws)
        {
            Thread up = new Thread(delegate()
            {
                try
                {
                    byte[] buf = new byte[65536];
                    while (true)
                    {
                        int n = cs.Read(buf, 0, buf.Length);
                        if (n <= 0) break;
                        byte[] chunk = new byte[n];
                        Buffer.BlockCopy(buf, 0, chunk, 0, n);
                        ws.Send(chunk);
                    }
                }
                catch (Exception) { }
                ws.Close();
                try { c.Close(); } catch (Exception) { }
            });
            up.IsBackground = true;
            up.Start();
            try
            {
                while (true)
                {
                    byte[] data = ws.Recv();
                    if (data == null) break;
                    cs.Write(data, 0, data.Length);
                }
            }
            catch (Exception) { }
            ws.Close();
            try { c.Close(); } catch (Exception) { }
            up.Join(5000);
        }

        static string ReadHead(Stream s)
        {
            StringBuilder sb = new StringBuilder();
            byte[] one = new byte[1];
            while (sb.Length < 8192)
            {
                if (s.Read(one, 0, 1) <= 0) break;
                sb.Append((char)one[0]);
                int n = sb.Length;
                if (n >= 4 && sb[n - 1] == '\n' && sb[n - 2] == '\r' && sb[n - 3] == '\n' && sb[n - 4] == '\r') break;
            }
            return sb.ToString();
        }

        static string HttpGetAll(int port, string path)
        {
            using (TcpClient c = new TcpClient())
            {
                c.Connect(IPAddress.Loopback, port);
                c.ReceiveTimeout = 15000;
                NetworkStream s = c.GetStream();
                byte[] req = Encoding.ASCII.GetBytes("GET " + path + " HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
                s.Write(req, 0, req.Length);
                MemoryStream ms = new MemoryStream();
                byte[] b = new byte[4096];
                int n;
                while ((n = s.Read(b, 0, b.Length)) > 0) ms.Write(b, 0, n);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        // Opens CONNECT to target on the web proxy; returns the first response line, leaves the stream for the caller.
        static string WebConnect(NetworkStream s, string target)
        {
            byte[] req = Encoding.ASCII.GetBytes("CONNECT " + target + " HTTP/1.1\r\nHost: " + target + "\r\n\r\n");
            s.Write(req, 0, req.Length);
            return ReadHead(s).Split('\n')[0].Trim();
        }

        // Real browser path: PAC, a refused name, then CONNECT web.telegram.org:443 with a TLS handshake and GET / over it. Registry is not touched.
        static bool WebSelfTest(TgProxy p, Action<string> outp)
        {
            bool ok = true;
            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                p.StartWeb(0);
                int port = p.WebPort;
                outp("Web-прокси для браузера слушает 127.0.0.1:" + port);
                string pac = HttpGetAll(port, "/proxy.pac");
                if (pac.Contains("200 OK") && pac.Contains("application/x-ns-proxy-autoconfig") && pac.Contains("telegram.org") && pac.Contains("PROXY 127.0.0.1:" + port))
                    outp("OK   PAC отдаётся и содержит telegram.org");
                else { ok = false; outp("FAIL PAC не отдаётся или без telegram.org"); }

                using (TcpClient c = new TcpClient())
                {
                    c.Connect(IPAddress.Loopback, port);
                    c.ReceiveTimeout = 15000;
                    string st = WebConnect(c.GetStream(), "example.com:443");
                    if (st.Contains(" 403")) outp("OK   CONNECT example.com:443 отклонён (403)");
                    else { ok = false; outp("FAIL CONNECT example.com:443 -> " + st + ", ожидался 403"); }
                }

                using (TcpClient c = new TcpClient())
                {
                    c.Connect(IPAddress.Loopback, port);
                    c.ReceiveTimeout = 30000;
                    c.SendTimeout = 30000;
                    NetworkStream ns = c.GetStream();
                    string st = WebConnect(ns, "web.telegram.org:443");
                    if (!st.Contains(" 200")) { ok = false; outp("FAIL CONNECT web.telegram.org:443 -> " + st); }
                    else
                    {
                        using (SslStream ssl = new SslStream(ns, false))
                        {
                            ssl.ReadTimeout = 30000;
                            ssl.AuthenticateAsClient("web.telegram.org", null, System.Security.Authentication.SslProtocols.Tls12, false);
                            byte[] req = Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: web.telegram.org\r\nUser-Agent: ZapretGUI-selftest\r\nConnection: close\r\n\r\n");
                            ssl.Write(req, 0, req.Length);
                            string first = ReadHead(ssl).Split('\n')[0].Trim();
                            if (first.StartsWith("HTTP/1.1 200") || first.StartsWith("HTTP/1.1 30") || first.StartsWith("HTTP/2 "))
                                outp("OK   TLS через CONNECT до web.telegram.org: " + first + " за " + sw.ElapsedMilliseconds + " мс");
                            else { ok = false; outp("FAIL TLS через CONNECT до web.telegram.org: ответ \"" + first + "\""); }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ok = false;
                outp("FAIL Web-прокси: " + ex.GetType().Name + ": " + ex.Message);
            }
            return ok;
        }

        // ---- ZapretGUI.exe --tgproxy-selftest ----

        // 1) every worker opens a WebSocket to DC 1-5 (101), 2) the worker refuses dst=example.com (403),
        // 3) end to end: the proxy on a free port with a random secret, a client like Telegram Desktop (obfuscated2,
        // dd secret) sends req_pq_multi to each DC and expects resPQ. 0 = OK, 1 = FAIL.
        // Local throughput of the proxy's own code: AES-CTR and WebSocket framing over loopback TCP (no network).
        static void Bench(Action<string> outp)
        {
            const int Chunk = 64 * 1024, Total = 64 * 1024 * 1024;
            byte[] key = new byte[64];
            Rng.GetBytes(key);
            byte[] buf = new byte[Chunk];
            Stopwatch sw = Stopwatch.StartNew();
            using (AesCtr a = new AesCtr(key, 0, key, 32))
                for (int done = 0; done < Total; done += Chunk) a.Apply(buf, 0, Chunk);
            outp("Скорость AES-CTR: " + Mbps(Total, sw) + " МБ/с");
            // the same with small reads, as Telegram sends them
            sw = Stopwatch.StartNew();
            using (AesCtr a = new AesCtr(key, 0, key, 32))
                for (int done = 0; done < Total / 8; done += 1024) a.Apply(buf, 0, 1024);
            outp("Скорость AES-CTR кусками по 1 КБ: " + Mbps(Total / 8, sw) + " МБ/с");

            TcpListener l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            // download: the server sends unmasked binary frames, RawWs.Recv reads them
            Thread srv = new Thread(delegate()
            {
                using (TcpClient sc = l.AcceptTcpClient())
                {
                    SetSockOpts(sc);
                    NetworkStream ns = sc.GetStream();
                    byte[] f = new byte[10 + Chunk]; // 64-bit length form, Chunk = 0x010000
                    f[0] = 0x82; f[1] = 127; f[7] = 1;
                    for (int done = 0; done < Total; done += Chunk) ns.Write(f, 0, f.Length);
                    byte[] sink = new byte[Chunk];
                    long got = 0;
                    int n;
                    while ((n = ns.Read(sink, 0, sink.Length)) > 0) got += n; // upload phase
                }
            });
            srv.IsBackground = true;
            srv.Start();
            using (TcpClient c = new TcpClient())
            {
                c.Connect(IPAddress.Loopback, port);
                SetSockOpts(c);
                RawWs ws = ForBenchWs(c);
                sw = Stopwatch.StartNew();
                long recv = 0;
                while (recv < Total) { byte[] m = ws.Recv(); if (m == null) break; recv += m.Length; }
                outp("Скорость WebSocket (приём, loopback): " + Mbps(recv, sw) + " МБ/с");
                sw = Stopwatch.StartNew();
                byte[] part = new byte[16 * 1024];
                for (int done = 0; done < Total / 2; done += part.Length) ws.Send(part);
                outp("Скорость WebSocket (отправка кадрами по 16 КБ, loopback): " + Mbps(Total / 2, sw) + " МБ/с");
                c.Close();
            }
            srv.Join(5000);
            l.Stop();
        }

        static RawWs ForBenchWs(TcpClient c) { return RawWs.ForBench(c); }

        static string Mbps(long bytes, Stopwatch sw)
        {
            double s = Math.Max(sw.Elapsed.TotalSeconds, 0.001);
            return (bytes / 1048576.0 / s).ToString("0");
        }

        public static int SelfTest(List<string> workers, Action<string> outp)
        {
            int fails = 0;
            try { Bench(outp); } catch (Exception ex) { outp("Замер скорости не удался: " + ex.Message); }
            outp("Cloudflare Worker: " + string.Join(", ", workers.ToArray()));
            foreach (string w in workers)
            {
                for (int dc = 1; dc <= 5; dc++)
                {
                    Stopwatch sw = Stopwatch.StartNew();
                    try
                    {
                        RawWs ws = RawWs.Connect(w, WorkerPath(DcIps[dc], dc), ConnectTimeoutMs);
                        ws.Close();
                        outp("OK   " + w + " DC" + dc + " (" + DcIps[dc] + "): 101 за " + sw.ElapsedMilliseconds + " мс");
                    }
                    catch (Exception ex)
                    {
                        fails++;
                        outp("FAIL " + w + " DC" + dc + " (" + DcIps[dc] + "): " + ex.GetType().Name + ": " + ex.Message);
                    }
                }
                // connection setup time decides how fast Telegram opens new (media) connections
                List<long> times = new List<long>();
                List<string> parts = new List<string>();
                for (int i = 0; i < 10; i++)
                {
                    Stopwatch sw = Stopwatch.StartNew();
                    RawWs.LastTiming = null;
                    try { RawWs.Connect(w, WorkerPath(DcIps[2], 2), ConnectTimeoutMs).Close(); times.Add(sw.ElapsedMilliseconds); }
                    catch (Exception) { times.Add(-1); }
                    parts.Add(RawWs.LastTiming ?? "ошибка");
                }
                times.Sort();
                outp("Открытие WebSocket к DC2 (10 раз), мс: медиана " + times[5] + ", максимум " + times[9] + "; dns/tcp/tls/ws: " + string.Join(" ", parts.ToArray()));
                times.Clear();
                for (int i = 0; i < 10; i++)
                {
                    Stopwatch sw = Stopwatch.StartNew();
                    try { RawWs.ConnectHedged(w, WorkerPath(DcIps[2], 2), ConnectTimeoutMs, HedgeMs).Close(); times.Add(sw.ElapsedMilliseconds); }
                    catch (Exception) { times.Add(-1); }
                }
                times.Sort();
                outp("То же с параллельной второй попыткой через " + HedgeMs + " мс: медиана " + times[5] + ", максимум " + times[9]);
                try
                {
                    RawWs ws = RawWs.Connect(w, "/apiws?dst=example.com&dc=2", ConnectTimeoutMs);
                    ws.Close();
                    fails++;
                    outp("FAIL " + w + ": dst=example.com не отклонён (101), Worker пропускает чужие адреса");
                }
                catch (WsHandshakeException ex)
                {
                    if (ex.Status == 403) outp("OK   " + w + ": dst=example.com отклонён (403)");
                    else { fails++; outp("FAIL " + w + ": dst=example.com -> HTTP " + ex.Status + ", ожидался 403"); }
                }
                catch (Exception ex)
                {
                    fails++;
                    outp("FAIL " + w + ": dst=example.com: " + ex.GetType().Name + ": " + ex.Message);
                }
            }

            byte[] secret = new byte[16];
            Rng.GetBytes(secret);
            TgProxy p = new TgProxy(secret, 0, workers, outp);
            try
            {
                p.Start();
                outp("Прокси слушает 127.0.0.1:" + p.Port);
                for (int dc = 1; dc <= 5; dc++)
                    if (!EndToEnd(p.Port, secret, dc, outp)) fails++;
                // the first DC2 connection left a warm socket in the pool: the next one must go through it
                Thread.Sleep(3000);
                int hits;
                lock (p.sync) hits = p.poolHits;
                if (!EndToEnd(p.Port, secret, 2, outp)) fails++;
                lock (p.sync) hits = p.poolHits - hits;
                if (hits > 0) outp("OK   повторное соединение с DC2 взято из пула");
                else { fails++; outp("FAIL повторное соединение с DC2 не взято из пула"); }
                if (!WebSelfTest(p, outp)) fails++;
            }
            catch (Exception ex)
            {
                fails++;
                outp("FAIL прокси: " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                p.Stop();
            }
            outp(fails == 0 ? "ИТОГ: OK" : "ИТОГ: FAIL, ошибок " + fails);
            return fails == 0 ? 0 : 1;
        }

        static bool EndToEnd(int port, byte[] secret, int dc, Action<string> outp)
        {
            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                using (TcpClient c = new TcpClient())
                {
                    c.Connect(IPAddress.Loopback, port);
                    c.ReceiveTimeout = 30000;
                    NetworkStream s = c.GetStream();

                    byte[] hs = RandomInit();
                    hs[56] = hs[57] = hs[58] = hs[59] = 0xDD; // padded intermediate
                    hs[60] = (byte)dc; hs[61] = 0;
                    using (AesCtr enc = new AesCtr(Sha256Of(hs, SkipLen, PrekeyLen, secret), 0, hs, SkipLen + PrekeyLen))
                    {
                        byte[] encHs = (byte[])hs.Clone();
                        enc.Apply(encHs, 0, HandshakeLen);
                        byte[] init = (byte[])hs.Clone();
                        Buffer.BlockCopy(encHs, ProtoTagPos, init, ProtoTagPos, 8);
                        byte[] rev = new byte[PrekeyLen + IvLen];
                        for (int i = 0; i < rev.Length; i++) rev[i] = hs[SkipLen + PrekeyLen + IvLen - 1 - i];
                        using (AesCtr dec = new AesCtr(Sha256Of(rev, 0, PrekeyLen, secret), 0, rev, PrekeyLen))
                        {
                            s.Write(init, 0, init.Length);

                            // unencrypted message: auth_key_id 0, msg_id, length 20, req_pq_multi#be7e8ef1 nonce:int128
                            byte[] msg = new byte[40];
                            TimeSpan now = DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                            long msgId = ((long)now.TotalSeconds << 32) | ((long)((now.TotalSeconds % 1) * 4294967296.0) & 0xFFFFFFFC);
                            for (int i = 0; i < 8; i++) msg[8 + i] = (byte)(msgId >> (8 * i));
                            msg[16] = 20;
                            uint ctor = 0xbe7e8ef1;
                            for (int i = 0; i < 4; i++) msg[20 + i] = (byte)(ctor >> (8 * i));
                            byte[] nonce = new byte[16];
                            Rng.GetBytes(nonce);
                            Buffer.BlockCopy(nonce, 0, msg, 24, 16);
                            byte[] padB = new byte[1];
                            Rng.GetBytes(padB);
                            int pad = padB[0] % 16;
                            int plen = msg.Length + pad;
                            byte[] pkt = new byte[4 + plen];
                            for (int i = 0; i < 4; i++) pkt[i] = (byte)(plen >> (8 * i));
                            Buffer.BlockCopy(msg, 0, pkt, 4, msg.Length);
                            if (pad > 0) { byte[] pd = new byte[pad]; Rng.GetBytes(pd); Buffer.BlockCopy(pd, 0, pkt, 4 + msg.Length, pad); }
                            enc.Apply(pkt, 0, pkt.Length);
                            s.Write(pkt, 0, pkt.Length);

                            byte[] lb = new byte[4];
                            ReadExact(s, lb, 4);
                            dec.Apply(lb, 0, 4);
                            int rlen = (int)(ReadU32(lb, 0) & 0x7FFFFFFF);
                            if (rlen < 24 || rlen > 65536) throw new IOException("неожиданная длина ответа " + rlen);
                            byte[] resp = new byte[rlen];
                            ReadExact(s, resp, rlen);
                            dec.Apply(resp, 0, rlen);
                            uint rc = ReadU32(resp, 20);
                            bool authZero = true;
                            for (int i = 0; i < 8; i++) if (resp[i] != 0) authZero = false;
                            bool nonceOk = true;
                            for (int i = 0; i < 16 && 24 + i < rlen; i++) if (resp[24 + i] != nonce[i]) nonceOk = false;
                            if (authZero && rc == 0x05162463 && nonceOk)
                            {
                                outp("OK   через прокси: resPQ от DC" + dc + " за " + sw.ElapsedMilliseconds + " мс (" + rlen + " байт)");
                                return true;
                            }
                            outp("FAIL через прокси DC" + dc + ": ответ не resPQ (конструктор 0x" + rc.ToString("x8") + ", nonce " + (nonceOk ? "совпал" : "не совпал") + ")");
                            return false;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                outp("FAIL через прокси DC" + dc + ": " + ex.GetType().Name + ": " + ex.Message + " (" + sw.ElapsedMilliseconds + " мс)");
                return false;
            }
        }
    }

    static class Program
    {
        // Hidden self-check: parses every general*.bat in Core.Root (--root <dir> overrides it) and writes
        // the result to parse-check.txt next to the exe (a WinExe has no console).
        static int ParseCheck()
        {
            StringBuilder o = new StringBuilder();
            int fails = 0;
            foreach (Strategy s in Core.LoadStrategies())
            {
                string problem, exeName = null;
                string args = null;
                try { args = Core.ParseBat(Path.Combine(Core.Root, s.FileName), out problem, out exeName); }
                catch (Exception ex) { problem = ex.Message; }
                if (args == null || problem != null) { fails++; o.AppendLine("FAIL " + s.FileName + ": " + problem); }
                else o.AppendLine("OK " + s.FileName + " " + args.Split(' ').Length + " " + exeName + (args.IndexOf('%') < 0 ? "" : " LEFTOVER-PCT"));
            }
            File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "parse-check.txt"), o.ToString(), new UTF8Encoding(false));
            return fails;
        }

        [STAThread]
        static int Main(string[] argv)
        {
            Core.Root = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');

            for (int i = 0; i + 1 < argv.Length; i++)
                if (argv[i] == "--root") Core.Root = argv[i + 1].TrimEnd('\\');
            foreach (string a in argv)
                if (a == "--parse-check") return ParseCheck();
            foreach (string a in argv)
                if (a == "--cleanup") return CleanupMode.Run();
            foreach (string a in argv)
                if (a == "--tgproxy-selftest") return TgSelfTestMain();
            for (int i = 0; i + 1 < argv.Length; i++)
                if (argv[i] == "--icon-preview") return AppIcons.Preview(argv[i + 1]);
                else if (argv[i] == "--write-ico") return AppIcons.WriteIco(argv[i + 1]);

            bool tray = false, afterUpdate = false, resume = false;
            int waitPid = 0;
            for (int i = 0; i < argv.Length; i++)
            {
                if (argv[i] == "--tray") tray = true;
                else if (argv[i] == "--after-update") afterUpdate = true;
                else if (argv[i] == "--resume") resume = true;
                else if (argv[i] == "--wait-pid" && i + 1 < argv.Length) int.TryParse(argv[++i], out waitPid);
            }

            // Started by the updater: let the old instance finish exiting before taking the single-instance mutex.
            if (waitPid > 0)
            {
                try
                {
                    using (Process old = Process.GetProcessById(waitPid)) old.WaitForExit(30000);
                }
                catch (Exception) { }
            }

            bool createdNew;
#if PREVIEW
            Mutex mutex = new Mutex(true, MutexNameStatic + "_Preview", out createdNew);
            EventWaitHandle evt = new EventWaitHandle(false, EventResetMode.AutoReset, "ZapretGUI_ShowWindow_Event_Preview");
#else
            Mutex mutex = new Mutex(true, MutexNameStatic, out createdNew);
            EventWaitHandle evt = new EventWaitHandle(false, EventResetMode.AutoReset, "ZapretGUI_ShowWindow_Event");
#endif
            if (!createdNew)
            {
                evt.Set();
                return 0;
            }

#if !PREVIEW
            Updater.CleanOld(Core.Root);
#endif

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                MainForm form = new MainForm(evt, tray, afterUpdate, resume);
#if PREVIEW
                foreach (string a in argv)
                    if (a.StartsWith("--tab=")) form.PreviewTab(int.Parse(a.Substring(6)));
                foreach (string a in argv)
                    if (a.StartsWith("--size=")) { string[] wh = a.Substring(7).Split('x'); form.PreviewSize(int.Parse(wh[0]), int.Parse(wh[1])); }
#endif
                Application.Run(form);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Критическая ошибка: " + ex.Message, "Zapret GUI", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            GC.KeepAlive(mutex);
            return 0;
        }

        const string MutexNameStatic = "ZapretGUI_SingleInstance_Mutex";

        [DllImport("kernel32.dll")]
        static extern bool AttachConsole(int pid);

        [DllImport("kernel32.dll")]
        static extern IntPtr GetStdHandle(int n);

        // Hidden --tgproxy-selftest: checks the Cloudflare Worker and the built-in Telegram proxy end to end.
        // Prints to stdout and tgproxy-selftest.txt next to the exe, exit code 0 = OK, 1 = FAIL. Changes nothing on the system.
        static int TgSelfTestMain()
        {
            IntPtr h = GetStdHandle(-11);
            if (h == IntPtr.Zero || h == new IntPtr(-1)) AttachConsole(-1); // started from cmd without redirection
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch (Exception) { }
            StringBuilder o = new StringBuilder();
            object sync = new object();
            int rc = TgProxy.SelfTest(Core.TgWorkers(Core.LoadIni()), delegate(string m)
            {
                string line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + m;
                lock (sync)
                {
                    o.AppendLine(line);
                    try { Console.WriteLine(line); } catch (Exception) { }
                }
            });
            try { Console.Out.Flush(); } catch (Exception) { }
            try { File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tgproxy-selftest.txt"), o.ToString(), new UTF8Encoding(false)); }
            catch (Exception) { }
            return rc;
        }
    }
}
