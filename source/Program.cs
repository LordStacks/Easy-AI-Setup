// AI Installer. Plain C# 5 / .NET Framework, so build.cmd can compile it with
// the compiler that ships inside Windows. No downloads needed.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Dict = System.Collections.Generic.Dictionary<string, object>;

[assembly: AssemblyTitle("AI Installer")]
[assembly: AssemblyProduct("AI Installer")]
[assembly: AssemblyVersion("4.0.0.0")]

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (o, e) => Store.Log("Crash: " + e.ExceptionObject);
        AppDomain.CurrentDomain.ProcessExit += (o, e) => Store.Log("Closed.");
        try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }
        if (args.Length > 0 && args[0] == "--admin") return Admin.Run(args);
        if (args.Length > 0 && args[0] == "--startup") return Admin.Startup();
        bool noWindow = args.Contains("--no-window");
        bool first;
        using (var mutex = new Mutex(true, "AIInstaller", out first))
        {
            if (!first)
            {
                string f = Path.Combine(Store.Dir, "running.txt");
                if (File.Exists(f))
                {
                    string url = File.ReadAllText(f).Trim(); var at = url.Split(new[] { "/#" }, StringSplitOptions.None);
                    // Still running in the background: opening it again counts as a launch, so it looks for updates too.
                    try { using (var w = new WebClient()) { w.Proxy = null; w.Headers["x-token"] = at[1]; w.UploadString(at[0] + "/api/check", "{}"); } } catch { }
                    Ui.Open(url);
                }
                return 0;
            }
            try { Server.Run(noWindow); return 0; }
            catch (Exception ex)
            {
                Store.Log("Fatal: " + ex);
                if (!noWindow) MessageBoxW(IntPtr.Zero, "AI Installer could not start.\n\n" + ex.Message, "AI Installer", 0x10);
                return 1;
            }
        }
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr h, string t, string c, uint type);
}

// ------------------------------------------------------------------ storage

static class Store
{
    public static readonly string Dir = MakeDir();
    static readonly object gate = new object();
    static string MakeDir()
    {
        string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI Installer");
        Directory.CreateDirectory(d);
        return d;
    }
    public static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; }
    public static Dict Load()
    {
        lock (gate)
        {
            try { return Json().Deserialize<Dict>(File.ReadAllText(Path.Combine(Dir, "settings.json"))) ?? new Dict(); }
            catch { return new Dict(); }
        }
    }
    public static void Set(string key, object value)
    {
        lock (gate)
        {
            var d = Load(); d[key] = value;
            string p = Path.Combine(Dir, "settings.json");
            File.WriteAllText(p + ".tmp", Json().Serialize(d));
            if (File.Exists(p)) File.Delete(p);
            File.Move(p + ".tmp", p);
        }
    }
    public static void Log(string line)
    {
        line = Private.Hide(line);
        lock (gate) { try { File.AppendAllText(Path.Combine(Dir, "install.log"), DateTime.Now.ToString("s") + "  " + line + Environment.NewLine); } catch { } }
    }
    public static string Resource(string name)
    {
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
        using (var r = new StreamReader(s, Encoding.UTF8)) return r.ReadToEnd();
    }
}

// ------------------------------------------------------------------ personal details

// Logins and your web address. Kept in memory until the app closes. Only if you tick the box are they
// also written to disk, encrypted by Windows so that only your Windows account can read them.
static class Private
{
    static readonly object gate = new object();
    static readonly string file = Path.Combine(Store.Dir, "private.dat");
    static readonly Dictionary<string, string> saved = Read();
    static readonly Dictionary<string, string> session = new Dictionary<string, string>(saved);

    static Dictionary<string, string> Read()
    {
        try
        {
            if (!File.Exists(file)) return new Dictionary<string, string>();
            var b = ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser);
            return Store.Json().Deserialize<Dictionary<string, string>>(Encoding.UTF8.GetString(b)) ?? new Dictionary<string, string>();
        }
        catch { return new Dictionary<string, string>(); }
    }
    // There is no unencrypted fallback. If Windows cannot encrypt, this throws and nothing is written.
    static void Write()
    {
        if (saved.Count == 0) { if (File.Exists(file)) File.Delete(file); return; }
        File.WriteAllBytes(file, ProtectedData.Protect(Encoding.UTF8.GetBytes(Store.Json().Serialize(saved)), null, DataProtectionScope.CurrentUser));
    }
    public static string Get(string key) { lock (gate) { string v; return session.TryGetValue(key, out v) ? v : null; } }
    public static void Set(string key, string value, bool remember)
    {
        lock (gate)
        {
            session[key] = value;
            if (remember) { saved[key] = value; Write(); }
            else if (saved.Remove(key)) Write();
        }
    }
    public static bool Saved(string key) { lock (gate) return saved.ContainsKey(key); }
    public static int SavedCount { get { lock (gate) return saved.Count; } }
    public static void Forget(string key) { lock (gate) { session.Remove(key); if (saved.Remove(key)) Write(); } }
    public static void ForgetAll() { lock (gate) { session.Clear(); saved.Clear(); Write(); } }
    // Keeps passwords and your web address out of the log file.
    public static string Hide(string line)
    {
        lock (gate) foreach (var v in session.Values) if (v.Length >= 6) line = line.Replace(v, "[hidden]");
        return line;
    }
    public static string Domain { get { return Get("domain") ?? ""; } }
}

// ------------------------------------------------------------------ processes

static class Sh
{
    public const string Distro = "Ubuntu";

    // Runs a program and hands each output line to onLine as it arrives.
    public static int Run(string exe, string args, Action<string> onLine, Action<Process> started, int timeoutMs)
    { return Run(exe, args, onLine, started, timeoutMs, null); }
    static int Run(string exe, string args, Action<string> onLine, Action<Process> started, int timeoutMs, string input)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        psi.EnvironmentVariables["WSL_UTF8"] = "1";
        string path = FreshPath();
        if (path != null) psi.EnvironmentVariables["PATH"] = path;
        using (var p = new Process { StartInfo = psi })
        {
            var gate = new object();
            p.Start();
            if (started != null) started(p);
            try { if (input != null) { var ib = Encoding.ASCII.GetBytes(input); p.StandardInput.BaseStream.Write(ib, 0, ib.Length); p.StandardInput.BaseStream.Flush(); } p.StandardInput.Close(); } catch { }
            var a = Pump(p.StandardOutput, onLine, gate);
            var b = Pump(p.StandardError, onLine, gate);
            if (timeoutMs > 0)
            {
                if (!p.WaitForExit(timeoutMs)) { Kill(p); return -999; }
            }
            else p.WaitForExit();
            a.Join(3000); b.Join(3000);
            return p.ExitCode;
        }
    }

    static Thread Pump(StreamReader r, Action<string> onLine, object gate)
    {
        var t = new Thread(() =>
        {
            var sb = new StringBuilder(); int c;
            try
            {
                while ((c = r.Read()) >= 0)
                {
                    if (c == '\r' || c == '\n') { Flush(sb, onLine, gate); }
                    else sb.Append((char)c);
                }
            }
            catch { }
            Flush(sb, onLine, gate);
        });
        t.IsBackground = true; t.Start(); return t;
    }
    static void Flush(StringBuilder sb, Action<string> onLine, object gate)
    {
        string s = Regex.Replace(sb.ToString(), "\x1b\\[[0-9;?]*[A-Za-z]|\0", "").TrimEnd(null);
        sb.Length = 0;
        if (s.Trim().Length == 0 || onLine == null) return;
        // A problem with one line must not stop the reading, or the program on the other end would hang.
        try { lock (gate) onLine(s); } catch (Exception ex) { Store.Log("Line: " + ex.Message); }
    }

    public static void Kill(Process p)
    {
        try
        {
            if (IsWindows) { using (var k = Process.Start(new ProcessStartInfo("taskkill", "/T /F /PID " + p.Id) { UseShellExecute = false, CreateNoWindow = true })) k.WaitForExit(8000); }
            else p.Kill();
        }
        catch { }
    }

    public static bool IsWindows { get { return Environment.OSVersion.Platform == PlatformID.Win32NT; } }

    // Programs installed a minute ago add themselves to PATH in the registry, not to this process.
    static string FreshPath()
    {
        if (!IsWindows) return null;
        try
        {
            string m = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.Machine) ?? "";
            string u = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? "";
            string extra = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin") + ";" +
                           Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm");
            return m + ";" + u + ";" + extra;
        }
        catch { return null; }
    }

    // The script is sent through the pipe rather than the command line, where other programs could see it.
    const string WslRun = "-d " + Distro + " -u root --exec bash -c \"f=$(mktemp); base64 -d > $f; setsid -w bash $f < /dev/null; c=$?; rm -f $f; exit $c\"";
    public static int Wsl(string script, Action<string> onLine, Action<Process> started, int timeoutMs)
    {
        return Run("wsl.exe", WslRun, onLine, started, timeoutMs, Convert.ToBase64String(Encoding.UTF8.GetBytes(script.Replace("\r", ""))));
    }
    public static string WslCapture(string script, int timeoutMs)
    {
        var sb = new StringBuilder();
        try { int c = Wsl(script, l => sb.AppendLine(l), null, timeoutMs); if (c == -999) return ""; } catch { return ""; }
        return sb.ToString();
    }
    public static bool WslReady()
    {
        try { return Run("wsl.exe", "-d " + Distro + " -u root --exec true", null, null, 60000) == 0; }
        catch { return false; }
    }
    public static int Cmd(string line, Action<string> onLine, Action<Process> started, int timeoutMs)
    {
        return Run("cmd.exe", "/d /c " + line, onLine, started, timeoutMs);
    }
    public static string CmdCapture(string line, int timeoutMs)
    {
        var sb = new StringBuilder();
        try { if (Cmd(line, l => sb.AppendLine(l), null, timeoutMs) == -999) return ""; } catch { return ""; }
        return sb.ToString();
    }
    public static bool Has(string program)
    {
        try { return Cmd("where " + program, null, null, 15000) == 0; } catch { return false; }
    }

    // WSL shuts Ubuntu down when nothing on the Windows side is using it, which also stops Docker.
    public static void KeepAlive()
    {
        try
        {
            if (WslCapture("pgrep -f '[s]leep 2147483000' >/dev/null && echo yes", 20000).Contains("yes")) return;
            Process.Start(new ProcessStartInfo("wsl.exe", "-d " + Distro + " -u root --exec sleep 2147483000") { UseShellExecute = false, CreateNoWindow = true });
        }
        catch { }
    }

    // Runs this program again with administrator rights for one fixed job, and relays its output.
    public static int Elevate(string job, Action<string> onLine)
    {
        string log = Path.Combine(Store.Dir, "admin-" + Guid.NewGuid().ToString("N") + ".log");
        File.WriteAllText(log, "");
        onLine("Windows will ask for permission. Choose Yes to continue.");
        try
        {
            using (var p = Process.Start(new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName, "--admin \"" + log + "\" " + job)
            { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden }))
            {
                long pos = 0; bool done;
                do { done = p.WaitForExit(500); pos = Tail(log, pos, onLine); } while (!done);
                return p.ExitCode;
            }
        }
        catch (System.ComponentModel.Win32Exception) { onLine("ERROR: Permission was not given, so nothing was changed."); return 1223; }
        finally { try { File.Delete(log); } catch { } }
    }
    static long Tail(string file, long pos, Action<string> onLine)
    {
        try
        {
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                fs.Seek(pos, SeekOrigin.Begin);
                string s = new StreamReader(fs, Encoding.UTF8).ReadToEnd();
                int cut = s.LastIndexOf('\n'); if (cut < 0) return pos;
                foreach (var l in s.Substring(0, cut).Split(new[] { '\n' })) if (l.Trim().Length > 0) onLine(l.TrimEnd(null));
                return pos + Encoding.UTF8.GetByteCount(s.Substring(0, cut + 1));
            }
        }
        catch { return pos; }
    }
}

// ------------------------------------------------------------------ jobs that need administrator rights

static class Admin
{
    static string log;
    static void Say(string s) { if (log != null) File.AppendAllText(log, s + "\n", new UTF8Encoding(false)); }
    const string TaskName = "AI-Installer-Autostart";

    public static int Run(string[] a)
    {
        try
        {
            log = a[1];
            switch (a[2])
            {
                case "wsl": return Sh.Run("wsl.exe", "--install -d " + Sh.Distro + " --no-launch", Say, null, 0);
                case "ollama-firewall": return OllamaFirewall(a[3]);
                case "network": return Network(Ports(a[3]), Ports(a[4]), a.Length > 5 ? a[5] : "");
                case "autostart-on": return AutostartOn();
                case "autostart-off":
                    Sh.Run("schtasks.exe", "/Delete /F /TN " + TaskName, null, null, 20000); Say("Autostart is off."); return 0;
            }
            return 2;
        }
        catch (Exception ex) { Say("ERROR: " + ex.Message); return 1; }
    }
    // Lets Ubuntu on this PC reach Ollama in Windows. The address range is the one Windows gives Ubuntu, not your home network.
    static int OllamaFirewall(string exe)
    {
        if (!File.Exists(exe) || !Path.GetFileName(exe).Equals("ollama.exe", StringComparison.OrdinalIgnoreCase)) { Say("ERROR: Ollama was not found."); return 1; }
        Sh.Run("netsh.exe", "advfirewall firewall delete rule name=ai-installer-ollama-ubuntu", null, null, 20000);
        int c = Sh.Run("netsh.exe", "advfirewall firewall add rule name=ai-installer-ollama-ubuntu dir=in action=allow protocol=TCP localport=11434 remoteip=172.16.0.0/12 program=\"" + exe + "\"", null, null, 20000);
        Say(c == 0 ? "Ubuntu may now use Ollama." : "ERROR: Windows Firewall did not accept the rule."); return c;
    }
    static List<int> Ports(string csv)
    {
        var r = new List<int>();
        foreach (var s in csv.Split(new[] { ',' })) { int n; if (int.TryParse(s, out n) && n > 0 && n < 65536) r.Add(n); }
        return r;
    }
    static string WslIp()
    {
        string ip = null;
        Sh.Run("wsl.exe", "-d " + Sh.Distro + " -u root --exec hostname -I", l => { if (ip == null) ip = l.Trim().Split(new[] { ' ' })[0]; }, null, 60000);
        return ip != null && Regex.IsMatch(ip, @"^\d+\.\d+\.\d+\.\d+$") ? ip : null;
    }
    static void Forward(int port, string ip)
    {
        Sh.Run("netsh.exe", "interface portproxy delete v4tov4 listenport=" + port + " listenaddress=0.0.0.0", null, null, 20000);
        if (ip != null) Sh.Run("netsh.exe", "interface portproxy add v4tov4 listenport=" + port + " listenaddress=0.0.0.0 connectaddress=" + ip + " connectport=" + port, null, null, 20000);
    }
    static int Network(List<int> on, List<int> off, string hosts)
    {
        string ip = on.Count > 0 ? WslIp() : null;
        if (ip == null && on.Count > 0) { Say("ERROR: Could not read Ubuntu's address. Is it running?"); return 1; }
        foreach (int p in on)
        {
            Forward(p, ip);
            string rule = RuleName(p);
            Sh.Run("netsh.exe", "advfirewall firewall delete rule name=" + rule, null, null, 20000);
            // Home network only, not the internet.
            Sh.Run("netsh.exe", "advfirewall firewall add rule name=" + rule + " dir=in action=allow protocol=TCP localport=" + p + " remoteip=LocalSubnet", null, null, 20000);
            Say("Port " + p + " is open to your home network.");
        }
        foreach (int p in off)
        {
            Forward(p, null);
            Sh.Run("netsh.exe", "advfirewall firewall delete rule name=" + RuleName(p), null, null, 20000);
            Say("Port " + p + " is closed.");
        }
        string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts");
        foreach (var h in hosts.Split(new[] { ',' }).Where(x => Regex.IsMatch(x, @"^[a-z0-9.-]+\.[a-z]{2,}$")))
        {
            string cur = File.Exists(file) ? File.ReadAllText(file) : "";
            if (Regex.IsMatch(cur, @"^\s*[^#\s]+\s+(.*\s)?" + Regex.Escape(h) + @"(\s|$)", RegexOptions.Multiline)) continue;
            File.AppendAllText(file, (cur.Length == 0 || cur.EndsWith("\n") ? "" : "\r\n") + "127.0.0.1\t" + h + "\r\n");
            Say(h + " now opens this computer.");
        }
        return 0;
    }
    static string RuleName(int p) { return "ai-installer-" + p; }

    static int AutostartOn()
    {
        // The task runs with administrator rights, so the program it starts must live where only administrators can change it.
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AI Installer");
        Directory.CreateDirectory(dir);
        string exe = Path.Combine(dir, "AI Installer.exe");
        File.Copy(Process.GetCurrentProcess().MainModule.FileName, exe, true);
        string user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
        string xml = "<?xml version=\"1.0\" encoding=\"UTF-16\"?><Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
            "<Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + X(user) + "</UserId><Delay>PT10S</Delay></LogonTrigger></Triggers>" +
            "<Principals><Principal id=\"A\"><UserId>" + X(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>" +
            "<Settings><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT0S</ExecutionTimeLimit></Settings>" +
            "<Actions Context=\"A\"><Exec><Command>" + X(exe) + "</Command><Arguments>--startup</Arguments></Exec></Actions></Task>";
        string f = Path.Combine(dir, "task.xml");
        File.WriteAllText(f, xml, Encoding.Unicode);
        int c = Sh.Run("schtasks.exe", "/Create /F /TN " + TaskName + " /XML \"" + f + "\"", Say, null, 30000);
        File.Delete(f);
        if (c != 0) return c;
        Say("Autostart is on.");
        return 0;
    }
    static string X(string s) { return System.Security.SecurityElement.Escape(s); }

    // Runs at sign-in: wakes Ubuntu, starts the services and repairs port forwards (Ubuntu's address changes on every boot).
    public static int Startup()
    {
        try
        {
            Sh.Wsl("systemctl start docker ollama 2>/dev/null || { service docker start; }", null, null, 180000);
            Sh.KeepAlive();
            var ours = new HashSet<int>(Catalog.Ports());
            var now = NetState.Forwards().Where(ours.Contains).ToList();
            string ip = now.Count > 0 ? WslIp() : null;
            if (ip != null) foreach (int p in now) Forward(p, ip);
        }
        catch (Exception ex) { Store.Log("Startup: " + ex.Message); return 1; }
        return 0;
    }
}

static class NetState
{
    public static List<int> Forwards()
    {
        var r = new List<int>();
        try { Sh.Run("netsh.exe", "interface portproxy show v4tov4", l => { var m = Regex.Match(l, @"^\s*(?:0\.0\.0\.0|\*)\s+(\d+)\s+\S+\s+\d+"); if (m.Success) r.Add(int.Parse(m.Groups[1].Value)); }, null, 15000); } catch { }
        return r;
    }
    public static string LanIp()
    {
        try { using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, 0)) { s.Connect("192.0.2.1", 9); return ((IPEndPoint)s.LocalEndPoint).Address.ToString(); } }
        catch { return ""; }
    }
}

// ------------------------------------------------------------------ catalog

static class Catalog
{
    public static readonly string Raw = Store.Resource("catalog.json");
    static readonly Dict data = Store.Json().Deserialize<Dict>(Raw);
    public static IEnumerable<Dict> Apps { get { return ((ArrayList)data["apps"]).Cast<Dict>(); } }
    public static Dict App(string id) { return Apps.FirstOrDefault(a => (string)a["id"] == id); }
    public static string S(Dict a, string k) { object v; return a.TryGetValue(k, out v) && v != null ? v.ToString() : ""; }
    public static bool B(Dict a, string k) { object v; return a.TryGetValue(k, out v) && v is bool && (bool)v; }
    public static IEnumerable<int> Ports() { return Apps.Where(a => a.ContainsKey("port")).Select(a => Convert.ToInt32(a["port"])).Concat(new[] { 11434 }); }
}

// ------------------------------------------------------------------ what is on this computer

static class Scan
{
    public static volatile bool Busy;
    public static Dict State = new Dict { { "ready", false } };
    static bool again;
    static readonly object gate = new object();

    public static void Start()
    {
        lock (gate) { if (Busy) { again = true; return; } Busy = true; }
        new Thread(() =>
        {
            while (true)
            {
                try { State = Collect(); } catch (Exception ex) { Store.Log("Scan: " + ex.Message); }
                lock (gate) { if (!again) { Busy = false; return; } again = false; }
            }
        }) { IsBackground = true }.Start();
    }

    // Ollama prints the running version first and the installed one last when they differ. The running one counts.
    static string OllamaVersion(string text)
    {
        var m = Regex.Matches(text, @"version is (\d+(?:\.\d+)+)"); return m.Count == 0 ? "" : m[0].Groups[1].Value;
    }
    static Dict Collect()
    {
        Store.Log("Checking this PC");
        var d = new Dict(); var installed = new Dictionary<string, string>(); var models = new List<Dict>();
        var work = new List<Thread>(); var l = new object();
        Action<Action> go = f => { var t = new Thread(() => { try { f(); } catch { } }) { IsBackground = true }; t.Start(); work.Add(t); };

        go(() =>
        {
            bool wsl = Sh.WslReady();
            string o = !wsl ? "" : Sh.WslCapture(
                "command -v ollama >/dev/null && { echo @ollama; echo \"@version $(ollama --version 2>&1 | tr '\\n' ' ')\"; }\n" +
                "command -v docker >/dev/null && echo @docker\n" +
                "command -v nvidia-ctk >/dev/null && echo @gpu\n" +
                "docker ps -a --format '#{{.Names}}|{{.State}}|{{.Label \"com.docker.compose.project\"}}' 2>/dev/null\n" +
                "for d in /opt/odysseus /opt/ai/*/; do [ -d \"$d\" ] && echo \"%$(basename $d)\"; done\n" +
                "ollama list 2>/dev/null | awk 'NR>1{print \"~\"$1\"|\"$3\" \"$4}'", 90000);
            lock (l)
            {
                d["wsl"] = wsl; d["ollama"] = o.Contains("@ollama"); d["docker"] = o.Contains("@docker"); d["gpuDocker"] = o.Contains("@gpu");
                d["ollamaVer"] = OllamaVersion(Regex.Match(o, "@version (.*)").Groups[1].Value);
                var stacks = new Dictionary<string, string>();
                foreach (var line in o.Split(new[] { '\n' }).Select(x => x.Trim()))
                {
                    if (line.StartsWith("#"))
                    {
                        var p = line.Substring(1).Split(new[] { '|' }); if (p.Length < 3) continue;
                        bool up = p[1] == "running";
                        if (p[2] == "") { var a = Catalog.App(p[0]); if (a != null) installed[p[0]] = up ? "running" : "stopped"; }
                        else { string k = p[2] == "docker" ? "dify" : p[2]; if (up || !stacks.ContainsKey(k)) stacks[k] = up ? "running" : "stopped"; }
                    }
                    else if (line.StartsWith("~")) { var p = line.Substring(1).Split(new[] { '|' }); models.Add(new Dict { { "name", p[0] }, { "size", p.Length > 1 ? p[1] : "" }, { "where", "Ubuntu" } }); }
                }
                foreach (var s in stacks) { var a = Catalog.App(s.Key); if (a != null && Catalog.S(a, "kind") == "stack") installed[s.Key] = s.Value; }
            }
        });
        go(() =>
        {
            // A JSON export is used because winget's normal list cuts long names short.
            string f = Path.Combine(Path.GetTempPath(), "ai-installer-" + Guid.NewGuid().ToString("N") + ".json");
            bool has = Sh.Has("winget");
            lock (l) d["winget"] = has;
            if (!has) return;
            Sh.Cmd("winget export -o \"" + f + "\" --accept-source-agreements --disable-interactivity", null, null, 120000);
            if (!File.Exists(f)) return;
            var ids = new HashSet<string>(Regex.Matches(File.ReadAllText(f), "\"PackageIdentifier\"\\s*:\\s*\"([^\"]+)\"").Cast<Match>().Select(m => m.Groups[1].Value), StringComparer.OrdinalIgnoreCase);
            File.Delete(f);
            lock (l) foreach (var a in Catalog.Apps.Where(x => Catalog.S(x, "kind") == "winget" && ids.Contains(Catalog.S(x, "pkg")))) installed[(string)a["id"]] = "installed";
        });
        go(() =>
        {
            string o = Sh.CmdCapture("npm ls -g --depth=0 --parseable", 60000).Replace('\\', '/');
            lock (l) foreach (var a in Catalog.Apps.Where(x => Catalog.S(x, "kind") == "npm"))
                if (Regex.IsMatch(o, "/node_modules/" + Regex.Escape(Catalog.S(a, "pkg")) + @"\s*$", RegexOptions.Multiline)) installed[(string)a["id"]] = "installed";
        });
        go(() =>
        {
            string o = Sh.CmdCapture("uv tool list", 30000);
            lock (l) foreach (var a in Catalog.Apps.Where(x => Catalog.S(x, "kind") == "uv"))
                if (Regex.IsMatch(o, "^" + Regex.Escape(Catalog.S(a, "pkg")).Replace("_", "[-_]").Replace("-", "[-_]") + " v", RegexOptions.Multiline)) installed[(string)a["id"]] = "installed";
        });
        go(() =>
        {
            string o = Sh.CmdCapture("ollama list", 15000), v = OllamaVersion(Sh.CmdCapture("ollama --version", 15000));
            lock (l)
            {
                d["ollamaWinVer"] = v;
                var rows = o.Split(new[] { '\n' }).Where(x => Regex.IsMatch(x, @"^\S+:\S+\s+[0-9a-f]{12}")).ToList();
                d["ollamaWin"] = Regex.IsMatch(o, @"^NAME\s+ID", RegexOptions.Multiline);
                foreach (var r in rows) { var p = Regex.Split(r.Trim(), @"\s+"); if (!models.Any(m => (string)m["name"] == p[0])) models.Add(new Dict { { "name", p[0] }, { "size", p.Length > 3 ? p[2] + " " + p[3] : "" }, { "where", "Windows" } }); }
            }
        });
        go(() =>
        {
            string o = Sh.CmdCapture("nvidia-smi --query-gpu=name,memory.total --format=csv,noheader,nounits", 20000);
            // One line per card. Ollama can spread a model over all of them, so the memory adds up.
            var cards = new List<Dict>(); double total = 0;
            foreach (Match m in Regex.Matches(o, @"^(.+),\s*(\d+)\s*$", RegexOptions.Multiline))
            {
                double size = Math.Round(int.Parse(m.Groups[2].Value) / 1024.0); total += size;
                cards.Add(new Dict { { "name", m.Groups[1].Value.Trim() }, { "vram", size } });
            }
            var other = new List<string>(); var usable = new List<Dict>();
            string all = Sh.CmdCapture("powershell -NoProfile -Command \"(Get-CimInstance Win32_VideoController).Name\"", 30000);
            foreach (var n in all.Split(new[] { '\n' }).Select(x => x.Trim())) if (Regex.IsMatch(n, "^(AMD|Intel|Radeon)", RegexOptions.IgnoreCase))
            {
                double size = Math.Round(Vram(n) / 1073741824.0);
                // Graphics built into a processor have little memory of their own and are not worth counting.
                if (cards.Count == 0 && (size >= 3 || Regex.IsMatch(n, @"\bRX \d|\bArc\b.*\d|Radeon (PRO|VII)", RegexOptions.IgnoreCase))) { usable.Add(new Dict { { "name", n }, { "vram", size } }); total += size; }
                else other.Add(n);
            }
            string brand = cards.Count > 0 ? "nvidia" : usable.Count > 0 ? "other" : ""; if (cards.Count == 0) cards = usable;
            lock (l) { d["gpus"] = cards; d["otherGpus"] = other; d["brand"] = brand; d["gpu"] = brand == "nvidia" ? (string)cards[0]["name"] : ""; d["vram"] = total; }
        });
        go(() =>
        {
            var fwd = NetState.Forwards();
            bool auto = Sh.Run("schtasks.exe", "/Query /TN AI-Installer-Autostart", null, null, 15000) == 0;
            lock (l) { d["shared"] = fwd; d["autostart"] = auto; }
        });
        foreach (var t in work) t.Join(150000);
        lock (l)
        {
            try { var di = new DriveInfo(Path.GetPathRoot(Store.Dir)); d["diskFree"] = Math.Round(di.AvailableFreeSpace / 1e9, 1); d["diskTotal"] = Math.Round(di.TotalSize / 1e9, 1); } catch { }
            d["ram"] = Ram(); d["lan"] = NetState.LanIp();
            Store.Log("Checked: " + installed.Count + " apps, " + models.Count + " models");
            d["installed"] = installed; d["models"] = models; d["ready"] = true;
            return new Dict(d);
        }
    }
    // Windows reports at most 4 GB through the usual route, so this reads the driver's own figure.
    static double Vram(string name)
    {
        double best = 0;
        try
        {
            using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                foreach (var sub in k.GetSubKeyNames())
                    try
                    {
                        using (var c = k.OpenSubKey(sub))
                        {
                            if (c == null || !name.Equals(c.GetValue("DriverDesc") as string, StringComparison.OrdinalIgnoreCase)) continue;
                            object v = c.GetValue("HardwareInformation.qwMemorySize"); var b = v as byte[];
                            best = Math.Max(best, b != null && b.Length >= 8 ? BitConverter.ToInt64(b, 0) : v == null ? 0 : Convert.ToDouble(v));
                        }
                    }
                    catch { }
        }
        catch { }
        return best;
    }
    [StructLayout(LayoutKind.Sequential)]
    class MemStatus { public uint len = 64; public uint load; public ulong total, avail, a, b, c, d, e; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx([In, Out] MemStatus m);
    static double Ram() { try { var m = new MemStatus(); return GlobalMemoryStatusEx(m) ? Math.Round(m.total / 1073741824.0) : 0; } catch { return 0; } }
}

// ------------------------------------------------------------------ looking for new versions

// Runs once when the program is opened, and again only when "Check for updates" is pressed.
// Something is listed only if its source really has a newer version. If a source cannot be read, nothing is claimed.
static class Updates
{
    class Item { public string Text, Mark; }
    static readonly object gate = new object();
    static Dictionary<string, Item> found = new Dictionary<string, Item>();
    static readonly HashSet<string> finished = new HashSet<string>();
    static List<string> unsure = new List<string>();
    static bool busy; static string when = "";

    public static Dict View()
    {
        lock (gate) return new Dict { { "busy", busy }, { "checked", when }, { "unsure", unsure.ToArray() }, { "items", found.ToDictionary(x => x.Key, x => (object)x.Value.Text) } };
    }
    public static void Start()
    {
        lock (gate) { if (busy) return; busy = true; finished.Clear(); }
        Scan.Start();
        new Thread(() =>
        {
            var f = new Dictionary<string, Item>(); var no = new List<string>();
            try { while (Scan.Busy) Thread.Sleep(200); Look(f, no); }
            catch (Exception ex) { Store.Log("Updates: " + ex.Message); no.Add("some programs"); }
            lock (gate)
            {
                // Anything installed, updated or removed while this was looking is already dealt with.
                foreach (var k in finished) f.Remove(k);
                found = f; unsure = no.Distinct().OrderBy(x => x).ToList(); when = DateTime.Now.ToString("HH:mm"); busy = false;
            }
            Store.Log("Updates found: " + (f.Count == 0 ? "none" : string.Join(", ", f.Select(x => x.Key + " (" + x.Value.Text + ")"))) + (no.Count == 0 ? "" : ". Could not check: " + string.Join(", ", no.Distinct())));
        }) { IsBackground = true }.Start();
    }
    // Called when a step has finished well. An update stays hidden until something newer than it appears.
    public static void Done(string key, string action)
    {
        if (action != "update" && action != "install" && action != "remove" && action != "wipe") return;
        Item i;
        lock (gate) { finished.Add(key); if (!found.TryGetValue(key, out i)) return; found.Remove(key); }
        if (action != "update" || key.StartsWith("engine:")) return;
        var d = Handled(); d[key] = i.Mark; Store.Set("updated", d);
    }
    static Dict Handled() { object v; return Store.Load().TryGetValue("updated", out v) && v is Dict ? (Dict)v : new Dict(); }

    static void Look(Dictionary<string, Item> f, List<string> no)
    {
        var pc = Scan.State; object v; var l = new object(); var work = new List<Thread>(); var handled = Handled();
        var inst = pc.TryGetValue("installed", out v) ? (Dictionary<string, string>)v : new Dictionary<string, string>();
        var models = pc.TryGetValue("models", out v) ? (List<Dict>)v : new List<Dict>();
        var apps = Catalog.Apps.Where(a => inst.ContainsKey((string)a["id"])).ToList();
        Func<string, List<Dict>> kind = k => apps.Where(a => Catalog.S(a, "kind") == k).ToList();
        Action<string, string, string> add = (key, text, mark) => { if (Catalog.S(handled, key) == mark && !key.StartsWith("engine:")) return; lock (l) f[key] = new Item { Text = text, Mark = mark }; };
        Action<string> cannot = name => { lock (l) no.Add(name); };
        Action<string, Action> go = (name, act) => { var t = new Thread(() => { try { act(); } catch (Exception ex) { Store.Log("Updates, " + name + ": " + ex.Message); cannot(name); } }) { IsBackground = true }; t.Start(); work.Add(t); };

        string ub = Catalog.S(pc, "ollamaVer"), win = Catalog.S(pc, "ollamaWinVer");
        if (ub != "" || win != "") go("Ollama", () =>
        {
            var m = Regex.Match(Get("https://api.github.com/repos/ollama/ollama/releases/latest", null), "\"tag_name\"\\s*:\\s*\"v?(\\d+(?:\\.\\d+)+)\"");
            if (!m.Success) throw new Exception("no version in the answer");
            string n = m.Groups[1].Value;
            if (ub != "" && Newer(ub, n)) add("engine:ollama", "Version " + n + " is available.", n);
            if (win != "" && Newer(win, n)) add("engine:ollama-win", "Version " + n + " is available.", n);
        });

        // Ollama for Windows has its own row, so it is not listed a second time as an app.
        var desk = kind("winget").Where(a => win == "" || (string)a["id"] != "ollama-win").ToList();
        if (desk.Count > 0) go("Windows apps", () =>
        {
            // "list" only reads. Programs that do not report a version are left out, because nobody can tell if they are old.
            var rows = new List<string>();
            int c = Sh.Cmd("winget list --upgrade-available --source winget --accept-source-agreements --disable-interactivity", rows.Add, null, 120000);
            if (c != 0 && c != -1978335212) throw new Exception("winget code " + c);
            foreach (var a in desk) foreach (var r in rows)
            {
                string n = WingetNew(r, Catalog.S(a, "pkg"));
                if (n != "") { add("app:" + a["id"], "Version " + n + " is available.", n); break; }
            }
        });

        var npm = kind("npm");
        if (npm.Count > 0) go("npm tools", () =>
        {
            string o = Sh.CmdCapture("npm outdated -g --json", 90000); int i = o.IndexOf('{'), j = o.LastIndexOf('}');
            if (i < 0 || j < i) throw new Exception("no answer from npm");
            var d = Store.Json().Deserialize<Dict>(o.Substring(i, j - i + 1)); if (d.ContainsKey("error")) throw new Exception("npm could not check");
            foreach (var a in npm)
            {
                object x; if (!d.TryGetValue(Catalog.S(a, "pkg"), out x) || !(x is Dict)) continue;
                string n = Catalog.S((Dict)x, "latest"); if (Newer(Catalog.S((Dict)x, "current"), n)) add("app:" + a["id"], "Version " + n + " is available.", n);
            }
        });

        var uv = kind("uv");
        if (uv.Count > 0) go("Python tools", () =>
        {
            string o = Sh.CmdCapture("uv tool list", 30000);
            foreach (var a in uv)
            {
                string pkg = Catalog.S(a, "pkg"), name = (string)a["name"];
                var m = Regex.Match(o, "^" + Regex.Escape(pkg).Replace("_", "[-_]").Replace("-", "[-_]") + @" v(\S+)", RegexOptions.Multiline); if (!m.Success) { cannot(name); continue; }
                try
                {
                    var d = Store.Json().Deserialize<Dict>(Get("https://pypi.org/pypi/" + pkg + "/json", null)); string n = Catalog.S((Dict)d["info"], "version");
                    if (Newer(m.Groups[1].Value, n)) add("app:" + a["id"], "Version " + n + " is available.", n);
                }
                catch { cannot(name); }
            }
        });

        bool serve = kind("docker").Count + kind("stack").Count > 0, ubModels = models.Any(m => Catalog.S(m, "where") == "Ubuntu");
        if (serve || ubModels) go("server apps and models", () =>
        {
            var sb = new StringBuilder("export GIT_TERMINAL_PROMPT=0\n");
            foreach (var a in kind("docker")) sb.Append("image '" + a["id"] + "' '" + a["id"] + "'\n");
            foreach (var a in kind("stack"))
            {
                string id = (string)a["id"], dir = Catalog.S(a, "dir");
                if (id == "odysseus") sb.Append("branch '" + id + "' '" + dir + "'\n");
                else if (id == "dify") sb.Append("release '" + id + "' '" + dir + "'\n");
                else sb.Append("for c in $(docker ps -aq --filter label=com.docker.compose.project=" + id + "); do image '" + id + "' $c; done\n");
            }
            if (ubModels) sb.Append("blobs\n");
            string o = Sh.WslCapture(Facts + sb + "echo @end\n", 150000);
            if (!o.Contains("@end")) throw new Exception("Ubuntu did not answer");
            var facts = o.Split(new[] { '\n' }).Select(x => x.Trim().Split(new[] { '|' })).ToList();
            var inner = new List<Action>();
            foreach (var a in kind("docker").Concat(kind("stack")))
            {
                string id = (string)a["id"], name = (string)a["name"]; var mine = facts.Where(x => x.Length >= 4 && x[1] == id).ToList();
                var g = mine.FirstOrDefault(x => x[0] == "git");
                if (id == "odysseus" || id == "dify")
                {
                    if (g == null || g[2] == "" || g[3] == "") cannot(name);
                    else if (id == "dify" ? Newer(g[2], g[3]) : g[2] != g[3]) add("app:" + id, id == "dify" ? "Version " + g[3] + " is available." : "A newer version is available.", g[3]);
                    continue;
                }
                var img = mine.Where(x => x[0] == "img").ToList();
                // For apps made of several parts, only the app's own part counts, not its database.
                if (Catalog.S(a, "kind") == "stack") img = img.Where(x => x[2].Replace("_", "-").Contains(id)).ToList();
                if (img.Count == 0) { cannot(name); continue; }
                inner.Add(() =>
                {
                    try
                    {
                        var news = new List<string>();
                        foreach (var x in img)
                        {
                            if (!x[3].Contains("sha256:")) throw new Exception("no digest");
                            string want = a.ContainsKey("images") ? (string)((ArrayList)a["images"])[0] : x[2], there = Digest(want);
                            if (!x[3].Contains(there)) news.Add(there);
                        }
                        if (news.Count > 0) add("app:" + id, "A newer version is available.", string.Join(" ", news.Distinct().OrderBy(z => z)));
                    }
                    catch (Exception ex) { Store.Log("Updates, " + name + ": " + ex.Message); cannot(name); }
                });
            }
            var have = new HashSet<string>(facts.Where(x => x[0] == "blob" && x.Length > 1).Select(x => x[1]));
            if (ubModels && have.Count == 0) cannot("models");
            else foreach (var m in models.Where(x => Catalog.S(x, "where") == "Ubuntu")) ModelCheck(inner, Catalog.S(m, "name"), have, add, cannot);
            Together(inner);
        });
        if (models.Any(m => Catalog.S(m, "where") == "Windows")) go("models in Ollama for Windows", () =>
        {
            string dir = Environment.GetEnvironmentVariable("OLLAMA_MODELS", EnvironmentVariableTarget.User) ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ollama", "models");
            var have = new HashSet<string>(Directory.GetFiles(Path.Combine(dir, "blobs"), "sha256-*").Select(x => Path.GetFileName(x).Replace('-', ':')));
            var inner = new List<Action>();
            foreach (var m in models.Where(x => Catalog.S(x, "where") == "Windows")) ModelCheck(inner, Catalog.S(m, "name"), have, add, cannot);
            Together(inner);
        });
        foreach (var t in work) t.Join();
    }

    const string Facts = @"
image() { i=$(docker inspect -f '{{.Image}}' ""$2"" 2>/dev/null); echo ""img|$1|$(docker inspect -f '{{.Config.Image}}' ""$2"" 2>/dev/null)|$(docker image inspect -f '{{join .RepoDigests "" ""}}' ""$i"" 2>/dev/null)""; }
G='git -c safe.directory=*'
branch() { b=$($G -C ""$2"" rev-parse --abbrev-ref HEAD 2>/dev/null); echo ""git|$1|$($G -C ""$2"" rev-parse HEAD 2>/dev/null)|$(timeout 30 $G -C ""$2"" ls-remote origin ""refs/heads/$b"" 2>/dev/null | cut -f1)""; }
release() { echo ""git|$1|$($G -C ""$2"" describe --tags --exact-match 2>/dev/null)|$(timeout 30 git ls-remote --tags --refs https://github.com/langgenius/dify 2>/dev/null | sed 's|.*refs/tags/||' | grep -E '^[0-9]+\.[0-9]+\.[0-9]+$' | sort -V | tail -n1)""; }
blobs() {
  p=$(pgrep -xo ollama); m=''; [ -z ""$p"" ] || m=$(tr '\0' '\n' < ""/proc/$p/environ"" | sed -n 's/^OLLAMA_MODELS=//p')
  for d in ""$m"" /usr/share/ollama/.ollama/models /root/.ollama/models /home/*/.ollama/models; do
    if [ -n ""$d"" ] && [ -d ""$d/blobs"" ]; then ls ""$d/blobs"" | grep -E '^sha256-[0-9a-f]{64}$' | sed 's/^sha256-/blob|sha256:/'; fi
  done
}
";
    static void Together(List<Action> acts)
    {
        int next = -1; var t = new List<Thread>();
        for (int i = 0; i < Math.Min(8, acts.Count); i++) { var th = new Thread(() => { int n; while ((n = Interlocked.Increment(ref next)) < acts.Count) acts[n](); }) { IsBackground = true }; th.Start(); t.Add(th); }
        foreach (var x in t) x.Join();
    }

    // A model has an update only if its current file list names a file that is not on this PC.
    static void ModelCheck(List<Action> acts, string name, HashSet<string> have, Action<string, string, string> add, Action<string> cannot)
    {
        if (Regex.IsMatch(name, "[:-]cloud$")) return;
        acts.Add(() =>
        {
            try
            {
                int c = name.LastIndexOf(':'); string tag = c > name.LastIndexOf('/') ? name.Substring(c + 1) : "latest", path = c > name.LastIndexOf('/') ? name.Substring(0, c) : name, host = "registry.ollama.ai";
                var parts = path.Split(new[] { '/' });
                if (parts.Length == 1) path = "library/" + path; else if (parts.Length > 2) { host = parts[0]; path = path.Substring(host.Length + 1); }
                string url = "https://" + host + "/v2/" + path + "/manifests/", accept = "application/vnd.ollama.manifest.list.v2+json, application/vnd.docker.distribution.manifest.v2+json", raw;
                // Models you made yourself are not on the server, so there is nothing to update.
                try { raw = Get(url + tag, accept); } catch (WebException ex) { if (Status(ex) == 404) return; throw; }
                var top = Store.Json().Deserialize<Dict>(raw); var sets = new List<List<string>>(); object v;
                if (top.TryGetValue("manifests", out v) && v is ArrayList)
                {
                    // The same model in several formats. Having any one of them complete and current is enough.
                    foreach (Dict m in (ArrayList)v) { var one = Files(m); sets.Add(one.Count > 0 ? one : Files(Store.Json().Deserialize<Dict>(Get(url + Catalog.S(m, "digest"), accept)))); }
                }
                else sets.Add(Files(top));
                sets = sets.Where(x => x.Count > 0).ToList(); if (sets.Count == 0) throw new Exception("empty file list");
                if (!sets.Any(x => x.All(have.Contains))) add("model:" + name, "A newer version is available.", Hash(raw));
            }
            catch (Exception ex) { Store.Log("Updates, " + name + ": " + ex.Message); cannot(name); }
        });
    }
    static List<string> Files(Dict m)
    {
        var r = new List<string>(); object v;
        if (m.TryGetValue("layers", out v) && v is ArrayList) r.AddRange(((ArrayList)v).Cast<Dict>().Select(x => Catalog.S(x, "digest")));
        if (r.Count > 0 && m.TryGetValue("config", out v) && v is Dict) r.Add(Catalog.S((Dict)v, "digest"));
        return r.Where(x => x != "").ToList();
    }
    static string Hash(string s) { using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(s))).Replace("-", "").ToLower(); }

    // The new version from one line of winget's table, or "" if the line is about something else.
    public static string WingetNew(string row, string pkg)
    {
        foreach (Match t in Regex.Matches(row, @"\S+"))
        {
            string w = t.Value; bool same = w.Equals(pkg, StringComparison.OrdinalIgnoreCase);
            // winget cuts long names short and ends them with a special character.
            if (!same) { string cut = Regex.Replace(w, @"[^A-Za-z0-9._+-]+$", ""); same = cut != w && cut.Length >= 12 && pkg.StartsWith(cut, StringComparison.OrdinalIgnoreCase); }
            if (!same) continue;
            var m = Regex.Match(row.Substring(t.Index + t.Length), @"^\s+((?:[<>] )?[vV]?\d\S*(?: \S+)*?)\s+([vV]?\d\S*)(?:\s+winget)?\s*$");
            if (m.Success && m.Groups[1].Value != m.Groups[2].Value) return m.Groups[2].Value;
        }
        return "";
    }
    public static bool Newer(string have, string there)
    {
        if (have == "" || there == "") return false;
        string[] a = have.TrimStart(new[] { 'v' }).Split(new[] { '-', '+' }, 2), b = there.TrimStart(new[] { 'v' }).Split(new[] { '-', '+' }, 2);
        var x = Regex.Matches(a[0], @"\d+").Cast<Match>().Select(m => decimal.Parse(m.Value)).ToList(); var y = Regex.Matches(b[0], @"\d+").Cast<Match>().Select(m => decimal.Parse(m.Value)).ToList();
        for (int i = 0; i < Math.Max(x.Count, y.Count); i++) { decimal p = i < x.Count ? x[i] : 0, q = i < y.Count ? y[i] : 0; if (p != q) return p < q; }
        return have.Contains("-") && !there.Contains("-");
    }

    static int Status(WebException ex) { var r = ex.Response as HttpWebResponse; return r == null ? 0 : (int)r.StatusCode; }
    static HttpWebRequest Ask(string url, string accept)
    {
        var q = (HttpWebRequest)WebRequest.Create(url); q.UserAgent = "AI-Installer"; q.Timeout = 20000; q.ReadWriteTimeout = 20000; if (accept != null) q.Accept = accept; return q;
    }
    static string Get(string url, string accept)
    {
        using (var a = Ask(url, accept).GetResponse()) using (var s = new StreamReader(a.GetResponseStream(), Encoding.UTF8)) return s.ReadToEnd();
    }
    // Asks an image store which build a name points to now. Reads a header only, so nothing is downloaded.
    static string Digest(string image)
    {
        int s = image.IndexOf('/'); string host = s > 0 && image.Substring(0, s).IndexOfAny(new[] { '.', ':' }) >= 0 ? image.Substring(0, s) : "docker.io", rest = host == "docker.io" && !image.StartsWith("docker.io/") ? image : image.Substring(s + 1);
        int c = rest.LastIndexOf(':'); string tag = c > rest.LastIndexOf('/') ? rest.Substring(c + 1) : "latest", repo = c > rest.LastIndexOf('/') ? rest.Substring(0, c) : rest;
        if (host == "docker.io") { host = "registry-1.docker.io"; if (!repo.Contains("/")) repo = "library/" + repo; }
        string url = "https://" + host + "/v2/" + repo + "/manifests/" + tag, token = null;
        const string accept = "application/vnd.oci.image.index.v1+json, application/vnd.docker.distribution.manifest.list.v2+json, application/vnd.oci.image.manifest.v1+json, application/vnd.docker.distribution.manifest.v2+json";
        for (int i = 0; i < 2; i++)
        {
            var q = Ask(url, accept); q.Method = "HEAD"; if (token != null) q.Headers["Authorization"] = "Bearer " + token;
            try { using (var a = q.GetResponse()) { string d = a.Headers["Docker-Content-Digest"]; if (string.IsNullOrEmpty(d)) throw new Exception("no digest from " + host); return d; } }
            catch (WebException ex)
            {
                if (i > 0 || Status(ex) != 401) throw;
                string w = ex.Response.Headers["WWW-Authenticate"] ?? ""; Func<string, string> part = k => Regex.Match(w, k + "=\"([^\"]*)\"").Groups[1].Value;
                var j = Store.Json().Deserialize<Dict>(Get(part("realm") + "?service=" + Uri.EscapeDataString(part("service")) + "&scope=" + Uri.EscapeDataString("repository:" + repo + ":pull"), null));
                token = Catalog.S(j, "token"); if (token == "") token = Catalog.S(j, "access_token");
            }
        }
        throw new Exception("no answer from " + host);
    }
}

// ------------------------------------------------------------------ the install queue

class JobStep
{
    public string Id, Title, State = "waiting", Note = "", Key = "", Action = "";
    public double Progress = -1;
    public List<string> Log = new List<string>();
    public Func<JobStep, bool> Work;
    public JobStep Needs;
    public Dict View()
    {
        lock (Log) return new Dict { { "id", Id }, { "title", Title }, { "state", State }, { "note", Note }, { "key", Key }, { "action", Action }, { "progress", Progress }, { "lines", Log.Count } };
    }
    public void Say(string s)
    {
        lock (Log) { if (Log.Count > 4000) Log.RemoveRange(0, 500); Log.Add(s); Note = s.Length > 220 ? s.Substring(0, 220) : s; }
        Store.Log("[" + Title + "] " + s);
    }
}

static class Jobs
{
    public static readonly List<JobStep> Steps = new List<JobStep>();
    static readonly object gate = new object();
    static Thread worker; static Process current; static bool cancel; static int seq;
    public static bool Running { get { lock (gate) return worker != null; } }
    public static bool NeedsRestart;

    public static void Add(IEnumerable<JobStep> steps)
    {
        lock (gate)
        {
            if (worker == null) { Steps.Clear(); cancel = false; }
            foreach (var s in steps) { s.Id = "j" + (++seq); Steps.Add(s); }
            if (worker == null) { worker = new Thread(Loop) { IsBackground = true }; worker.Start(); }
        }
    }
    public static JobStep Pending(string key)
    {
        lock (gate) return worker == null ? null : Steps.FirstOrDefault(s => s.Key == key && (s.State == "waiting" || s.State == "running"));
    }
    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
    static void Loop()
    {
        // Keeps the PC awake while there is work. The screen may still turn off. Ends with this thread.
        try { SetThreadExecutionState(0x80000001); } catch { }
        while (true)
        {
            JobStep s;
            lock (gate)
            {
                s = Steps.FirstOrDefault(x => x.State == "waiting");
                if (s == null) { worker = null; break; }
                if (cancel) { foreach (var x in Steps.Where(y => y.State == "waiting")) { x.State = "cancelled"; x.Note = "Stopped before it began."; } worker = null; break; }
                if (s.Needs != null && s.Needs.State != "done")
                {
                    s.State = "skipped"; s.Note = "Skipped, because \"" + s.Needs.Title + "\" did not finish."; continue;
                }
                s.State = "running";
            }
            bool ok = false;
            try { ok = s.Work(s); }
            catch (Exception ex) { s.Say("ERROR: " + ex.Message); }
            lock (gate) { s.State = ok ? "done" : cancel ? "cancelled" : "failed"; s.Progress = -1; current = null; }
            if (ok) Updates.Done(s.Key, s.Action);
        }
        Scan.Start();
    }
    public static void Track(Process p) { lock (gate) { current = p; if (cancel) Sh.Kill(p); } }
    public const string PidFile = "/tmp/ai-installer.pid";
    public static void Cancel()
    {
        lock (gate) cancel = true;
        Interrupt();
    }
    public static bool Cancelled { get { lock (gate) return cancel; } }
    // Ends the program that is running now, without stopping the rest of the list.
    public static void Interrupt()
    {
        Process p; lock (gate) p = current;
        if (p == null) return;
        // Ending wsl.exe alone would leave the download running inside Ubuntu, so stop that side first.
        if (InUbuntu) Sh.WslCapture("p=$(cat " + PidFile + " 2>/dev/null); [ -n \"$p\" ] && kill -TERM -- -$p; rm -f " + PidFile, 15000);
        Sh.Kill(p);
    }
    public static volatile bool InUbuntu;
    public static int Wsl(JobStep s, string script, Action<string> line)
    {
        InUbuntu = true;
        try { return Sh.Wsl("echo $$ > " + PidFile + "\n" + script, line, Track, 0); }
        finally { InUbuntu = false; }
    }
}

static class Installer
{
    static string Lib(string name, params string[] vars)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < vars.Length; i += 2) sb.Append(vars[i]).Append("='").Append(vars[i + 1].Replace("'", "")).Append("'\n");
        return sb + Store.Resource("lib.sh") + "\n" + Store.Resource(name);
    }
    static string DomainSet { get { return Private.Get("domain") == null ? "" : "1"; } }
    static bool Bash(JobStep s, string script) { return Jobs.Wsl(s, script, s.Say) == 0; }

    static JobStep Once(List<JobStep> list, string key, string title, JobStep needs, Func<JobStep, bool> work)
    {
        var s = list.FirstOrDefault(x => x.Key == key) ?? Jobs.Pending(key);
        if (s != null) return s;
        s = new JobStep { Key = key, Title = title, Needs = needs, Work = work, Action = "setup" };
        list.Add(s); return s;
    }
    static JobStep NeedWsl(List<JobStep> l) { return Once(l, "wsl", "Ubuntu for Windows", null, InstallWsl); }
    static JobStep NeedDocker(List<JobStep> l) { var w = NeedWsl(l); return Once(l, "docker", "Docker", w, s => { bool ok = Bash(s, Lib("docker.sh")); if (ok) Sh.KeepAlive(); return ok; }); }
    static JobStep NeedOllama(List<JobStep> l, bool forContainers)
    {
        if (!UseWindowsOllama()) return NeedOllamaUbuntu(l);
        var o = Once(l, "ollama-win", "Ollama for Windows", null, OllamaWindows);
        if (!forContainers) return o;
        var d = NeedDocker(l);
        return Once(l, "relay", "Connect server apps to Ollama", o, s => d.State == "done" && OllamaRelay(s));
    }
    static string OllamaDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ollama"); } }
    static bool Answers(int port, int seconds)
    {
        for (int i = 0; i < seconds; i++)
        {
            try { using (var c = new TcpClient()) { var r = c.BeginConnect("127.0.0.1", port, null, null); if (r.AsyncWaitHandle.WaitOne(800) && c.Connected) return true; } } catch { }
            Thread.Sleep(1000);
        }
        return false;
    }
    static bool StartOllama(string host)
    {
        string app = Path.Combine(OllamaDir, "ollama app.exe"), exe = Path.Combine(OllamaDir, "ollama.exe");
        bool tray = File.Exists(app); if (!tray && !File.Exists(exe)) return false;
        var psi = new ProcessStartInfo(tray ? app : exe, tray ? "" : "serve") { UseShellExecute = false, CreateNoWindow = true };
        if (host != null) psi.EnvironmentVariables["OLLAMA_HOST"] = host;
        Process.Start(psi); return Answers(11434, 40);
    }
    // AMD and Intel cards work with Ollama in Windows, not with Ollama inside Ubuntu.
    static bool OllamaWindows(JobStep s)
    {
        object u; if (Scan.State.TryGetValue("ollama", out u) && true.Equals(u)) Sh.WslCapture("systemctl disable --now ollama", 60000);
        if (!File.Exists(Path.Combine(OllamaDir, "ollama.exe")) && !Winget(s, "install", "Ollama.Ollama")) return false;
        if (Answers(11434, 3) || StartOllama(null)) { s.Say("Ollama is running and can use your graphics card."); return true; }
        s.Say("ERROR: Ollama is installed but did not start. Open Ollama from the Start menu, then try again."); return false;
    }
    static bool OllamaWindowsUpdate(JobStep s)
    {
        if (!Winget(s, "upgrade", "Ollama.Ollama")) return false;
        // The update closes Ollama. Start it again with the same address setting it had.
        if (Answers(11434, 5) || StartOllama(Environment.GetEnvironmentVariable("OLLAMA_HOST", EnvironmentVariableTarget.User))) { s.Say("Ollama is running."); return true; }
        s.Say("Ollama is updated but is not running. Open it from the Start menu."); return true;
    }
    static bool OllamaRelay(JobStep s)
    {
        if (Environment.GetEnvironmentVariable("OLLAMA_HOST", EnvironmentVariableTarget.User) != "0.0.0.0:11434")
        {
            s.Say("Letting Ubuntu on this PC reach Ollama. Your home network is not given access.");
            if (Sh.Elevate("ollama-firewall \"" + Path.Combine(OllamaDir, "ollama.exe") + "\"", s.Say) != 0) return false;
            Environment.SetEnvironmentVariable("OLLAMA_HOST", "0.0.0.0:11434", EnvironmentVariableTarget.User);
            foreach (var p in new[] { "ollama app.exe", "ollama.exe" }) Sh.Cmd("taskkill /F /IM \"" + p + "\"", null, null, 15000);
            Thread.Sleep(1500);
            if (!StartOllama("0.0.0.0:11434")) { s.Say("ERROR: Ollama did not start again. Open it from the Start menu, then try again."); return false; }
        }
        return Bash(s, Lib("relay.sh"));
    }
    static JobStep NeedOllamaUbuntu(List<JobStep> l) { var w = NeedWsl(l); return Once(l, "ollama", "Ollama", w, s => { bool ok = Bash(s, Lib("ollama.sh")); if (ok) Sh.KeepAlive(); return ok; }); }
    static JobStep NeedGpu(List<JobStep> l) { var w = NeedDocker(l); return Once(l, "gpu", "Graphics card support", w, s => Bash(s, Lib("gpu.sh"))); }
    static JobStep NeedProgram(List<JobStep> l, string exe, string title, string pkg)
    {
        return Once(l, exe, title, null, s => { if (Sh.Has(exe)) { s.Say("Already installed."); return true; } return Winget(s, "install", pkg); });
    }

    static bool InstallWsl(JobStep s)
    {
        if (Sh.WslReady()) { s.Say("Ubuntu is ready."); return true; }
        s.Say("Installing Ubuntu. This is the Linux side of Windows that the server apps run in.");
        int c = Sh.Elevate("wsl", s.Say);
        if (c == 1223) return false;
        if (Sh.WslReady()) { s.Say("Ubuntu is ready."); return true; }
        if (c != 0) { s.Say("ERROR: Windows could not install Ubuntu (code " + c + "). Restart the computer and try again."); }
        else s.Say("Restart the computer to finish. Your list is saved, so you can carry on afterwards.");
        Jobs.NeedsRestart = true;
        return false;
    }

    static bool Winget(JobStep s, string verb, string pkg)
    {
        // Some programs do not tell Windows their version. Without --include-unknown winget skips those when updating.
        string args = verb == "uninstall" ? "uninstall --id " + pkg + " -e --silent --accept-source-agreements --disable-interactivity"
            : verb + " --id " + pkg + " -e --source winget --silent --accept-package-agreements --accept-source-agreements --disable-interactivity" + (verb == "upgrade" ? " --include-unknown" : "");
        int c = Sh.Cmd("winget " + args, line =>
        {
            var m = Regex.Match(line, @"(\d+(?:\.\d+)?)\s*([KMG])B\s*/\s*(\d+(?:\.\d+)?)\s*([KMG])B");
            if (m.Success) { double have = Mb(m, 1), all = Mb(m, 3); if (all > 0) s.Progress = Math.Min(1, have / all); return; }
            if (Regex.IsMatch(line, @"^[\s\-\\|/█▒]*(\d+%)?$")) return;
            s.Progress = -1; s.Say(line);
        }, Jobs.Track, 0);
        // "Already installed" and "no newer version" are both fine.
        if (c == -1978335189 || c == -1978335135) { s.Say("Already installed and up to date."); return true; }
        if (c != 0) s.Say("ERROR: winget stopped with code 0x" + c.ToString("X8") + ".");
        return c == 0;
    }
    static double Mb(Match m, int i)
    {
        double v = double.Parse(m.Groups[i].Value, System.Globalization.CultureInfo.InvariantCulture); string u = m.Groups[i + 1].Value;
        return u == "G" ? v * 1024 : u == "K" ? v / 1024 : v;
    }

    static bool UseWindowsOllama()
    {
        object w, o, b; if (Scan.State.TryGetValue("brand", out b) && "other".Equals(b)) return true;
        return Scan.State.TryGetValue("ollamaWin", out w) && true.Equals(w) && !(Scan.State.TryGetValue("ollama", out o) && true.Equals(o));
    }

    // How long a download may stand still before it is started again.
    const int StallSeconds = 120;
    // Ollama clears half-finished downloads when it starts. This tells it not to, until Ubuntu next restarts.
    const string KeepPartial = "d=/run/systemd/system/ollama.service.d; mkdir -p $d; printf '[Service]\\nEnvironment=\"OLLAMA_NOPRUNE=1\"\\n' > $d/keep-partial.conf; systemctl daemon-reload; ";
    const long LowDisk = 3L * 1024 * 1024 * 1024;
    static bool Pull(JobStep s, string model)
    {
        double best = 0; int tries = 0;
        while (true)
        {
            string err; bool stalled; double have;
            if (DiskFree() < LowDisk) { s.Say("ERROR: The drive is almost full. Free some space, then try again."); return false; }
            if (PullOnce(s, model, out err, out stalled, out have))
            {
                s.Say("Downloaded.");
                // Ubuntu keeps finished downloads in memory as a cache. Hand that memory back.
                if (!UseWindowsOllama()) Sh.WslCapture("sync; echo 1 > /proc/sys/vm/drop_caches", 60000);
                return true;
            }
            if (Jobs.Cancelled) return false;
            if (DiskFree() < LowDisk) continue;
            if (err != null && Regex.IsMatch(err, "does not exist|not found|no space|newer version|MLX|unauthorized|denied|invalid", RegexOptions.IgnoreCase))
            {
                s.Say("ERROR: " + (err.Contains("newer version of Ollama") ? "This model needs a newer Ollama. In My AI, press Check for updates, update Ollama, then add the model again."
                    : !err.Contains("MLX") ? err
                    : UseWindowsOllama() ? "This model only comes in MLX format, which this Ollama cannot run. Choose another model or size."
                    : "This model needs MLX support, which works on NVIDIA cards only and could not be added. The log of the Ollama step says why. Add the model again to retry.")); return false;
            }
            if (have > best + 1e6) tries = 0;
            best = Math.Max(best, have); tries++;
            if (tries > 5) { s.Say("ERROR: " + (err ?? "The download kept stopping. Try again later and it will pick up where it left off.")); return false; }
            s.Say((stalled ? "The download stopped moving." : "The download was interrupted" + (err == null ? "." : ": " + err)) + " Carrying on from where it was.");
            if (tries >= 2 && !UseWindowsOllama()) { s.Say("Restarting Ollama first."); Sh.WslCapture(KeepPartial + "systemctl restart ollama", 60000); }
            for (int i = 0; i < tries * 5 && !Jobs.Cancelled; i++) Thread.Sleep(1000);
            if (Jobs.Cancelled) return false;
        }
    }
    // Free space on the Windows drive that holds the models. Ubuntu keeps its files in one big file on that drive.
    static long DiskFree()
    {
        try
        {
            string dir = null;
            if (UseWindowsOllama()) dir = Environment.GetEnvironmentVariable("OLLAMA_MODELS", EnvironmentVariableTarget.User) ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            else using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss"))
                if (k != null) foreach (var n in k.GetSubKeyNames()) using (var d = k.OpenSubKey(n))
                    if (d != null && Sh.Distro.Equals(d.GetValue("DistributionName") as string)) dir = d.GetValue("BasePath") as string;
            if (string.IsNullOrEmpty(dir)) dir = Store.Dir;
            if (dir.StartsWith(@"\\?\")) dir = dir.Substring(4);
            return new DriveInfo(Path.GetPathRoot(dir)).AvailableFreeSpace;
        }
        catch { return long.MaxValue; }
    }
    static bool PullOnce(JobStep s, string model, out string error, out bool stopped, out double got)
    {
        string body = Store.Json().Serialize(new Dict { { "model", model }, { "stream", true } });
        string err = null; bool ok = false, stalled = false, loading = false; string last = ""; var parts = new Dictionary<string, double[]>();
        double best = 0; DateTime moved = DateTime.UtcNow;
        Action<string> line = t =>
        {
            Dict j; try { j = Store.Json().Deserialize<Dict>(t); } catch { s.Say(t); return; }
            if (j == null) return;
            object v;
            if (j.TryGetValue("error", out v)) { err = v.ToString(); return; }
            string st = Catalog.S(j, "status"); if (st == "success") ok = true;
            if (j.ContainsKey("total"))
            {
                double total = Convert.ToDouble(j["total"]), have = j.ContainsKey("completed") ? Convert.ToDouble(j["completed"]) : 0;
                parts[Catalog.S(j, "digest")] = new[] { have, total };
                double h = parts.Values.Sum(x => x[0]), a = parts.Values.Sum(x => x[1]);
                if (h > best) { best = h; moved = DateTime.UtcNow; }
                loading = h < a;
                s.Progress = a > 0 ? h / a : -1;
                s.Note = (h / 1e9).ToString("0.0") + " of " + (a / 1e9).ToString("0.0") + " GB";
            }
            else if (st != last) { last = st; moved = DateTime.UtcNow; loading = false; s.Say(st); }
        };
        // Checking a finished file can be silent for minutes, so only a download has the short limit.
        using (new Timer(_ =>
        {
            if (stalled) return;
            if ((DateTime.UtcNow - moved).TotalSeconds > (loading ? StallSeconds : StallSeconds * 10) || DiskFree() < LowDisk) { stalled = true; Jobs.Interrupt(); }
        }, null, 5000, 5000))
        {
            if (UseWindowsOllama())
            {
                string f = Path.GetTempFileName(); File.WriteAllText(f, body);
                Sh.Run("curl.exe", "-sSN http://127.0.0.1:11434/api/pull -d \"@" + f + "\"", line, Jobs.Track, 0); File.Delete(f);
            }
            else Jobs.Wsl(s, "curl -sSN http://127.0.0.1:11434/api/pull -d '" + body + "'", line);
        }
        error = err; stopped = stalled; got = best; return ok;
    }

    static readonly Regex Pkg = new Regex(@"^[A-Za-z0-9@][A-Za-z0-9@._/+-]{1,120}$");
    static readonly Regex ModelName = new Regex(@"^[A-Za-z0-9][A-Za-z0-9._/-]{0,150}(:[A-Za-z0-9._-]{1,80})?$");

    // Turns a selection such as ["app:claude","model:qwen3:8b","winget:Some.App"] into ordered steps.
    public static List<JobStep> Plan(IEnumerable<string> items)
    {
        var l = new List<JobStep>(); var apps = new List<JobStep>();
        bool gpu = Scan.State.ContainsKey("gpu") && Catalog.S(Scan.State, "gpu") != "";
        // With Ollama in Windows, any server app picked alongside a model needs the link to it.
        bool linkAll = UseWindowsOllama() && items.Any(x => x.StartsWith("model:"));
        foreach (var item in items.Distinct())
        {
            int i = item.IndexOf(':'); if (i < 0) continue;
            string type = item.Substring(0, i), id = item.Substring(i + 1);
            if (Jobs.Pending(item) != null) continue;
            var s = new JobStep { Key = item, Title = id, Action = "install" };
            string kind = type, pkg = id; Dict a = null;
            if (type == "app") { a = Catalog.App(id); if (a == null) continue; s.Title = (string)a["name"]; kind = (string)a["kind"]; pkg = Catalog.S(a, "pkg"); }
            else if (type == "model") { if (!ModelName.IsMatch(id)) throw new Exception("That model name is not valid: " + id); }
            else if (!Pkg.IsMatch(id)) throw new Exception("That package name is not valid: " + id);
            switch (kind)
            {
                case "winget": s.Work = x => Winget(x, "install", pkg); break;
                case "npm":
                    s.Needs = NeedProgram(l, "npm", "Node.js", "OpenJS.NodeJS.LTS");
                    s.Work = x => Sh.Cmd("npm install -g --no-fund --no-audit " + pkg + "@latest", x.Say, Jobs.Track, 0) == 0; break;
                case "uv":
                    s.Needs = NeedProgram(l, "uv", "uv (Python tools)", "astral-sh.uv");
                    string py = a == null || Catalog.S(a, "python") == "" ? "" : " --python " + Catalog.S(a, "python");
                    s.Work = x => { bool ok = Sh.Cmd("uv tool install --upgrade" + py + " " + pkg, x.Say, Jobs.Track, 0) == 0; if (ok) Sh.Cmd("uv tool update-shell", null, null, 20000); return ok; }; break;
                case "docker":
                    s.Needs = Catalog.B(a, "needsGpu") && gpu ? NeedGpu(l) : NeedDocker(l);
                    if (Catalog.B(a, "ollama") || linkAll) NeedOllama(l, true);
                    s.Work = x =>
                    {
                        if (Catalog.B(a, "needsGpu") && !gpu) { x.Say("ERROR: " + a["name"] + " needs an NVIDIA graphics card, and none was found."); return false; }
                        return Checked(id, Bash(x, Lib("container.sh", "NAME", id, "IMAGES", string.Join(" ", ((ArrayList)a["images"]).Cast<string>()), "PORT", a["port"].ToString(), "INNER", a["inner"].ToString(), "RUN", Catalog.S(a, "run"), "DOMAIN", Private.Domain, "DOMAIN_SET", DomainSet, "PASS", Private.Get(id) ?? "")));
                    }; break;
                case "stack":
                    s.Needs = NeedDocker(l); if (Catalog.B(a, "ollama") || linkAll) NeedOllama(l, true);
                    s.Work = x => Checked(id, Bash(x, Lib(id + ".sh", "DOMAIN", Private.Domain, "DOMAIN_SET", DomainSet, "PASS", Private.Get(id) ?? ""))); break;
                case "model": s.Needs = NeedOllama(l, false); s.Work = x => Pull(x, id); break;
                default: continue;
            }
            apps.Add(s);
        }
        // Quick things first, big model downloads last.
        l.AddRange(apps.Where(x => !x.Key.StartsWith("model:"))); l.AddRange(apps.Where(x => x.Key.StartsWith("model:")));
        return l;
    }

    public static JobStep Control(string item, string action)
    {
        int i = item.IndexOf(':'); string type = item.Substring(0, i), id = item.Substring(i + 1);
        string[] verbs = { "start", "stop", "restart", "update", "remove", "wipe", "apply" };
        if (!verbs.Contains(action)) throw new Exception("Unknown action.");
        if (action == "apply")
        {
            if (item != "app:n8n" && item != "app:odysseus") throw new Exception("Unknown action.");
            var r = Control(item, "update"); r.Title = "Apply the web address to " + Catalog.App(id)["name"]; return r;
        }
        if (item == "engine:ollama" && action == "update") return new JobStep { Key = item, Action = action, Title = "Update Ollama", Work = s => Bash(s, Lib("ollama.sh", "UPDATE", "1")) };
        if (item == "engine:ollama-win" && action == "update") return new JobStep { Key = item, Action = action, Title = "Update Ollama for Windows", Work = OllamaWindowsUpdate };
        if (type == "model")
        {
            if (!ModelName.IsMatch(id) || (action != "remove" && action != "update")) throw new Exception("Unknown action.");
            if (action == "update") return new JobStep { Key = item, Action = action, Title = "Update " + id, Work = s => Pull(s, id) };
            bool win = UseWindowsOllama();
            return new JobStep { Key = item, Action = action, Title = "Remove " + id, Work = s => win ? Sh.Cmd("ollama rm " + id, s.Say, Jobs.Track, 60000) == 0 : Bash(s, "ollama rm '" + id + "'") };
        }
        var a = Catalog.App(id); if (a == null) throw new Exception("Unknown app.");
        string kind = (string)a["kind"], pkg = Catalog.S(a, "pkg"), name = (string)a["name"];
        if (action == "update" && (kind == "docker" || kind == "stack" || kind == "npm" || kind == "uv")) { var u = Plan(new[] { item }).Last(); u.Needs = null; u.Title = "Update " + name; u.Action = action;
            object inst; string was = "";
            if (Scan.State.TryGetValue("installed", out inst)) ((Dictionary<string, string>)inst).TryGetValue(id, out was);
            if (was == "stopped")
            {
                // Updating starts it, so put it back the way you left it.
                var run = u.Work; string halt = kind == "docker" ? "docker stop " + id : "cd " + Catalog.S(a, "dir") + (id == "dify" ? "/docker" : "") + " && docker compose stop";
                u.Work = s => { bool ok = run(s); if (ok) { Bash(s, halt); s.Say("Updated. It was stopped before, so it stays stopped."); } return ok; };
            }
            return u; }
        string cap = char.ToUpper(action[0]) + action.Substring(1);
        var step = new JobStep { Key = item, Action = action, Title = (action == "wipe" ? "Delete" : cap) + " " + name };
        if (kind == "winget") step.Work = s => action == "update" ? Winget(s, "upgrade", pkg) : action == "remove" && Winget(s, "uninstall", pkg);
        else if (kind == "npm") step.Work = s => action == "remove" && Sh.Cmd("npm uninstall -g " + pkg, s.Say, Jobs.Track, 0) == 0;
        else if (kind == "uv") step.Work = s => action == "remove" && Sh.Cmd("uv tool uninstall " + pkg, s.Say, Jobs.Track, 0) == 0;
        else
        {
            string pre = Store.Resource("lib.sh") + "\nset -e\nstart_docker\n", sc;
            if (kind == "docker")
            {
                // Only the volumes named in this app's own settings are removed by "wipe".
                var vols = string.Join(" ", Regex.Matches(Catalog.S(a, "run"), @"-v ([A-Za-z0-9_-]+):").Cast<Match>().Select(m => m.Groups[1].Value));
                sc = action == "remove" ? "docker rm -f " + id : action == "wipe" ? "docker rm -f " + id + " || true\n" + (vols == "" ? "" : "docker volume rm " + vols + " || true\n") + "rm -f /opt/ai/" + id + ".env" + (id == "n8n" ? "\nrm -rf /opt/n8n" : "") : "docker " + action + " " + id;
            }
            else
            {
                string dir = Catalog.S(a, "dir"), cd = "cd " + dir + (id == "dify" ? "/docker" : "") + "\n";
                sc = cd + (action == "start" ? "docker compose up -d" : action == "remove" ? "docker compose down" : action == "wipe" ? "docker compose down -v --remove-orphans\ncd /\nrm -rf " + dir : "docker compose " + action);
            }
            step.Work = s => { bool ok = Bash(s, pre + sc); if (ok && action == "wipe") Private.Forget(id); if (ok && action != "wipe" && action != "remove") Sh.KeepAlive(); return ok; };
        }
        return step;
    }

    // The app's own settings file is the truth: an app that already existed keeps its old password.
    static string FromApp(string id)
    {
        var l = (Dict)Catalog.App(id)["login"];
        return Sh.WslCapture("grep '^" + l["key"] + "=' " + l["file"] + " 2>/dev/null | tail -n1 | cut -d= -f2-", 20000).Trim();
    }
    public static Dict Login(string id)
    {
        var a = Catalog.App(id); if (a == null || !a.ContainsKey("login")) throw new Exception("This app has no login here.");
        string p = Private.Get(id), from = Private.Saved(id) ? "saved" : "session";
        if (p == null) { p = FromApp(id); from = "app"; }
        return new Dict { { "user", ((Dict)a["login"])["user"] }, { "pass", p }, { "from", from } };
    }
    static readonly Regex PassOk = new Regex(@"^[A-Za-z0-9._~!@%^*+=:-]{8,64}$");
    public static void SetLogins(Dict logins, bool remember)
    {
        foreach (var k in logins)
        {
            var a = Catalog.App(k.Key); if (a == null || !a.ContainsKey("login")) continue;
            string p = k.Value == null ? "" : k.Value.ToString();
            if (!PassOk.IsMatch(p)) throw new Exception("The " + a["name"] + " password needs 8 to 64 letters, numbers or . _ ~ ! @ % ^ * + = : -");
            Private.Set(k.Key, p, remember);
        }
    }
    static bool Checked(string id, bool ok)
    {
        if (ok && Catalog.App(id).ContainsKey("login")) { string p = FromApp(id); if (p != "") Private.Set(id, p, Private.Saved(id)); }
        return ok;
    }
    public static string Logs(string id)
    {
        var a = Catalog.App(id); if (a == null) return "";
        string k = (string)a["kind"];
        return k == "docker" ? Sh.WslCapture("docker logs --tail 150 " + id + " 2>&1", 30000)
             : k == "stack" ? Sh.WslCapture("cd " + Catalog.S(a, "dir") + (id == "dify" ? "/docker" : "") + " && docker compose logs --no-color --tail 60 2>&1", 30000) : "";
    }
    // Opens a terminal running a command-line tool, or a chat with a model.
    public static void Terminal(string item)
    {
        int i = item.IndexOf(':'); string id = item.Substring(i + 1), run;
        if (item.StartsWith("model:")) { if (!ModelName.IsMatch(id)) return; run = UseWindowsOllama() ? "ollama run " + id : "wsl.exe -d " + Sh.Distro + " -u root --exec ollama run " + id; }
        else { var a = Catalog.App(id); if (a == null || Catalog.S(a, "cmd") == "") return; run = Catalog.S(a, "cmd"); }
        Process.Start(new ProcessStartInfo("cmd.exe", "/k " + run) { UseShellExecute = true, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) });
    }
}

// ------------------------------------------------------------------ window and local web server

static class Ui
{
    public static void Open(string url)
    {
        try
        {
            foreach (var root in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles })
            {
                string e = Path.Combine(Environment.GetFolderPath(root), @"Microsoft\Edge\Application\msedge.exe");
                if (File.Exists(e)) { Process.Start(new ProcessStartInfo(e, "--app=\"" + url + "\" --window-size=1280,860") { UseShellExecute = false }); return; }
            }
        }
        catch { }
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }
}

// One small HTTP request. Enough for our own page, and nothing more.
class Request
{
    readonly Stream net; readonly Dictionary<string, string> headers = new Dictionary<string, string>(); readonly string query = "";
    public readonly string Method = "", Path = "", Body = "";
    public Request(TcpClient c)
    {
        c.ReceiveTimeout = 10000; c.SendTimeout = 20000; net = c.GetStream();
        var head = new List<byte>(); int b;
        while ((b = net.ReadByte()) >= 0)
        {
            head.Add((byte)b); int n = head.Count;
            if (n > 32768) throw new IOException("Request too large.");
            if (n >= 4 && head[n - 1] == 10 && head[n - 2] == 13 && head[n - 3] == 10 && head[n - 4] == 13) break;
        }
        var lines = Encoding.ASCII.GetString(head.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
        var first = lines[0].Split(new[] { ' ' }); if (first.Length < 3) throw new IOException("Empty request.");
        Method = first[0]; int i = first[1].IndexOf('?');
        Path = i < 0 ? first[1] : first[1].Substring(0, i); query = i < 0 ? "" : first[1].Substring(i + 1);
        foreach (var l in lines.Skip(1)) { int k = l.IndexOf(':'); if (k > 0) headers[l.Substring(0, k).Trim().ToLowerInvariant()] = l.Substring(k + 1).Trim(); }
        int len; if (!int.TryParse(Header("content-length"), out len) || len <= 0) return;
        if (len > 4000000) throw new IOException("Request too large.");
        var buf = new byte[len]; int got = 0;
        while (got < len) { int r = net.Read(buf, got, len - got); if (r <= 0) throw new IOException("Request cut short."); got += r; }
        Body = Encoding.UTF8.GetString(buf);
    }
    public string Header(string k) { string v; return headers.TryGetValue(k, out v) ? v : ""; }
    public string Query(string k) { var m = Regex.Match(query, "(?:^|&)" + k + "=([^&]*)"); return m.Success ? Uri.UnescapeDataString(m.Groups[1].Value) : ""; }
    public void Send(int code, string type, string text, string extra)
    {
        var b = Encoding.UTF8.GetBytes(text);
        var h = Encoding.ASCII.GetBytes("HTTP/1.1 " + code + (code == 200 ? " OK" : " Error") + "\r\nContent-Type: " + type + "\r\nContent-Length: " + b.Length + "\r\nCache-Control: no-store\r\nX-Frame-Options: DENY\r\nConnection: close\r\n" + extra + "\r\n");
        net.Write(h, 0, h.Length); net.Write(b, 0, b.Length); net.Flush();
    }
}

static class Server
{
    static string token, host; static DateTime lastSeen = DateTime.UtcNow; static readonly ManualResetEvent quit = new ManualResetEvent(false);

    public static void Run(bool noWindow)
    {
        var b = new byte[24]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(b);
        token = BitConverter.ToString(b).Replace("-", "").ToLower();
        // Loopback only: nothing outside this computer can connect.
        var tcp = new TcpListener(IPAddress.Loopback, 0); tcp.Start();
        host = "127.0.0.1:" + ((IPEndPoint)tcp.LocalEndpoint).Port;
        Store.Log("Started at " + host);
        string url = "http://" + host + "/#" + token, run = Path.Combine(Store.Dir, "running.txt");
        File.WriteAllText(run, url);
        Updates.Start();
        new Thread(() =>
        {
            while (true)
            {
                TcpClient c;
                try { c = tcp.AcceptTcpClient(); } catch (Exception ex) { if (quit.WaitOne(0)) return; Store.Log("Accept: " + ex.Message); Thread.Sleep(200); continue; }
                new Thread(() => { try { using (c) Handle(new Request(c)); } catch (Exception ex) { if (!(ex is IOException)) Store.Log("Request: " + ex.Message); } }) { IsBackground = true }.Start();
            }
        }) { IsBackground = true }.Start();
        if (!noWindow) Ui.Open(url); else Console.WriteLine(url);
        // Close quietly a few minutes after the window goes away, unless something is still installing.
        while (!quit.WaitOne(5000)) if (!Jobs.Running && (DateTime.UtcNow - lastSeen).TotalMinutes > 4) break;
        quit.Set(); tcp.Stop(); try { File.Delete(run); } catch { }
    }

    static void Handle(Request q)
    {
        try
        {
            if (q.Path == "/" && q.Method == "GET")
            {
                q.Send(200, "text/html; charset=utf-8", Store.Resource("index.html"), "Content-Security-Policy: default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; font-src data:; img-src data:; connect-src 'self'\r\n"); return;
            }
            // Only our own page knows the token, so no other website can drive the installer.
            if (q.Header("host") != host || q.Header("x-token") != token) { q.Send(403, "text/plain", "Forbidden", ""); return; }
            lastSeen = DateTime.UtcNow;
            Dict body = q.Body == "" ? new Dict() : Store.Json().Deserialize<Dict>(q.Body);
            q.Send(200, "application/json", q.Path == "/api/catalog" ? Catalog.Raw : Store.Json().Serialize(Route(q.Path, body, q)), "");
        }
        catch (IOException) { }
        catch (Exception ex) { q.Send(400, "application/json", Store.Json().Serialize(new Dict { { "error", ex.Message } }), ""); }
    }
    static List<string> Strings(Dict b, string k) { return b.ContainsKey(k) ? ((ArrayList)b[k]).Cast<object>().Select(x => x.ToString()).ToList() : new List<string>(); }

    static object Route(string path, Dict b, Request q)
    {
        var ok = new Dict { { "ok", true } };
        switch (path)
        {
            case "/api/state":
                List<Dict> steps; lock (Jobs.Steps) steps = Jobs.Steps.ToArray().Select(s => s.View()).ToList();
                object saved; Store.Load().TryGetValue("resume", out saved);
                return new Dict { { "pc", Scan.State }, { "scanning", Scan.Busy }, { "updates", Updates.View() }, { "jobs", steps }, { "running", Jobs.Running }, { "restart", Jobs.NeedsRestart }, { "resume", saved }, { "domain", Private.Domain }, { "domainSaved", Private.Saved("domain") }, { "savedCount", Private.SavedCount } };
            case "/api/log":
                var st = Jobs.Steps.ToArray().FirstOrDefault(s => s.Id == q.Query("id")); if (st == null) return new Dict { { "lines", new string[0] } };
                lock (st.Log) return new Dict { { "lines", st.Log.ToArray() } };
            case "/api/check":
                if (Jobs.Running) throw new Exception("Wait until the current work is finished, then check again.");
                Updates.Start(); return ok;
            case "/api/install":
                if (b.ContainsKey("logins")) Installer.SetLogins((Dict)b["logins"], Catalog.B(b, "remember"));
                var items = Strings(b, "items"); var plan = Installer.Plan(items);
                Store.Set("resume", items); Jobs.Add(plan);
                return new Dict { { "ok", true }, { "steps", plan.Count } };
            case "/api/resume-clear": Store.Set("resume", null); return ok;
            case "/api/control":
                string item = Catalog.S(b, "item");
                if (Jobs.Pending(item) != null) throw new Exception("Something is already running for this one. Wait for it to finish.");
                Jobs.Add(new[] { Installer.Control(item, Catalog.S(b, "action")) }); return ok;
            case "/api/update":
                // Ollama first, because newer models can need it. Big model downloads last.
                var ups = Strings(b, "items").Distinct().Where(x => x.IndexOf(':') > 0 && Jobs.Pending(x) == null)
                    .OrderBy(x => x.StartsWith("engine:") ? 0 : x.StartsWith("model:") ? 2 : 1).Select(x => Installer.Control(x, "update")).ToList();
                Jobs.Add(ups); return new Dict { { "ok", true }, { "steps", ups.Count } };
            case "/api/cancel": Jobs.Cancel(); return ok;
            case "/api/terminal": Installer.Terminal(Catalog.S(b, "item")); return ok;
            case "/api/open":
                var a = Catalog.App(Catalog.S(b, "id")); if (a == null || !a.ContainsKey("port")) throw new Exception("This app has no web page.");
                Process.Start(new ProcessStartInfo("http://localhost:" + a["port"] + (Catalog.S(a, "path") == "" ? "/" : Catalog.S(a, "path"))) { UseShellExecute = true }); return ok;
            case "/api/login": return Installer.Login(Catalog.S(b, "id"));
            case "/api/forget": Private.ForgetAll(); return ok;
            case "/api/logs": return new Dict { { "text", Installer.Logs(Catalog.S(b, "id")) } };
            case "/api/gpu": Process.Start(new ProcessStartInfo("cmd.exe", "/k nvidia-smi -l 1") { UseShellExecute = true }); return ok;
            case "/api/domain":
                string dom = Catalog.S(b, "domain").Trim().ToLower();
                if (dom != "" && !Regex.IsMatch(dom, @"^([a-z0-9-]+\.)+[a-z]{2,}$")) throw new Exception("Enter a domain like example.com, or leave it empty.");
                if (dom == "") { Private.Forget("domain"); Private.Set("domain", "", false); } else Private.Set("domain", dom, Catalog.B(b, "remember")); return ok;
            case "/api/network":
                var all = new HashSet<int>(Catalog.Ports()); var on = Strings(b, "ports").Select(int.Parse).Where(all.Contains).ToList();
                var now = ((IEnumerable)Scan.State["shared"]).Cast<int>().ToList(); var off = now.Where(p => all.Contains(p) && !on.Contains(p)).ToList();
                string d = Private.Domain; var hosts = new List<string>();
                if (d != "") foreach (var x in Catalog.Apps.Where(y => Catalog.S(y, "sub") != "" && on.Contains(Convert.ToInt32(y["port"])))) hosts.Add(Catalog.S(x, "sub") + "." + d);
                string job = "network \"" + string.Join(",", on) + "\" \"" + string.Join(",", off) + "\" \"" + string.Join(",", hosts) + "\"";
                Jobs.Add(new[] { new JobStep { Key = "network", Title = "Home network access", Action = "setup", Work = s => Sh.Elevate(job, s.Say) == 0 } }); return ok;
            case "/api/autostart":
                bool want = Catalog.B(b, "on");
                Jobs.Add(new[] { new JobStep { Key = "autostart", Title = want ? "Turn on autostart" : "Turn off autostart", Action = "setup", Work = s => Sh.Elevate(want ? "autostart-on" : "autostart-off", s.Say) == 0 } }); return ok;
            case "/api/restart": Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 5") { UseShellExecute = false, CreateNoWindow = true }); return ok;
            case "/api/models": return Live();
            case "/api/winget": return Search(Catalog.S(b, "q"));
            case "/api/quit": if (Jobs.Running) throw new Exception("An install is still running."); quit.Set(); return ok;
        }
        throw new Exception("Unknown request.");
    }

    // Model names straight from ollama.com, so new releases show up without a new version of this program.
    static object Live()
    {
        using (var w = new WebClient { Encoding = Encoding.UTF8 })
        {
            w.Headers["User-Agent"] = "AI-Installer/4";
            string html = w.DownloadString("https://ollama.com/library?sort=newest");
            return new Dict { { "models", Parse(html) } };
        }
    }
    public static List<Dict> Parse(string html)
    {
        var r = new List<Dict>(); var seen = new HashSet<string>();
        var hits = Regex.Matches(html, "href=\"/library/([A-Za-z0-9._-]+)\"").Cast<Match>().ToList();
        for (int i = 0; i < hits.Count; i++)
        {
            string name = hits[i].Groups[1].Value; if (!seen.Add(name)) continue;
            int end = i + 1 < hits.Count ? hits[i + 1].Index : html.Length;
            var words = Regex.Replace(html.Substring(hits[i].Index, end - hits[i].Index), "<[^>]+>", "\n").Split(new[] { '\n' }).Select(x => x.Trim()).Where(x => x != "").ToList();
            var sizes = words.Where(x => Regex.IsMatch(x, @"^(e?\d+(\.\d+)?[bm]|\d+x\d+b)$")).Distinct().ToList();
            var tags = words.Where(x => Regex.IsMatch(x, "^(vision|tools|thinking|embedding|audio|decision)$")).Distinct().ToList();
            r.Add(new Dict { { "name", name }, { "sizes", sizes }, { "tags", tags }, { "cloud", words.Contains("cloud") } });
        }
        return r;
    }
    static object Search(string q)
    {
        q = Regex.Replace(q, @"[^\w .+-]", "").Trim(); if (q.Length < 2) throw new Exception("Type at least two letters.");
        string o = Sh.CmdCapture("winget search --query \"" + q + "\" --source winget --count 40 --accept-source-agreements --disable-interactivity", 60000);
        var r = new List<Dict>();
        foreach (var line in o.Split(new[] { '\n' }))
        {
            var m = Regex.Match(line.TrimEnd(null), @"^(.+?)\s+([A-Za-z0-9][\w+-]*(?:\.[\w+-]+)+)\s+(\S+)");
            if (m.Success && !m.Groups[2].Value.Contains("…")) r.Add(new Dict { { "name", m.Groups[1].Value.Trim() }, { "id", m.Groups[2].Value }, { "version", m.Groups[3].Value } });
        }
        return new Dict { { "results", r } };
    }
}
