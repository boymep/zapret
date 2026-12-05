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

        // ---------- остатки удалённых функций (VPN через WARP, встроенный и внешний прокси Telegram) ----------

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
                    string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AmneziaWG\amneziawg.exe");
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
            // Остатки удалённых функций (VPN, Telegram-прокси): тихо, в фоне.
            ThreadPool.QueueUserWorkItem(delegate { try { Core.RemoveLegacyVpn(delegate(string s) { Log(s); }); } catch (Exception) { } });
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
                d.Remove("gamefilter"); d.Remove("tgEnabled"); d.Remove("tgSecret"); d.Remove("ytEnabled"); d.Remove("tgWebEnabled");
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
    }
}
