// Brick Studio (tray program + window): icon in the notification area, right-click menu, Settings window.
// It runs the PowerShell agent (pcmon-agent.ps1) hidden in the background and restarts it
// whenever a setting changes. Built with the C# compiler that ships with Windows (C# 5).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class Paths
{
    public static readonly string Exe = Application.ExecutablePath;
    public static readonly string Dir = Path.GetDirectoryName(Application.ExecutablePath);
    public static readonly string ConfigDir = PickConfigDir();
    // Settings and themes live in %APPDATA%\BrickStudio. A folder from the time the program was called PCMonitor keeps
    // being used until the installer has moved it (the program itself never moves user data).
    static string PickConfigDir()
    {
        // the scripted self-tests (--studio..., and the drop helper they start) can be pointed at a scratch folder, so that they never touch the user's themes
        string[] cl = Environment.GetCommandLineArgs(); string scratch = Environment.GetEnvironmentVariable("BRICKSTUDIO_TEST_DIR");
        if (cl.Length > 1 && (cl[1].StartsWith("--studio") || cl[1] == "--drop-zone") && !string.IsNullOrEmpty(scratch)) { Directory.CreateDirectory(scratch); return scratch; }
        string root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string now = Path.Combine(root, "BrickStudio"), old = Path.Combine(root, "PCMonitor");
        return Directory.Exists(now) || !Directory.Exists(old) ? now : old;
    }
    public static readonly string ConfigFile = Path.Combine(ConfigDir, "config.ini");
    public static readonly string SensorFile = Path.Combine(ConfigDir, "sensors.txt");   // sensor readings handed to the agent
    public const string PakDir = "/mnt/SDCARD/Tools/tg5040/BrickStudio.pak";
    public const string OldPakDir = "/mnt/SDCARD/Tools/tg5040/PCMonitor.pak";      // name before the rename; moved, never copied
    public const string MigratePak = "if [ -d " + OldPakDir + " ] && [ ! -d " + PakDir + " ]; then killall pcmon.elf 2>/dev/null; sleep 1; mv " + OldPakDir + " " + PakDir + "; sync; fi";
    public static readonly string[] PakFiles = { "pcmon.elf", "fonts.bin", "launch.sh", "autolaunch.sh" };

    // installed layout:  BrickStudio.exe, pcmon-agent.ps1, adb\, pak\
    // project layout:    pcmon\build\BrickStudio.exe, pcmon\pc\pcmon-agent.ps1, tools\platform-tools\
    static string First(params string[] candidates)
    {
        foreach (string c in candidates) { string p = Path.GetFullPath(Path.Combine(Dir, c)); if (File.Exists(p) || Directory.Exists(p)) return p; }
        return Path.GetFullPath(Path.Combine(Dir, candidates[0]));
    }
    public static string Agent { get { return First("pcmon-agent.ps1", @"..\pc\pcmon-agent.ps1"); } }
    public static string Adb { get { return First(@"adb\adb.exe", @"..\..\tools\platform-tools\adb.exe"); } }
    public static string Pak { get { return First("pak", "."); } }
    // where one file of the Brick app comes from; fonts.bin may be the copy with the user's number font
    public static string PakFile(string f) { return f == "fonts.bin" ? DigitFont.ActiveBin : Path.Combine(Pak, f); }

    public static bool InstalledInProgramFiles
    {
        get
        {
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles).TrimEnd('\\') + "\\";
            return Dir.StartsWith(pf, StringComparison.OrdinalIgnoreCase);
        }
    }
}

class Config
{
    // order must match themes[] in device/pcmon.c
    public static readonly string[] Themes = { "plank", "midnight", "synthwave", "amber", "matrix", "crimson", "arctic", "mono", "crt" };
    public static string ThemeLabel(string t) { return t == "plank" ? "Plan K" : t == "crt" ? "CRT" : t.Length == 0 ? t : char.ToUpper(t[0]) + t.Substring(1); }
    public string Theme = "";            // "" = leave it to the buttons on the Brick
    public int Page = -1;                // -1 = leave it to the buttons on the Brick
    public int IntervalMs = 1000;
    public bool AutoLaunch = true;
    public bool ClaudeUsage = false;
    public bool Media = true;            // show what Windows reports as now playing
    public string Led = "";              // RRGGBB for the Brick's LEDs while the display is open; empty = leave them to NextUI
    public int LedFx = 4;                // the LED driver's effect number: 1 linear, 2 breath, 3 sniff, 4 static, 5-7 blink
    public int LedMs = 1500;             // length of one effect cycle
    public int LedBright = 100;          // percent
    public bool Goodbye = true;          // countdown on the Brick when Windows shuts down, then the display closes
    public bool PowerEst = true;         // send an estimate of the whole PC's power draw (the Brick writes "est" in front of it)
    public int PowerRest = 60;           // watts allowed for everything without a power sensor: board, memory, drives, fans, USB
    public int PowerEff = 90;            // power supply efficiency in percent
    public bool ReduceMotion = false;    // tone down theme effect layers on the Brick
    public bool StartWithWindows = false;
    public bool RunAsAdmin = false;
    public bool Running = true;          // was the agent running when the program last closed
    public List<string> Extra = new List<string>();   // fan-control lines (Fan=..., FanPeriodMs=...), owned by FanEngine

    public static Config Load()
    {
        Config c = new Config();
        try
        {
            foreach (string line in File.ReadAllLines(Paths.ConfigFile))
            {
                if (line.StartsWith("Fan=") || line.StartsWith("FanPeriodMs=")) { c.Extra.Add(line); continue; }
                int i = line.IndexOf('=');
                if (i <= 0) continue;
                string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                int n;
                switch (k)
                {
                    case "Theme": if (v == "" || Array.IndexOf(Themes, v) >= 0) c.Theme = v; break;
                    case "Page": if (int.TryParse(v, out n) && n >= -1 && n <= 1) c.Page = n; break;
                    case "IntervalMs": if (int.TryParse(v, out n) && n >= 250 && n <= 10000) c.IntervalMs = n; break;
                    case "AutoLaunch": c.AutoLaunch = v == "1"; break;
                    case "ClaudeUsage": c.ClaudeUsage = v == "1"; break;
                    case "Media": c.Media = v == "1"; break;
                    case "ReduceMotion": c.ReduceMotion = v == "1"; break;
                case "Led": c.Led = System.Text.RegularExpressions.Regex.IsMatch(v, "^[0-9A-Fa-f]{6}$") ? v.ToUpperInvariant() : ""; break;
                    case "LedFx": if (int.TryParse(v, out n) && n >= 1 && n <= 7) c.LedFx = n; break;
                    case "LedMs": if (int.TryParse(v, out n) && n >= 200 && n <= 10000) c.LedMs = n; break;
                    case "LedBright": if (int.TryParse(v, out n) && n >= 0 && n <= 100) c.LedBright = n; break;
                    case "Goodbye": c.Goodbye = v == "1"; break;
                    case "PowerEst": c.PowerEst = v == "1"; break;
                    case "PowerRest": if (int.TryParse(v, out n) && n >= 0 && n <= 500) c.PowerRest = n; break;
                    case "PowerEff": if (int.TryParse(v, out n) && n >= 50 && n <= 100) c.PowerEff = n; break;
                    case "StartWithWindows": c.StartWithWindows = v == "1"; break;
                    case "RunAsAdmin": c.RunAsAdmin = v == "1"; break;
                    case "Running": c.Running = v == "1"; break;
                }
            }
        }
        catch { }
        return c;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Paths.ConfigDir);
            List<string> lines = new List<string>(new string[] {
                "Theme=" + Theme, "Page=" + Page, "IntervalMs=" + IntervalMs,
                "AutoLaunch=" + (AutoLaunch ? "1" : "0"), "ClaudeUsage=" + (ClaudeUsage ? "1" : "0"), "Media=" + (Media ? "1" : "0"),
                "ReduceMotion=" + (ReduceMotion ? "1" : "0"), "Led=" + Led, "LedFx=" + LedFx, "LedMs=" + LedMs, "LedBright=" + LedBright, "Goodbye=" + (Goodbye ? "1" : "0"),
                "PowerEst=" + (PowerEst ? "1" : "0"), "PowerRest=" + PowerRest, "PowerEff=" + PowerEff,
                "StartWithWindows=" + (StartWithWindows ? "1" : "0"), "RunAsAdmin=" + (RunAsAdmin ? "1" : "0"),
                "Running=" + (Running ? "1" : "0") });
            lines.AddRange(Extra);
            File.WriteAllLines(Paths.ConfigFile, lines.ToArray());
        }
        catch { }
    }
}

// "Start with Windows": a per-user Run entry (normal rights) or one scheduled task (administrator rights).
static class Startup
{
    const string TaskName = "BrickStudio";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool IsAdmin()
    {
        return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    }

    static int Run(string file, string args, out string output)
    {
        ProcessStartInfo psi = new ProcessStartInfo(file, args);
        psi.UseShellExecute = false; psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
        using (Process p = Process.Start(psi))
        {
            output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(20000);
            return p.HasExited ? p.ExitCode : -1;
        }
    }

    public static bool TaskExists()
    {
        string o;
        try { return Run("schtasks.exe", "/Query /TN \"" + TaskName + "\"", out o) == 0; } catch { return false; }
    }

    // older versions registered the Run entry without --background (the window would open at every sign-in)
    public static void RefreshRunEntry()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                if (k == null) return;
                string v = k.GetValue(TaskName) as string;
                if (v != null && !v.Contains("--background")) k.SetValue(TaskName, "\"" + Paths.Exe + "\" --background");
            }
        }
        catch { }
    }
    public static bool RunTask()
    {
        string o;
        try { return Run("schtasks.exe", "/Run /TN \"" + TaskName + "\"", out o) == 0; } catch { return false; }
    }

    static void SetRunEntry(bool on)
    {
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (on) k.SetValue(TaskName, "\"" + Paths.Exe + "\" --background");
            else k.DeleteValue(TaskName, false);
        }
    }

    // Runs elevated (called with --register-task <user>). Returns a process exit code.
    public static int RegisterTask(string user)
    {
        // An elevated task must never point at a file a normal program could replace.
        if (!Paths.InstalledInProgramFiles) return 3;
        string xml =
            "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
            "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
            "  <RegistrationInfo><Description>Brick Studio: sends this PC's stats to the TrimUI Brick over USB.</Description></RegistrationInfo>\r\n" +
            "  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + System.Security.SecurityElement.Escape(user) + "</UserId></LogonTrigger></Triggers>\r\n" +
            "  <Principals><Principal id=\"Author\"><UserId>" + System.Security.SecurityElement.Escape(user) + "</UserId>" +
            "<LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
            "  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>" +
            "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><StartWhenAvailable>true</StartWhenAvailable>" +
            "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Enabled>true</Enabled></Settings>\r\n" +
            "  <Actions Context=\"Author\"><Exec><Command>" + System.Security.SecurityElement.Escape(Paths.Exe) + "</Command><Arguments>--background</Arguments></Exec></Actions>\r\n" +
            "</Task>\r\n";
        string tmp = Path.Combine(Path.GetTempPath(), "brickstudio-task-" + Guid.NewGuid().ToString("N") + ".xml");
        try
        {
            File.WriteAllText(tmp, xml, Encoding.Unicode);
            string o;
            return Run("schtasks.exe", "/Create /TN \"" + TaskName + "\" /XML \"" + tmp + "\" /F", out o) == 0 ? 0 : 2;
        }
        catch { return 2; }
        finally { try { File.Delete(tmp); } catch { } }
    }

    public static int UnregisterTask()
    {
        string o;
        try { return !TaskExists() || Run("schtasks.exe", "/Delete /TN \"" + TaskName + "\" /F", out o) == 0 ? 0 : 2; } catch { return 2; }
    }

    static int Elevated(string args)
    {
        if (IsAdmin()) return args.StartsWith("--register-task") ? RegisterTask(WindowsIdentity.GetCurrent().Name) : UnregisterTask();
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(Paths.Exe, args);
            psi.UseShellExecute = true; psi.Verb = "runas";
            using (Process p = Process.Start(psi)) { p.WaitForExit(60000); return p.HasExited ? p.ExitCode : -1; }
        }
        catch { return 1; }            // UAC prompt declined
    }

    // Makes Windows match the two checkboxes. Returns null on success, otherwise a message for the user.
    public static string Apply(bool startWithWindows, bool asAdmin)
    {
        try
        {
            if (startWithWindows && asAdmin)
            {
                if (!Paths.InstalledInProgramFiles)
                    return "Full sensor access needs the installed version - run BrickStudio-Setup first.";
                int r = Elevated("--register-task \"" + WindowsIdentity.GetCurrent().Name + "\"");
                if (r != 0) return r == 1 ? "Windows permission was declined - nothing changed." : "Could not create the startup task (code " + r + ").";
                SetRunEntry(false);
                return null;
            }
            SetRunEntry(startWithWindows);
            if (TaskExists())
            {
                int r = Elevated("--unregister-task");
                if (r != 0) return "Could not remove the administrator startup task (code " + r + ").";
            }
            return null;
        }
        catch (Exception e) { return e.Message; }
    }
}

// Owns the hidden PowerShell agent process.
class Engine
{
    Process proc;
    readonly object gate = new object();
    readonly List<string> log = new List<string>();
    public string State = "stopped";       // stopped | waiting | closed | live
    public bool Wanted;                    // should the agent be running
    DateTime exitedAt = DateTime.MinValue;

    public string LogText() { lock (gate) { return string.Join("\r\n", log.ToArray()); } }

    void Add(string line)
    {
        if (string.IsNullOrEmpty(line)) return;
        lock (gate)
        {
            log.Add(line);
            if (log.Count > 400) log.RemoveRange(0, 100);
            if (line.Contains("Connected to Brick")) State = "live";
            else if (line.Contains("Waiting for the Brick")) State = "waiting";
            else if (line.Contains("App is not open")) State = "closed";
        }
    }

    public void Start(Config c)
    {
        Stop();
        Wanted = true;
        if (!File.Exists(Paths.Agent)) { Add("Missing " + Paths.Agent); State = "stopped"; return; }
        StringBuilder a = new StringBuilder();
        a.Append("-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + Paths.Agent + "\"");
        a.Append(" -Adb \"" + Paths.Adb + "\" -ParentPid " + Process.GetCurrentProcess().Id + " -IntervalMs " + c.IntervalMs);
        a.Append(" -SensorFile \"" + Paths.SensorFile + "\"");
        a.Append(" -CommandFile \"" + BrickCommand.RequestFile + "\"");
        a.Append(" -FrameFile \"" + Path.Combine(Paths.ConfigDir, "lastframe.txt") + "\"");   // live telemetry for the Brick Studio preview
        if (c.AutoLaunch) a.Append(" -AutoLaunch");
        if (c.ClaudeUsage) a.Append(" -ClaudeUsage");
        if (!c.Media) a.Append(" -NoMedia");
        if (c.ReduceMotion) a.Append(" -ReduceMotion");
        if (c.Led.Length == 6) a.Append(" -Led " + c.Led + " -LedFx " + c.LedFx + " -LedMs " + c.LedMs + " -LedBright " + c.LedBright);
        if (c.Theme != "") a.Append(" -Theme " + c.Theme);
        if (c.Page >= 0) a.Append(" -Page " + c.Page);
        ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"), a.ToString());
        psi.UseShellExecute = false; psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = Encoding.UTF8; psi.StandardErrorEncoding = Encoding.UTF8;
        Process p = new Process();
        p.StartInfo = psi; p.EnableRaisingEvents = true;
        p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e) { Add(e.Data); };
        p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { Add(e.Data); };
        p.Exited += delegate { lock (gate) { if (proc == p) { State = "stopped"; exitedAt = DateTime.UtcNow; } } };
        try
        {
            p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
            lock (gate) { proc = p; State = "waiting"; }
        }
        catch (Exception e) { Add("Could not start the agent: " + e.Message); State = "stopped"; }
    }

    public void Stop()
    {
        Wanted = false;
        Process p;
        lock (gate) { p = proc; proc = null; State = "stopped"; }
        if (p != null) { try { if (!p.HasExited) p.Kill(); } catch { } try { p.Dispose(); } catch { } }
    }

    // restart the agent if it died on its own
    public void Watch(Config c)
    {
        bool dead;
        lock (gate) { dead = Wanted && (proc == null || proc.HasExited) && (DateTime.UtcNow - exitedAt).TotalSeconds > 5; }
        if (dead) { Add("The agent stopped - starting it again..."); Start(c); }
    }
}

static class AdbTool
{
    public static int Run(string args, out string output, int timeoutMs)
    {
        output = "";
        if (!File.Exists(Paths.Adb)) return -2;
        ProcessStartInfo psi = new ProcessStartInfo(Paths.Adb, args);
        psi.UseShellExecute = false; psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
        using (Process p = Process.Start(psi))
        {
            StringBuilder sb = new StringBuilder();
            p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
            p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
            p.BeginOutputReadLine(); p.BeginErrorReadLine();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return -1; }
            p.WaitForExit();
            lock (sb) output = sb.ToString();
            return p.ExitCode;
        }
    }

    // the Brick among what "adb devices" printed; listed = how many devices adb has at all, in any state
    static string PickBrick(string devices, out int listed)
    {
        listed = 0;
        foreach (string line in devices.Split('\n'))
        {
            string[] parts = line.Trim().Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2) continue;
            listed++;
            if (parts[1] == "device")
            {
                string r;
                if (Run("-s " + parts[0] + " shell \"test -d /mnt/SDCARD/Tools/tg5040 && echo yes\"", out r, 15000) == 0 && r.Trim() == "yes") return parts[0];
            }
        }
        return null;
    }

    // adb's background server on Windows can miss a device that is plugged in again: Windows lists its USB interface,
    // "adb devices" stays empty until the server is restarted. True when Windows has an adb interface now
    // (USB class FF, subclass 42, protocol 01 - any adb device), so the server is only restarted when there is one.
    static bool AdbInterfacePresent()
    {
        try
        {
            using (System.Management.ManagementObjectSearcher s = new System.Management.ManagementObjectSearcher("SELECT CompatibleID FROM Win32_PnPEntity WHERE PNPDeviceID LIKE 'USB\\\\VID[_]%' AND ConfigManagerErrorCode = 0"))
                foreach (System.Management.ManagementBaseObject d in s.Get())
                {
                    string[] ids = d["CompatibleID"] as string[];
                    if (ids == null) continue;
                    foreach (string id in ids) if (string.Equals(id, "USB\\Class_FF&SubClass_42&Prot_01", StringComparison.OrdinalIgnoreCase)) return true;
                }
        }
        catch { }
        return false;
    }

    static DateTime revivedAt = DateTime.MinValue;
    public static string FindBrick()
    {
        string o; int listed;
        if (Run("devices", out o, 15000) != 0) return null;
        string brick = PickBrick(o, out listed);
        if (brick != null || listed > 0) return brick;
        // Nothing listed although Windows has an adb interface: the server is stale (the cable was pulled and put back).
        // Restart it and look again - not when another device is listed, and not more often than every 20 seconds.
        if ((DateTime.UtcNow - revivedAt).TotalSeconds < 20 || !AdbInterfacePresent()) return null;
        revivedAt = DateTime.UtcNow;
        Run("kill-server", out o, 15000); Run("start-server", out o, 20000);
        for (int i = 0; i < 8; i++)
        {
            if (Run("devices", out o, 15000) != 0) return null;
            brick = PickBrick(o, out listed);
            if (brick != null || listed > 0) return brick;
            Thread.Sleep(700);
        }
        return null;
    }

    // copies the Brick app to the SD card; returns a message for the user
    public const string InstalledText = "The display app is installed on the Brick.";     // the one success result of InstallPak
    public static string InstallPak()
    {
        foreach (string f in Paths.PakFiles) if (!File.Exists(Paths.PakFile(f))) return "Missing file " + f + " in " + Paths.Pak;
        string dev = FindBrick();
        if (dev == null) return "Brick not found on USB.";
        string o;
        Run("-s " + dev + " shell \"" + Paths.MigratePak + "\"", out o, 20000);
            Run("-s " + dev + " shell \"mkdir -p " + Paths.PakDir + "\"", out o, 15000);
        foreach (string f in Paths.PakFiles)
            if (Run("-s " + dev + " push \"" + Paths.PakFile(f) + "\" " + Paths.PakDir + "/" + f + ".new", out o, 60000) != 0) return "Could not copy " + f + ": " + o.Trim();
        string sh = "cd " + Paths.PakDir + " && for f in " + string.Join(" ", Paths.PakFiles) + "; do mv -f $f.new $f; done; chmod 755 pcmon.elf launch.sh autolaunch.sh; sync; killall pcmon.elf 2>/dev/null; true";
        if (Run("-s " + dev + " shell \"" + sh + "\"", out o, 30000) != 0) return "Could not finish the install: " + o.Trim();
        return InstalledText;
    }

    public static string OpenOnBrick()
    {
        string dev = FindBrick();
        if (dev == null) return "Brick not found on USB.";
        string o;
        Run("-s " + dev + " shell \"sh " + Paths.PakDir + "/autolaunch.sh\"", out o, 20000);
        o = o.Trim();
        if (o.StartsWith("launched")) return "Opened the display on the Brick.";
        if (o == "running") return "The display is already open on the Brick.";
        if (o == "busy") return "The Brick is busy with a game or another tool. Go back to its menu and try again.";
        return "The display app is not on the Brick yet - install it from the Device page.";
    }
}

class TrayApp : ApplicationContext
{
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

    readonly NotifyIcon tray = new NotifyIcon();
    readonly Engine engine = new Engine();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    Config cfg = Config.Load();
    string shownState = "";
    IntPtr iconHandle = IntPtr.Zero;
    ToolStripMenuItem miStatus, miToggle;
    int conflictTick; string conflictShown = "";

    // hardware sensors + fan control run on their own thread so the menu never stutters
    readonly Hw hw = new Hw();
    readonly FanEngine fans = new FanEngine();
    Thread sensorThread;
    volatile bool stopping;
    int hwClosed;

    void SensorLoop()
    {
        hw.Open();
        while (!stopping)
        {
            try
            {
                hw.Labels = fans.Labels();
                Config now = cfg; hw.PowerEst = now.PowerEst; hw.PowerRest = now.PowerRest; hw.PowerEff = now.PowerEff;
                hw.Update();
                fans.Tick(hw);
                Directory.CreateDirectory(Paths.ConfigDir);
                File.WriteAllText(Paths.SensorFile, hw.FrameFragment() + CustomBlock.Fragment());
            }
            catch { }
            for (int i = 0; i < 10 && !stopping; i++) Thread.Sleep(100);
        }
    }

    // hand every fan back to automatic control; safe to call more than once and from any thread
    public const int GoodbyeSeconds = 5;
    // One line straight to the Brick through the same USB forward the agent uses: "bye=N" starts the countdown there.
    // The agent is stopped first - a normal frame arriving after the goodbye would call the countdown off.
    bool Goodbye()
    {
        try
        {
            engine.Stop();
            using (System.Net.Sockets.TcpClient c = new System.Net.Sockets.TcpClient())
            {
                IAsyncResult r = c.BeginConnect(System.Net.IPAddress.Loopback, 47800, null, null);
                if (!r.AsyncWaitHandle.WaitOne(800)) return false;
                c.EndConnect(r);
                byte[] b = Encoding.ASCII.GetBytes("pcmon1 bye=" + GoodbyeSeconds + "\n");
                c.GetStream().Write(b, 0, b.Length); c.GetStream().Flush();
                Thread.Sleep(200);                       // let the line leave before the connection goes
            }
            return true;
        }
        catch { return false; }
    }
    // Settings > "Preview": the same countdown now. Monitoring pauses for it and resumes afterwards.
    string PreviewGoodbye()
    {
        bool was = engine.Wanted;
        if (!Goodbye()) { if (was) engine.Start(cfg); return "The Brick did not answer - is the display open?"; }
        Thread.Sleep((GoodbyeSeconds + 3) * 1000);
        if (was) engine.Start(cfg);
        return "Countdown sent to the Brick" + (was && cfg.AutoLaunch ? " - its display opens again by itself in a moment" : "");
    }

    void ReleaseHardware()
    {
        if (Interlocked.Exchange(ref hwClosed, 1) != 0) return;
        stopping = true;
        try { fans.ReleaseAll(hw); } catch { }
        try { hw.Dispose(); } catch { }
        try { File.Delete(Paths.SensorFile); } catch { }
    }

    void SaveFans() { cfg.Extra = fans.Save(); cfg.Save(); }

    void ShowStudio() { StudioWindow.ShowFromTray(); }

    public TrayApp()
    {
        fans.Load(cfg.Extra);
        // whatever happens to the program, fans must not stay under a curve nobody is running
        AppDomain.CurrentDomain.ProcessExit += delegate { ReleaseHardware(); };
        AppDomain.CurrentDomain.UnhandledException += delegate { ReleaseHardware(); };
        Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { ReleaseHardware(); Environment.Exit(1); };
        // Windows is shutting down or restarting: the Brick counts down and closes its display. Signing out is not a shutdown.
        SystemEvents.SessionEnding += delegate(object s, SessionEndingEventArgs e)
        {
            if (e.Reason == SessionEndReasons.SystemShutdown && cfg.Goodbye && engine.Wanted)
            {
                Goodbye();
                // still here in 20 seconds = the shutdown was called off: carry on as before
                Thread back = new Thread(delegate() { Thread.Sleep(20000); engine.Start(cfg); }); back.IsBackground = true; back.Start();
            }
            ReleaseHardware();
        };
        sensorThread = new Thread(SensorLoop); sensorThread.IsBackground = true; sensorThread.Start();
        CustomBlock.Start();

        ContextMenuStrip m = new ContextMenuStrip();
        miStatus = new ToolStripMenuItem("..."); miStatus.Enabled = false;
        ToolStripMenuItem miOpen = new ToolStripMenuItem("Open Brick Studio", null, delegate { ShowStudio(); });
        miOpen.Font = new Font(miOpen.Font, FontStyle.Bold);
        miToggle = new ToolStripMenuItem("Pause monitoring", null, delegate { Toggle(); });
        m.Items.Add(miStatus);
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add(miOpen);
        m.Items.Add(miToggle);
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add(new ToolStripMenuItem("Exit", null, delegate { Quit(); }));
        m.Opening += delegate { RefreshMenu(); };

        tray.ContextMenuStrip = m;
        tray.Visible = true;
        tray.DoubleClick += delegate { ShowStudio(); };
        Startup.RefreshRunEntry();
        WireHost();
        UpdateIcon();

        if (cfg.Running) engine.Start(cfg);
        timer.Interval = 1000;
        timer.Tick += delegate
        {
            engine.Watch(cfg); UpdateIcon();
            // every 20 s: is another fan program running while a curve here is switched on? Say so once per program.
            if (++conflictTick % 20 == 5 && fans.AnyEnabled())
            {
                try
                {
                    bool board = false, gpu = false;
                    foreach (FanInfo f in hw.Fans) { FanConfig fc = fans.Get(f.Id); if (fc != null && fc.Enabled) { if (f.IsGpu) gpu = true; else board = true; } }
                    string names = FanConflicts.Names(FanConflicts.Relevant(FanConflicts.Scan(), board, gpu));
                    if (names.Length > 0 && names != conflictShown)
                        tray.ShowBalloonTip(10000, "Brick Studio - fan control conflict", names + " is running and also controls these fans. Two programs setting one fan fight each other. Close it, or switch the curve off on the Fans page.", ToolTipIcon.Warning);
                    conflictShown = names;
                }
                catch { }
            }
            if (Program.OpenWindow) { Program.OpenWindow = false; ShowStudio(); }
        };
        timer.Start();
    }

    string StateText()
    {
        if (!engine.Wanted) return "Monitoring paused";
        switch (engine.State)
        {
            case "live": return "Sending to the Brick";
            case "waiting": return "Waiting for the Brick (USB)";
            case "closed": return "Brick connected, display closed";
            default: return "Monitoring paused";
        }
    }

    string SensorLine()
    {
        if (!hw.Ready) return hw.Error.Length > 0 ? "Sensor error: " + hw.Error : "Opening sensors...";
        return "CPU " + (hw.CpuTemp > 0 ? hw.CpuTemp.ToString("F0") + " °C" : "temperature unavailable") + "  ·  " + hw.Fans.Count + " controllable fans" + (fans.AnyEnabled() ? "  ·  fan curve on" : "");
    }

    // what the Brick Studio window may ask of the tray program
    void WireHost()
    {
        if (SynchronizationContext.Current == null) SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        SynchronizationContext ui = SynchronizationContext.Current;
        AppHost.Hosted = true;
        AppHost.State = delegate { return engine.Wanted ? engine.State : "stopped"; };
        AppHost.SensorText = SensorLine;
        AppHost.Log = delegate { return engine.LogText(); };
        AppHost.Cfg = delegate { cfg.Save(); return Config.Load(); };
        AppHost.Apply = ApplyConfig;
        AppHost.Toggle = Toggle; AppHost.Hw = hw; AppHost.Fans = fans; AppHost.SaveFans = SaveFans;
        AppHost.Monitoring = delegate { return engine.Wanted; };
        AppHost.GoodbyePreview = PreviewGoodbye;
        // a second launch (Start menu, desktop icon) asks this instance to show its window
        Thread t = new Thread(delegate()
        {
            EventWaitHandle ev = Program.OpenSignal, ex = Program.ExitSignal;
            while (ev != null && ex != null && !stopping)
            {
                try
                {
                    int i = WaitHandle.WaitAny(new WaitHandle[] { ev, ex }, 500);
                    if (i == 0) ui.Post(delegate { ShowStudio(); }, null);
                    else if (i == 1) { ui.Post(delegate { Quit(); }, null); return; }     // installer / --exit: leave cleanly, fans back to automatic
                }
                catch { return; }
            }
        });
        t.IsBackground = true; t.Start();
    }

    string ApplyConfig(Config n)
    {
        string err = null;
        bool wasAdmin = cfg.RunAsAdmin;
        if (n.StartWithWindows != cfg.StartWithWindows || n.RunAsAdmin != cfg.RunAsAdmin)
        {
            err = Startup.Apply(n.StartWithWindows, n.RunAsAdmin);
            if (err != null) { n.StartWithWindows = cfg.StartWithWindows; n.RunAsAdmin = cfg.RunAsAdmin; }       // keep what Windows really has
        }
        bool restart = n.Theme != cfg.Theme || n.Page != cfg.Page || n.IntervalMs != cfg.IntervalMs || n.AutoLaunch != cfg.AutoLaunch
            || n.ClaudeUsage != cfg.ClaudeUsage || n.Media != cfg.Media || n.ReduceMotion != cfg.ReduceMotion || n.Led != cfg.Led || n.LedFx != cfg.LedFx || n.LedMs != cfg.LedMs || n.LedBright != cfg.LedBright;
        n.Running = engine.Wanted; n.Extra = cfg.Extra;
        cfg = n; cfg.Save();
        if (restart && engine.Wanted) engine.Start(cfg);
        // full sensor access was just granted: hand over to the elevated copy so it works now, not after the next sign-in
        if (err == null && n.RunAsAdmin && !wasAdmin && !Startup.IsAdmin()) { Program.RequestWindowOnNextStart(); RestartThroughTask(); }
        return err;
    }

    void RestartThroughTask()
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul & schtasks /Run /TN BrickStudio");
            psi.UseShellExecute = false; psi.CreateNoWindow = true;
            Process.Start(psi);
            Quit();
        }
        catch { }
    }
    static Color StateColor(string s)
    {
        switch (s) { case "live": return Color.FromArgb(74, 222, 128); case "waiting": return Color.FromArgb(255, 180, 84); case "closed": return Color.FromArgb(76, 194, 255); default: return Color.FromArgb(135, 148, 163); }
    }

    // icon: dark rounded tile with three slanted stripes in the status color
    public static Bitmap DrawIcon(int size, Color accent)
    {
        Bitmap b = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(b))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            float s = size / 32f, r = 7 * s;
            using (GraphicsPath p = new GraphicsPath())
            {
                RectangleF rc = new RectangleF(1 * s, 1 * s, 30 * s, 30 * s);
                p.AddArc(rc.X, rc.Y, r * 2, r * 2, 180, 90); p.AddArc(rc.Right - r * 2, rc.Y, r * 2, r * 2, 270, 90);
                p.AddArc(rc.Right - r * 2, rc.Bottom - r * 2, r * 2, r * 2, 0, 90); p.AddArc(rc.X, rc.Bottom - r * 2, r * 2, r * 2, 90, 90);
                p.CloseFigure();
                using (SolidBrush bg = new SolidBrush(Color.FromArgb(22, 28, 37))) g.FillPath(bg, p);
            }
            using (SolidBrush fg = new SolidBrush(accent))
                for (int i = 0; i < 3; i++)
                {
                    float x = (3 + i * 8) * s;
                    g.FillPolygon(fg, new PointF[] { new PointF(x + 6 * s, 8 * s), new PointF(x + 11 * s, 8 * s), new PointF(x + 5 * s, 24 * s), new PointF(x, 24 * s) });
                }
        }
        return b;
    }

    void UpdateIcon()
    {
        string s = engine.State;
        string tip = "Brick Studio - " + StateText();
        if (tray.Text != tip) tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        if (s == shownState) return;
        shownState = s;
        using (Bitmap b = DrawIcon(32, StateColor(s)))
        {
            IntPtr h = b.GetHicon();
            tray.Icon = Icon.FromHandle(h);
            if (iconHandle != IntPtr.Zero) DestroyIcon(iconHandle);
            iconHandle = h;
        }
    }

    void RefreshMenu()
    {
        miStatus.Text = StateText();
        miToggle.Text = engine.Wanted ? "Pause monitoring" : "Resume monitoring";
    }
    void Toggle()
    {
        if (engine.Wanted) engine.Stop(); else engine.Start(cfg);
        cfg.Running = engine.Wanted; cfg.Save();
        UpdateIcon();
    }

    void Quit()
    {
        StudioWindow.CloseFromTray();
        timer.Stop();
        cfg.Running = engine.Wanted; cfg.Save();
        engine.Stop();
        ReleaseHardware();
        tray.Visible = false; tray.Dispose();
        if (iconHandle != IntPtr.Zero) DestroyIcon(iconHandle);
        ExitThread();
    }
}

static class Program
{
    public static EventWaitHandle OpenSignal, ExitSignal;
    public static bool OpenWindow;
    static string OpenFlag { get { return Path.Combine(Paths.ConfigDir, "open-window.flag"); } }
    public static void RequestWindowOnNextStart() { try { Directory.CreateDirectory(Paths.ConfigDir); File.WriteAllText(OpenFlag, ""); } catch { } }
    static EventWaitHandle MakeSignal(string name)
    {
        try
        {
            // the elevated copy must accept the signal from a normal-rights launch of the same user
            System.Security.AccessControl.EventWaitHandleSecurity sec = new System.Security.AccessControl.EventWaitHandleSecurity();
            sec.AddAccessRule(new System.Security.AccessControl.EventWaitHandleAccessRule(WindowsIdentity.GetCurrent().User,
                System.Security.AccessControl.EventWaitHandleRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
            bool made;
            return new EventWaitHandle(false, EventResetMode.AutoReset, name, out made, sec);
        }
        catch { return null; }
    }
    static bool Signal(string name)
    {
        try { using (EventWaitHandle e = EventWaitHandle.OpenExisting(name, System.Security.AccessControl.EventWaitHandleRights.Modify)) { e.Set(); return true; } }
        catch { return false; }
    }
    static void SignalOpen() { Signal("Local\\PCMonitorOpen"); }
    // BrickStudio.exe --exit : asks the running copy to leave the way the tray menu's Exit does (fans released first).
    // Exit code 0 = nothing is running any more, 1 = it did not leave in time.
    static int ExitRunning()
    {
        if (!Signal("Local\\PCMonitorExit")) return Process.GetProcessesByName("BrickStudio").Length + Process.GetProcessesByName("PCMonitor").Length <= 1 ? 0 : 1;
        for (int i = 0; i < 60; i++)
        {
            Thread.Sleep(250);
            bool free; try { using (Mutex m = new Mutex(false, "Local\\PCMonitorTray", out free)) { } } catch { free = false; }
            if (free) return 0;
        }
        return 1;
    }
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length >= 1 && args[0] == "--exit") return ExitRunning();
        if (args.Length >= 1 && args[0] == "--register-task")
            return Startup.IsAdmin() ? Startup.RegisterTask(args.Length >= 2 ? args[1] : WindowsIdentity.GetCurrent().Name) : 1;
        if (args.Length >= 1 && args[0] == "--unregister-task")
            return Startup.IsAdmin() ? Startup.UnregisterTask() : 1;
        if (args.Length >= 2 && args[0] == "--dump-sensors")    // diagnostics: list every sensor and controllable fan
        {
            try
            {
                using (Hw hw = new Hw())
                {
                    hw.Open();
                    Thread.Sleep(1500);                           // some sensors need a second reading
                    hw.Update();
                    File.WriteAllText(args[1], "admin=" + Startup.IsAdmin() + "\r\n" + hw.Dump() + "\r\nfragment:" + hw.FrameFragment() + "\r\n", Encoding.UTF8);
                }
                return 0;
            }
            catch (Exception e) { try { File.WriteAllText(args[1], "FAILED: " + e, Encoding.UTF8); } catch { } return 4; }
        }
        if (args.Length >= 3 && args[0] == "--custom-block-test")   // diagnostics: one request with the given setup file, then what the Brick would get
        {
            try { File.WriteAllText(args[2], CustomBlock.Test(args[1]) + "\r\n", Encoding.UTF8); return 0; }
            catch (Exception e) { try { File.WriteAllText(args[2], "FAILED: " + e.Message, Encoding.UTF8); } catch { } return 4; }
        }
        if (args.Length >= 1 && args[0] == "--drop-zone") return DropZone.Run(args);                    // the helper that takes dropped pictures, at normal rights (see DropZone.cs)
        if (args.Length >= 1 && args[0] == "--studio") return StudioWindow.RunStandalone();              // Brick Studio on its own (no tray, no agent)
        if (args.Length >= 2 && args[0] == "--studio-shell") return StudioSelfTest.Shell(args[1]);
        if (args.Length >= 3 && args[0] == "--studio-screens") return StudioSelfTest.Screens(args[1], args[2]);
        if (args.Length >= 4 && args[0] == "--studio-logos") return StudioSelfTest.Logos(args[1], args[2], args[3]);
        if (args.Length >= 4 && args[0] == "--studio-ux") return StudioSelfTest.Ux(args[1], args[2], args[3]);
        if (args.Length >= 4 && args[0] == "--studio-flow") return StudioSelfTest.Flow(args[1], args[2], args[3]);
        if (args.Length >= 3 && args[0] == "--studio-templates") return StudioSelfTest.TemplatesRun(args[1], args[2]);
        if (args.Length >= 4 && args[0] == "--studio-demo") return StudioSelfTest.Demo(args[1], args[2], args[3], args.Length >= 5 && args[4] == "dash");     // build + apply the showcase scene
        if (args.Length >= 2 && args[0] == "--studio-shot") return StudioSelfTest.Shot(args[1]);         // open as a user would and save a picture
        if (args.Length >= 4 && args[0] == "--studio-selftest") return StudioSelfTest.Run(args[1], args[2], args[3]);   // scripted acceptance run
        if (args.Length >= 2 && args[0] == "--write-icon")      // build helper: saves the icon artwork as PNGs
        {
            foreach (int s in new int[] { 16, 32, 48, 256 })
                using (Bitmap b = TrayApp.DrawIcon(s, Color.FromArgb(76, 194, 255))) b.Save(Path.Combine(args[1], "icon-" + s + ".png"), System.Drawing.Imaging.ImageFormat.Png);
            return 0;
        }

        // ---- one program, one instance: a second launch only asks the first to show its window
        bool background = Array.IndexOf(args, "--background") >= 0, noElevate = Array.IndexOf(args, "--no-elevate") >= 0;
        bool created = false;
        Mutex mutex = null;
        try { mutex = new Mutex(true, "Local\\PCMonitorTray", out created); } catch { created = false; }
        if (!created)
        {
            if (!background) SignalOpen();
            return 0;
        }
        Config c0 = Config.Load();
        bool admin = Startup.IsAdmin();
        string hop = Path.Combine(Paths.ConfigDir, "hop.stamp");
        bool recentHop = false;
        try { recentHop = File.Exists(hop) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(hop)).TotalSeconds < 20; } catch { }
        // Full sensor access is on but this copy was started without it (Start menu, installer): let the
        // scheduled task start the elevated copy instead, so CPU temperature never silently disappears.
        if (!admin && !noElevate && !recentHop && c0.RunAsAdmin && Paths.InstalledInProgramFiles && Startup.TaskExists())
        {
            try { Directory.CreateDirectory(Paths.ConfigDir); File.WriteAllText(hop, ""); } catch { }
            if (!background) RequestWindowOnNextStart();
            try { mutex.ReleaseMutex(); mutex.Dispose(); } catch { }
            if (Startup.RunTask()) return 0;
            try { mutex = new Mutex(true, "Local\\PCMonitorTray", out created); } catch { }
        }
        bool flagged = false;
        try { flagged = File.Exists(OpenFlag) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(OpenFlag)).TotalSeconds < 60; File.Delete(OpenFlag); } catch { }
        // started by the sign-in task of an older install (no --background argument): stay in the tray
        bool legacyTask = admin && args.Length == 0 && c0.RunAsAdmin && Paths.InstalledInProgramFiles;
        OpenWindow = flagged || (!background && !legacyTask);
        OpenSignal = MakeSignal("Local\\PCMonitorOpen"); ExitSignal = MakeSignal("Local\\PCMonitorExit");
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new TrayApp());
        GC.KeepAlive(mutex);
        return 0;
    }
}
