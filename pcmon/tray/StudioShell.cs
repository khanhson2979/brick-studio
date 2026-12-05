// Brick Studio: the one window of the product. Five destinations share it -
//   DEVICE (is the Brick ready?), TEMPLATES (pick a look), STUDIO (edit it), FANS (fan curves), SETTINGS (how the PC side behaves).
// The tray icon owns monitoring; this window only talks to it through AppHost, so opening the editor
// never starts a second collector or a second USB connection.
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;

// What the tray process offers to the window. Every member is null when the window runs on its own (--studio).
static class AppHost
{
    public static bool Hosted;
    public static Func<string> State;            // live | waiting | closed | stopped
    public static Func<string> SensorText;       // one line about sensors, for people
    public static Func<string> Log;              // agent log
    public static Func<Config> Cfg;
    public static Func<Config, string> Apply;    // saves + restarts what is needed; returns an error text or null
    public static Action Toggle;
    public static Hw Hw; public static FanEngine Fans; public static Action SaveFans;     // fan curves (see StudioFans.cs)
    public static Func<bool> Monitoring;
    public static Func<string> GoodbyePreview;   // runs the shutdown countdown on the Brick now; blocks for its length, returns a sentence
}

partial class StudioWindow
{
    string dest = "studio";
    Border pageHost; FrameworkElement studioCrumb;
    readonly Dictionary<string, RadioButton> navBtns = new Dictionary<string, RadioButton>();
    static readonly string AppliedFile = Path.Combine(Paths.ConfigDir, "applied.txt");

    UIElement BuildNav()
    {
        Border seg = new Border(); seg.Background = FieldBg; seg.CornerRadius = new CornerRadius(7); seg.Padding = new Thickness(3); seg.Height = 30; seg.Margin = new Thickness(18, 0, 0, 0);
        StackPanel p = new StackPanel(); p.Orientation = Orientation.Horizontal;
        foreach (string id0 in new string[] { "device", "templates", "studio", "fans", "lights", "settings" })
        {
            string id = id0;
            RadioButton r = SegItem(char.ToUpper(id[0]) + id.Substring(1), "nav", delegate { Nav(id); });
            WindowChrome.SetIsHitTestVisibleInChrome(r, true);
            navBtns[id] = r; p.Children.Add(r);
        }
        seg.Child = p; WindowChrome.SetIsHitTestVisibleInChrome(seg, true);
        return seg;
    }

    public string Destination { get { return dest; } }
    public void Nav(string d)
    {
        string tab = d == "custom" ? "settings" : d;          // the custom-block page belongs to Settings and has no tab of its own
        if (!navBtns.ContainsKey(tab)) { d = "studio"; tab = d; }
        dest = d;
        if (navBtns[tab].IsChecked != true) navBtns[tab].IsChecked = true;
        if (studioCrumb != null) studioCrumb.Visibility = d == "studio" ? Visibility.Visible : Visibility.Collapsed;
        if (d == "studio") { pageHost.Visibility = Visibility.Collapsed; pageHost.Child = null; Dirty(); return; }
        pageHost.Child = d == "device" ? DevicePage() : d == "templates" ? TemplatesPage() : d == "fans" ? FansPage() : d == "lights" ? LightsPage() : d == "custom" ? CustomPage() : SettingsPage();
        pageHost.Visibility = Visibility.Visible;
    }

    // ---------------------------------------------------------------- page furniture
    StackPanel PageBody(string title, string sub, out ScrollViewer sv)
    {
        StackPanel col = new StackPanel(); col.MaxWidth = 920; col.Margin = new Thickness(40, 32, 40, 40); col.HorizontalAlignment = HorizontalAlignment.Center; col.MinWidth = 640;
        TextBlock h = TH(title, 24, Ink); col.Children.Add(h);
        TextBlock s = T(sub, 13, Dim); s.Margin = new Thickness(0, 6, 0, 22); s.TextWrapping = TextWrapping.Wrap; col.Children.Add(s);
        sv = new ScrollViewer(); sv.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; sv.Content = col; sv.Background = Bg1;
        return col;
    }
    Border CardBox(UIElement child)
    {
        Border b = new Border(); b.Background = Bg2; b.BorderBrush = Hex("2F342F"); b.BorderThickness = new Thickness(1); b.CornerRadius = new CornerRadius(10); b.Margin = new Thickness(0, 0, 0, 14); b.Child = child;
        return b;
    }
    static TextBlock Wrap(TextBlock t) { t.TextWrapping = TextWrapping.Wrap; t.LineHeight = 18; return t; }
    // one line of a card: title + explanation on the left, a control on the right
    FrameworkElement Row(string title, string desc, UIElement control, bool last)
    {
        Border b = new Border(); b.Padding = new Thickness(18, 13, 18, 13); b.BorderBrush = Line2; b.BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1);
        DockPanel d = new DockPanel();
        if (control != null) { FrameworkElement fe = control as FrameworkElement; if (fe != null) { fe.VerticalAlignment = VerticalAlignment.Center; fe.Margin = new Thickness(18, 0, 0, 0); } DockPanel.SetDock(control, Dock.Right); d.Children.Add(control); }
        StackPanel s = new StackPanel(); s.VerticalAlignment = VerticalAlignment.Center;
        s.Children.Add(T(title, 13, Ink));
        if (desc != null) { TextBlock t = Wrap(T(desc, 12, Dim)); t.Margin = new Thickness(0, 3, 0, 0); s.Children.Add(t); }
        d.Children.Add(s); b.Child = d;
        return b;
    }
    FrameworkElement Section(string caps, params FrameworkElement[] rows)
    {
        StackPanel s = new StackPanel();
        s.Children.Add(M(Caps(caps), 2, 8, 0, 8));
        StackPanel inner = new StackPanel(); foreach (FrameworkElement r in rows) inner.Children.Add(r);
        s.Children.Add(CardBox(inner));
        return s;
    }
    CheckBox Switch(bool on, Action<bool> set)
    {
        CheckBox sw = new CheckBox(); sw.Style = S("Switch"); sw.IsChecked = on;
        sw.Checked += delegate { set(true); }; sw.Unchecked += delegate { set(false); };
        return sw;
    }
    Button Solid(string text, Action act) { Button b = new Button(); b.Style = S("Primary"); b.Content = text; b.Click += delegate { act(); }; return b; }
    Button Quiet(string text, Action act) { Button b = Btn(null, text, null, act); b.Background = Bg3; b.Padding = new Thickness(12, 0, 12, 0); b.Height = 30; return b; }

    // ================================================================ DEVICE
    class Probe
    {
        public string Serial, Firmware = "", Scene = ""; public bool Supported, App, UpToDate, Running, Done; public int Screens;
        public int Battery = -1, FullSeconds = -1; public string BatStatus = "";      // the Brick's own battery report; -1 = not read
        public bool BatteryLow { get { return Battery >= 0 && Battery <= LowBattery; } }
        // "2 %  ·  charging  ·  the Brick estimates 13 h to full"
        public string BatteryText()
        {
            if (Battery < 0) return "-";
            string s = Battery + " %";
            if (BatStatus.Length > 0) s += "  ·  " + BatStatus.ToLowerInvariant();
            if (BatStatus == "Charging" && FullSeconds > 600) s += "  ·  the Brick estimates " + (FullSeconds >= 5400 ? Math.Round(FullSeconds / 3600.0) + " h" : Math.Round(FullSeconds / 60.0) + " min") + " to full";
            return s;
        }
    }
    // one number from the sensor file the tray writes every second (null = not there, or the file is stale)
    static string SensorToken(string key)
    {
        try
        {
            if ((DateTime.Now - File.GetLastWriteTime(Paths.SensorFile)).TotalSeconds > 6) return null;
            foreach (string t in File.ReadAllText(Paths.SensorFile).Split(' ')) if (t.StartsWith(key + "=")) return t.Substring(key.Length + 1);
        }
        catch { }
        return null;
    }
    const int LowBattery = 15;                 // percent; below this the LEDs get dim and the Brick may switch off
    const string LowBatteryText = "The Brick's battery is nearly empty. Its LEDs get dim at this level whatever is set here, and the Brick may switch off. A PC USB port charges slowly while the display is on - charge it from a wall charger for a while.";
    Probe probe = new Probe(); bool probing; DateTime probeAt = DateTime.MinValue; StackPanel deviceRows; TextBox diagBox;

    static string Md5(string file)
    {
        try { using (MD5 m = MD5.Create()) using (FileStream f = File.OpenRead(file)) return BitConverter.ToString(m.ComputeHash(f)).Replace("-", "").ToLowerInvariant(); }
        catch { return ""; }
    }
    void StartProbe()
    {
        if (probing) return;
        probing = true;
        ThreadPool.QueueUserWorkItem(delegate
        {
            Probe p = new Probe();
            try
            {
                p.Serial = AdbTool.FindBrick();
                if (p.Serial != null)
                {
                    p.Supported = true;                          // FindBrick only answers for the tg5040 tools folder
                    string o, a = "-s " + p.Serial + " shell ";
                    if (AdbTool.Run(a + "\"head -1 /mnt/SDCARD/.system/version.txt 2>/dev/null\"", out o, 15000) == 0) p.Firmware = o.Trim();
                    string sums = "";
                    AdbTool.Run(a + "\"cd " + Paths.PakDir + " 2>/dev/null && md5sum pcmon.elf fonts.bin launch.sh autolaunch.sh 2>/dev/null; pidof pcmon.elf >/dev/null && echo RUNNING; grep -c '^S ' scene.txt 2>/dev/null | sed 's/^/SCREENS /'; test -f scene.txt && echo SCENE\"", out sums, 20000);
                    p.App = sums.Contains("pcmon.elf");
                    p.Running = sums.Contains("RUNNING");
                    p.UpToDate = p.App;
                    foreach (string f in Paths.PakFiles)
                    {
                        string local = Md5(Paths.PakFile(f));
                        if (local.Length == 0 || !sums.Contains(local)) p.UpToDate = false;
                    }
                    string bat;
                    if (AdbTool.Run(a + "\"B=/sys/class/power_supply/axp2202-battery; echo BAT $(cat $B/capacity 2>/dev/null) $(cat $B/status 2>/dev/null | tr ' ' '_') $(cat $B/time_to_full_now 2>/dev/null)\"", out bat, 15000) == 0)
                    {
                        string[] w = bat.Trim().Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        int v;
                        if (w.Length >= 2 && w[0] == "BAT" && int.TryParse(w[1], out v) && v >= 0 && v <= 100)
                        {
                            p.Battery = v;
                            if (w.Length >= 3) p.BatStatus = w[2].Replace('_', ' ');
                            if (w.Length >= 4 && int.TryParse(w[3], out v)) p.FullSeconds = v;
                        }
                    }
                    if (sums.Contains("SCENE")) { p.Scene = "custom"; int i = sums.IndexOf("SCREENS "); if (i >= 0) int.TryParse(sums.Substring(i + 8).Split('\n')[0].Trim(), out p.Screens); if (p.Screens < 1) p.Screens = 1; }
                }
            }
            catch { }
            p.Done = true;
            try
            {
                Dispatcher.BeginInvoke((Action)delegate
                {
                    bool lowBefore = probe.BatteryLow;
                    probe = p; probing = false; probeAt = DateTime.UtcNow;
                    if (dest == "device") FillDevice();
                    else if (dest == "lights" && lowBefore != p.BatteryLow) Nav("lights");      // the low-battery note appears or goes
                });
            }
            catch { probing = false; }
        });
    }

    FrameworkElement StatusRow(string state, string title, string value, UIElement action, bool last)
    {
        Border dot = new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(5), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        dot.Background = state == "ok" ? Matcha : state == "warn" ? Warn : Faint;
        Border b = new Border(); b.Padding = new Thickness(18, 12, 18, 12); b.BorderBrush = Line2; b.BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1);
        DockPanel d = new DockPanel();
        DockPanel.SetDock(dot, Dock.Left); d.Children.Add(dot);
        if (action != null) { DockPanel.SetDock(action, Dock.Right); ((FrameworkElement)action).Margin = new Thickness(16, 0, 0, 0); d.Children.Add(action); }
        TextBlock t = T(title, 13, Soft); t.Width = 190; DockPanel.SetDock(t, Dock.Left); d.Children.Add(t);
        TextBlock v = Wrap(T(value, 13, state == "idle" ? Dim : Ink)); d.Children.Add(v);
        b.Child = d; return b;
    }

    string AppliedName() { try { return File.ReadAllText(AppliedFile).Trim(); } catch { return ""; } }

    void DeviceJob(string busyText, Func<string> job)
    {
        Busy(busyText);
        ThreadPool.QueueUserWorkItem(delegate
        {
            string msg; try { msg = job(); } catch (Exception e) { msg = "Error: " + e.Message; }
            try { Dispatcher.BeginInvoke((Action)delegate { Busy(null); Toast(msg); lastDevicePoll = -10; StartProbe(); }); } catch { }
        });
    }

    void FillDevice()
    {
        if (deviceRows == null) return;
        deviceRows.Children.Clear();
        Probe p = probe; bool has = p.Serial != null;
        string st = AppHost.State != null ? AppHost.State() : "";
        bool admin = Startup.IsAdmin();

        // ---- the one next step
        string stepTitle, stepText; Button stepBtn = null;
        if (!p.Done) { stepTitle = "Looking for the Brick..."; stepText = "Checking the USB connection."; }
        else if (!has) { stepTitle = "Connect the TrimUI Brick"; stepText = "Plug the Brick into this PC with a USB data cable and switch it on. It appears here by itself."; stepBtn = Quiet("Check again", delegate { StartProbe(); }); }
        else if (!p.App) { stepTitle = "Install the display app on the Brick"; stepText = "Copies Brick Studio into the Brick's Tools folder. Nothing else on the SD card is touched and no firmware is changed."; stepBtn = Solid("Install app", delegate { DeviceJob("Installing on the Brick...", AdbTool.InstallPak); }); }
        else if (!p.UpToDate) { stepTitle = "Update the app on the Brick"; stepText = "The Brick has an older version of the display app than this PC. Your themes stay as they are."; stepBtn = Solid("Update app", delegate { DeviceJob("Updating the Brick...", delegate { string r = AdbTool.InstallPak(); AdbTool.OpenOnBrick(); return r; }); }); }
        else if (p.Scene.Length == 0) { stepTitle = "Pick a look"; stepText = "The Brick is ready and shows the built-in dashboard. Choose a template to make it yours."; stepBtn = Solid("Choose a template", delegate { Nav("templates"); }); }
        else if (!p.Running) { stepTitle = "Open the display on the Brick"; stepText = "Everything is installed. The app is closed on the Brick right now."; stepBtn = Solid("Open on Brick", delegate { DeviceJob("Opening...", AdbTool.OpenOnBrick); }); }
        else { stepTitle = "Everything is working"; stepText = "The Brick is showing your theme. Change it any time in Studio."; stepBtn = Quiet("Open Studio", delegate { Nav("studio"); }); }
        DockPanel sd = new DockPanel(); sd.Margin = new Thickness(20, 18, 20, 18);
        if (stepBtn != null) { stepBtn.VerticalAlignment = VerticalAlignment.Center; stepBtn.Margin = new Thickness(20, 0, 0, 0); DockPanel.SetDock(stepBtn, Dock.Right); sd.Children.Add(stepBtn); }
        StackPanel ss = new StackPanel(); ss.Children.Add(TH(stepTitle, 17, Ink)); TextBlock stx = Wrap(T(stepText, 13, Dim)); stx.Margin = new Thickness(0, 5, 0, 0); ss.Children.Add(stx);
        sd.Children.Add(ss);
        Border step = CardBox(sd); step.BorderBrush = p.Done && has && p.App && p.UpToDate && p.Running ? Hex("3F453F") : Matcha;
        deviceRows.Children.Add(step);

        // ---- status
        string mon = st == "live" ? "Sending this PC's numbers to the Brick" : st == "waiting" ? "Waiting for the Brick" : st == "closed" ? "Ready - the app is closed on the Brick" : st == "stopped" ? "Paused" : "Not running in this window (start Brick Studio from the Start menu)";
        Button monBtn = AppHost.Toggle == null ? null : Quiet(AppHost.Monitoring() ? "Pause" : "Resume", delegate { AppHost.Toggle(); FillDevice(); });
        string sens = AppHost.SensorText != null ? AppHost.SensorText() : "";
        Button sensBtn = !admin && AppHost.Hosted ? Quiet("Turn on", delegate { Nav("settings"); Toast("Switch on \"Full sensor access\" below"); }) : null;
        StackPanel rows = new StackPanel();
        rows.Children.Add(StatusRow(has ? "ok" : (p.Done ? "warn" : "idle"), "Device", !p.Done ? "Checking..." : has ? "TrimUI Brick  ·  " + p.Serial : "Not connected", null, false));
        rows.Children.Add(StatusRow(has && p.Supported ? "ok" : "idle", "Firmware", !has ? "-" : (p.Firmware.Length > 0 ? p.Firmware : "NextUI") + "  ·  supported", null, false));
        rows.Children.Add(StatusRow(!has ? "idle" : p.App ? (p.UpToDate ? "ok" : "warn") : "warn", "Display app", !has ? "-" : !p.App ? "Not installed" : p.UpToDate ? "Installed, up to date" + (p.Running ? "  ·  open" : "  ·  closed") : "Installed - update available",
            has && p.App ? Quiet(p.UpToDate ? "Repair" : "Update", delegate { DeviceJob("Copying the app to the Brick...", delegate { string r = AdbTool.InstallPak(); AdbTool.OpenOnBrick(); return r; }); }) : null, false));
        rows.Children.Add(StatusRow(!has || p.Battery < 0 ? "idle" : p.BatteryLow ? "warn" : "ok", "Brick battery", !has ? "-" : p.BatteryText() + (p.BatteryLow ? "\n" + LowBatteryText : ""), null, false));
        rows.Children.Add(StatusRow(st == "live" ? "ok" : st == "stopped" || st == "" ? "warn" : "idle", "Monitoring", mon, monBtn, false));
        rows.Children.Add(StatusRow(admin ? "ok" : "warn", "Sensors", admin ? (sens.Length > 0 ? sens : "Full access") : "Basic - CPU temperature and fan speeds need full sensor access", sensBtn, false));
        string theme = !has || !p.App ? "-" : p.Scene.Length == 0 ? "Built-in dashboard" : (AppliedName().Length > 0 ? AppliedName() : "Custom theme") + "  ·  " + p.Screens + (p.Screens == 1 ? " screen" : " screens");
        rows.Children.Add(StatusRow(has && p.App ? "ok" : "idle", "Active theme", theme,
            has && p.App && p.Scene.Length > 0 ? Quiet("Use built-in", delegate { DeviceJob("Removing the theme...", delegate { string r = SceneOps.RemoveFromBrick(); try { File.Delete(AppliedFile); } catch { } return r; }); }) : null, true));
        deviceRows.Children.Add(M(Caps("Status"), 2, 8, 0, 8));
        deviceRows.Children.Add(CardBox(rows));

        // ---- diagnostics (collapsed)
        Expander ex = new Expander(); ex.Header = "Diagnostics"; ex.Foreground = Soft; ex.Margin = new Thickness(2, 6, 0, 0);
        StackPanel dg = new StackPanel(); dg.Margin = new Thickness(0, 10, 0, 0);
        diagBox = new TextBox(); diagBox.IsReadOnly = true; diagBox.FontFamily = Mono; diagBox.FontSize = 11.5; diagBox.Height = 220; diagBox.TextWrapping = TextWrapping.NoWrap;
        diagBox.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; diagBox.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        diagBox.Background = FieldBg; diagBox.Foreground = Soft; diagBox.BorderBrush = Line2; diagBox.Padding = new Thickness(10);
        diagBox.Text = DiagText();
        dg.Children.Add(diagBox);
        StackPanel db = HStack(Quiet("Refresh", delegate { diagBox.Text = DiagText(); }), M(Quiet("Copy", delegate { try { Clipboard.SetText(diagBox.Text); Toast("Copied"); } catch { } }), 8, 0, 0, 0),
            M(Quiet("Open on Brick", delegate { DeviceJob("Opening...", AdbTool.OpenOnBrick); }), 8, 0, 0, 0));
        db.Margin = new Thickness(0, 10, 0, 0); dg.Children.Add(db);
        ex.Content = dg;
        deviceRows.Children.Add(ex);
    }
    string DiagText()
    {
        StringBuilder sb = new StringBuilder();
        Probe p = probe;
        sb.AppendLine("Brick Studio " + File.GetLastWriteTime(Paths.Exe).ToString("yyyy-MM-dd HH:mm") + "  ·  administrator: " + (Startup.IsAdmin() ? "yes" : "no") + "  ·  installed: " + (Paths.InstalledInProgramFiles ? "yes" : "no (development copy)"));
        // This text is made to be pasted into a bug report, so what belongs to the owner is left out of it: the
        // Brick's serial number is shortened, and the computer name, what is playing, the Claude plan and the
        // custom block's title and values are hidden in the last frame. Paths inside the user profile lose the name.
        string serial = p.Serial ?? "", shown = serial.Length > 4 ? new string('*', serial.Length - 4) + serial.Substring(serial.Length - 4) : serial;
        sb.AppendLine("Device: " + (serial.Length > 0 ? shown : "none") + "  firmware: " + p.Firmware + "  app: " + (p.App ? (p.UpToDate ? "current" : "outdated") : "missing") + "  open: " + p.Running + "  battery: " + p.BatteryText());
        sb.AppendLine("Monitoring: " + (AppHost.State != null ? AppHost.State() : "not hosted") + "  ·  " + (AppHost.SensorText != null ? AppHost.SensorText() : ""));
        string frame = SceneOps.LiveLine();
        if (frame != null) frame = System.Text.RegularExpressions.Regex.Replace(frame, @"\b(host|mt|ma|mapp|cplan|xt|xs|xv|xu|xr|xn)=\S+", "$1=(hidden)");
        sb.AppendLine("Last frame: " + (frame == null ? "none in the last seconds" : frame));
        sb.AppendLine();
        string log = AppHost.Log != null ? AppHost.Log() : "(the log lives in the tray program)";
        if (serial.Length > 4) log = log.Replace(serial, shown);
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 3) log = System.Text.RegularExpressions.Regex.Replace(log, System.Text.RegularExpressions.Regex.Escape(home), "%USERPROFILE%", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        sb.AppendLine(log);
        return sb.ToString();
    }

    UIElement DevicePage()
    {
        ScrollViewer sv; StackPanel col = PageBody("Device", "Your TrimUI Brick, the display app on it, and whether this PC is sending numbers.", out sv);
        deviceRows = new StackPanel(); col.Children.Add(deviceRows);
        FillDevice(); StartProbe();
        return sv;
    }

    // ================================================================ TEMPLATES
    Button TemplateCard(string title, string note, double w, double h, Action<Image> thumb, Action click)
    {
        Button b = new Button(); b.Style = S("Card"); b.Width = w; b.Height = h; b.Margin = new Thickness(0, 0, 14, 14); b.Padding = new Thickness(0);
        DockPanel d = new DockPanel(); d.Margin = new Thickness(1);
        StackPanel cap = new StackPanel(); cap.Margin = new Thickness(12, 8, 10, 10); DockPanel.SetDock(cap, Dock.Bottom);
        TextBlock n = T(title, 13, Ink); n.TextTrimming = TextTrimming.CharacterEllipsis; cap.Children.Add(n);
        if (note != null) { TextBlock s = T(note, 11.5, Titan); s.TextTrimming = TextTrimming.CharacterEllipsis; s.Margin = new Thickness(0, 2, 0, 0); cap.Children.Add(s); }
        d.Children.Add(cap);
        Grid tile = new Grid(); tile.ClipToBounds = true; tile.Background = Hex("121512");
        Image img = new Image(); img.Stretch = Stretch.UniformToFill; RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        thumb(img); tile.Children.Add(img); d.Children.Add(tile); b.Content = d;
        b.Click += delegate { click(); };
        return b;
    }
    void UseTemplate(string id, bool apply)
    {
        NewFromTemplate(id);
        Nav("studio");
        if (apply) ApplyToBrick();
    }
    UIElement TemplatesPage()
    {
        ScrollViewer sv; StackPanel col = PageBody("Templates", "Start from a finished look. Every part of it can be changed afterwards in Studio.", out sv);
        col.MaxWidth = 960;
        templateImages.Clear();

        // ---- featured: PLAN K
        Template pk = Templates.Find(delegate(Template q) { return q.Id == "plank"; });
        Grid f = new Grid(); f.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(420) }); f.ColumnDefinitions.Add(new ColumnDefinition());
        Border shot = new Border(); shot.CornerRadius = new CornerRadius(9, 0, 0, 9); shot.ClipToBounds = true; shot.Background = Hex("121512"); shot.Height = 315;
        Image fi = new Image(); fi.Stretch = Stretch.UniformToFill; RenderOptions.SetBitmapScalingMode(fi, BitmapScalingMode.HighQuality);
        BitmapSource fbs; if (templateThumbs.TryGetValue("plank", out fbs)) fi.Source = fbs; templateImages["plank"] = fi; shot.Child = fi;
        f.Children.Add(shot);
        StackPanel ft = new StackPanel(); ft.Margin = new Thickness(26, 24, 24, 20); Grid.SetColumn(ft, 1);
        ft.Children.Add(Caps("Default"));
        ft.Children.Add(M(TH("PLAN K", 26, Ink), 0, 6, 0, 0));
        ft.Children.Add(M(Wrap(T("Large numerals on graphite, matcha accents, thin rules. Three screens the Brick can flip through:", 13, Dim)), 0, 8, 0, 10));
        foreach (string line in new string[] { "01  System - CPU, GPU, memory, drives, network", "02  Cooling and AI - pump, coolant, fans, Claude usage", "03  Media - what is playing on this PC" })
            ft.Children.Add(M(TM(line, 12, Soft), 0, 3, 0, 0));
        StackPanel fb = HStack(Solid("Use on Brick", delegate { UseTemplate("plank", true); }), M(Quiet("Customize", delegate { UseTemplate("plank", false); }), 10, 0, 0, 0));
        fb.Margin = new Thickness(0, 20, 0, 0); ft.Children.Add(fb);
        f.Children.Add(ft);
        Border fc = CardBox(f); fc.Margin = new Thickness(0, 0, 0, 22); col.Children.Add(fc);
        if (pk == null) fc.Visibility = Visibility.Collapsed;

        // ---- my themes
        Directory.CreateDirectory(SceneOps.SceneRoot);
        List<string> names = new List<string>();
        foreach (string d in Directory.GetDirectories(SceneOps.SceneRoot)) if (File.Exists(Path.Combine(d, "scene.json")) && Path.GetFileName(d) != ".trash") names.Add(Path.GetFileName(d));
        names.Sort(delegate(string a, string b) { return Directory.GetLastWriteTime(Path.Combine(SceneOps.SceneRoot, b)).CompareTo(Directory.GetLastWriteTime(Path.Combine(SceneOps.SceneRoot, a))); });
        col.Children.Add(M(Caps("My themes"), 2, 0, 0, 10));
        if (names.Count == 0) col.Children.Add(M(T("Themes you save in Studio appear here.", 13, Dim), 2, 0, 0, 18));
        else
        {
            WrapPanel mine = new WrapPanel(); string applied = AppliedName();
            foreach (string n0 in names)
            {
                string n = n0;
                Button b = TemplateCard(n, n == applied ? "On the Brick now" : (n == doc.Name ? "Open in Studio" : null), 212, 204, delegate(Image img) { LoadThumb(img, Path.Combine(SceneOps.SceneRoot, n, "thumb.png")); }, delegate { if (n != doc.Name) OpenScene(n); Nav("studio"); });
                if (n == applied) b.BorderBrush = Matcha;
                ContextMenu m = new ContextMenu();
                m.Items.Add(MI("Edit in Studio", null, delegate { if (n != doc.Name) OpenScene(n); Nav("studio"); }));
                m.Items.Add(MI("Apply to the Brick", null, delegate { if (n != doc.Name) OpenScene(n); Nav("studio"); ApplyToBrick(); }));
                m.Items.Add(MI("Duplicate", null, delegate { DuplicateScene(n); Nav("templates"); }));
                m.Items.Add(new Separator());
                m.Items.Add(MI("Move to trash folder", null, delegate { TrashScene(n); Nav("templates"); }));
                b.ContextMenu = m;
                mine.Children.Add(b);
            }
            col.Children.Add(M(mine, 0, 0, 0, 8));
        }

        // ---- the rest of the library, by family
        Action<string, string, Predicate<Template>> family = delegate(string caps, string hint, Predicate<Template> pick)
        {
            WrapPanel wp = new WrapPanel();
            foreach (Template t0 in Templates)
            {
                Template t = t0; if (!pick(t)) continue;
                wp.Children.Add(TemplateCard(t.Title, t.Note, 212, 204, delegate(Image img) { BitmapSource bs; if (templateThumbs.TryGetValue(t.Id, out bs)) img.Source = bs; templateImages[t.Id] = img; }, delegate { UseTemplate(t.Id, false); }));
            }
            col.Children.Add(M(Caps(caps), 2, 6, 0, 4));
            col.Children.Add(M(T(hint, 12, Dim), 2, 0, 0, 10));
            col.Children.Add(M(wp, 0, 0, 0, 8));
        };
        family("Classic dashboards", "The original fixed layouts in nine colour schemes. Add a wallpaper or logo, rename the titles.", delegate(Template t) { return t.Id.StartsWith("theme-"); });
        family("Build your own", "Loose widgets to arrange freely, or an empty canvas.", delegate(Template t) { return t.Id != "plank" && !t.Id.StartsWith("theme-"); });
        return sv;
    }

    // ================================================================ SETTINGS
    void ChangeConfig(Action<Config> edit)
    {
        Config c = AppHost.Cfg != null ? AppHost.Cfg() : Config.Load();
        edit(c);
        if (AppHost.Apply != null)
        {
            string err = AppHost.Apply(c);
            if (err != null) { Toast(err); Nav("settings"); }
        }
        else { c.Save(); Toast("Saved - takes effect the next time Brick Studio starts"); }
    }
    static long DirSize(string dir)
    {
        long n = 0;
        try { foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)) try { n += new FileInfo(f).Length; } catch { } } catch { }
        return n;
    }
    // "#FF0000", "FF0000", "0xFF0000", "rgb(255, 0, 0)" or "255,0,0" -> "FF0000"; null when it is not a colour.
    // loose also accepts the short "#F00" form (only on Enter, so typing a long code is not cut short).
    public static string ParseColour(string text, bool loose)
    {
        if (text == null) return null;
        string s = text.Trim().Trim('"', '\'', ';').Trim();
        System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(s, @"^(?:rgba?\s*\(\s*)?(\d{1,3})\s*[,\s]\s*(\d{1,3})\s*[,\s]\s*(\d{1,3})(?:\s*[,/]\s*[\d.]+%?)?\s*\)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (m.Success)
        {
            int r = int.Parse(m.Groups[1].Value), g = int.Parse(m.Groups[2].Value), b = int.Parse(m.Groups[3].Value);
            if (r > 255 || g > 255 || b > 255) return null;
            if (!loose && !s.EndsWith(")") && s.IndexOf('(') >= 0) return null;      // still typing "rgb(1, 2, 3"
            if (!loose && s.IndexOf('(') < 0) return null;                             // bare "1,2,3" could still grow
            return r.ToString("X2") + g.ToString("X2") + b.ToString("X2");
        }
        if (s.StartsWith("#")) s = s.Substring(1); else if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
        if (System.Text.RegularExpressions.Regex.IsMatch(s, "^[0-9A-Fa-f]{6}$")) return s.ToUpperInvariant();
        if (loose && System.Text.RegularExpressions.Regex.IsMatch(s, "^[0-9A-Fa-f]{3}$")) { s = s.ToUpperInvariant(); return "" + s[0] + s[0] + s[1] + s[1] + s[2] + s[2]; }
        return null;
    }
    UIElement SettingsPage()
    {
        ScrollViewer sv; StackPanel col = PageBody("Settings", "How the PC side behaves. Changes apply straight away.", out sv);
        col.MaxWidth = 760;
        Config c = AppHost.Cfg != null ? AppHost.Cfg() : Config.Load();
        bool admin = Startup.IsAdmin();

        int[] ivs = { 500, 1000, 2000, 5000 };
        ComboBox interval = Combo(new string[] { "Twice a second", "Every second", "Every 2 seconds", "Every 5 seconds" }, Math.Max(0, Array.IndexOf(ivs, c.IntervalMs)), delegate(int i) { ChangeConfig(delegate(Config q) { q.IntervalMs = ivs[i]; }); });
        interval.Width = 190;
        col.Children.Add(Section("General",
            Row("Update rate", "How often this PC sends fresh numbers to the Brick.", interval, false),
            Row("Reduce motion", "Calms animated effects on the Brick, such as scan lines.", Switch(c.ReduceMotion, delegate(bool on) { ChangeConfig(delegate(Config q) { q.ReduceMotion = on; }); }), true)));

        col.Children.Add(Section("Startup and background",
            Row("Start with Windows", "Monitoring begins quietly in the tray when you sign in.", Switch(c.StartWithWindows, delegate(bool on) { ChangeConfig(delegate(Config q) { q.StartWithWindows = on; if (!on) q.RunAsAdmin = false; }); Nav("settings"); }), false),
            Row("Full sensor access", "CPU temperature, motherboard fan speeds and fan control need administrator rights. Windows asks once; it needs Start with Windows and the installed version." + (admin ? "" : "  Currently off: the Brick shows -- for CPU temperature."),
                Switch(c.RunAsAdmin, delegate(bool on) { ChangeConfig(delegate(Config q) { q.RunAsAdmin = on; if (on) q.StartWithWindows = true; }); Nav("settings"); }), false),
            Row("Closing this window", "Monitoring keeps running in the tray. Use Exit in the tray icon's menu to stop everything.", null, true)));

        string[] themeItems = new string[Config.Themes.Length + 1]; themeItems[0] = "Chosen on the Brick (A button)";
        for (int i = 0; i < Config.Themes.Length; i++) themeItems[i + 1] = Config.ThemeLabel(Config.Themes[i]);
        ComboBox th = Combo(themeItems, c.Theme == "" ? 0 : Array.IndexOf(Config.Themes, c.Theme) + 1, delegate(int i) { ChangeConfig(delegate(Config q) { q.Theme = i <= 0 ? "" : Config.Themes[i - 1]; }); }); th.Width = 230;
        ComboBox pg = Combo(new string[] { "Chosen on the Brick (L / R)", "Always System", "Always Cooling and AI" }, c.Page + 1, delegate(int i) { ChangeConfig(delegate(Config q) { q.Page = i - 1; }); }); pg.Width = 230;
        string ledNow = c.Led.Length == 6 ? "Now: #" + c.Led + ", " + LedFxNames[Math.Max(0, Array.IndexOf(LedFxIds, c.LedFx))].ToLowerInvariant() + ", " + c.LedBright + " %." : "Now: left to the Brick.";
        col.Children.Add(Section("Brick lights and battery",
            Row("LED colour, effect and brightness", ledNow + "  The Brick's own LED settings come back when the display closes.", Quiet("Open Lights", delegate { Nav("lights"); }), false),
            Row("Charge limit (80-90 %)", "Not available. The Brick's firmware offers no charge limit; the only way would be writing the power chip's registers directly, which this program does not do.", null, true)));

        // the big-number font: built in, or a font file from this PC
        string digitName = DigitFont.CustomName;
        Action digitSend = delegate
        {
            Nav("settings");
            if (probe.Serial != null && probe.App) DeviceJob("Sending the number font to the Brick...", delegate { string r = AdbTool.InstallPak(); AdbTool.OpenOnBrick(); return r == AdbTool.InstalledText ? "Number font updated on the Brick" : r; });
            else Toast("Number font changed. The Brick gets it at the next update on the Device page.");
        };
        StackPanel digitRow = new StackPanel(); digitRow.Orientation = Orientation.Horizontal;
        digitRow.Children.Add(Quiet("Choose font...", delegate
        {
            Microsoft.Win32.OpenFileDialog dlg = new Microsoft.Win32.OpenFileDialog();
            dlg.Title = "Font for the big numbers"; dlg.Filter = "Font files (*.ttf;*.otf)|*.ttf;*.otf"; dlg.CheckFileExists = true;
            if (dlg.ShowDialog(this) != true) return;
            string err = DigitFont.Bake(dlg.FileName);
            if (err != null) { Toast(err); return; }
            digitSend();
        }));
        if (digitName != null) { Button back = Quiet("Built in", delegate { DigitFont.UseBuiltIn(); digitSend(); }); back.Margin = new Thickness(8, 0, 0, 0); digitRow.Children.Add(back); }

        col.Children.Add(Section("Device and screen",
            Row("Font for the big numbers", (digitName != null ? "In use: " + digitName + ". " : "In use: Stalinist One (built in). ") + "Choose any .ttf or .otf font on this PC; it is fitted to the same height as the built-in digits and sent to the Brick. The font stays on your PC and your Brick.", digitRow, false),
            Row("Open the display when the Brick is plugged in", "Only when the Brick is sitting in its menu - never over a game.", Switch(c.AutoLaunch, delegate(bool on) { ChangeConfig(delegate(Config q) { q.AutoLaunch = on; }); }), false),
            Row("Countdown when the PC shuts down", "The Brick counts down from 5, flashes and closes its display, back to its own menu. Also runs on a restart; signing out does nothing.",
                HStack(AppHost.GoodbyePreview != null ? Quiet("Preview", delegate { DeviceJob("Counting down on the Brick...", AppHost.GoodbyePreview); }) : (UIElement)new Border(),
                    M(Switch(c.Goodbye, delegate(bool on) { ChangeConfig(delegate(Config q) { q.Goodbye = on; }); }), 14, 0, 0, 0)), false),
            Row("Built-in dashboard colours", "Used when no Studio theme is applied.", th, false),
            Row("Built-in dashboard page", "Used when no Studio theme is applied.", pg, true)));

        // whole-PC power: an estimate built from what the hardware reports, never presented as a reading
        int[] restW = { 30, 45, 60, 80, 100, 130, 160 }, effP = { 80, 85, 87, 90, 92, 94 };
        string[] restT = new string[restW.Length], effT = new string[effP.Length];
        int restI = 0, effI = 0;
        for (int i = 0; i < restW.Length; i++) { restT[i] = "+ " + restW[i] + " W"; if (Math.Abs(restW[i] - c.PowerRest) < Math.Abs(restW[restI] - c.PowerRest)) restI = i; }
        for (int i = 0; i < effP.Length; i++) { effT[i] = effP[i] + " % PSU"; if (Math.Abs(effP[i] - c.PowerEff) < Math.Abs(effP[effI] - c.PowerEff)) effI = i; }
        ComboBox restBox = Combo(restT, restI, delegate(int i) { ChangeConfig(delegate(Config q) { q.PowerRest = restW[i]; }); }); restBox.Width = 96;
        ComboBox effBox = Combo(effT, effI, delegate(int i) { ChangeConfig(delegate(Config q) { q.PowerEff = effP[i]; }); }); effBox.Width = 104;
        string cpuNow = SensorToken("cpuw"), sysNow = SensorToken("sysw");
        string powerNow = cpuNow == null ? "  Right now the processor reports no power reading" + (admin ? "." : " - it needs full sensor access.") + " Without it no total is sent."
                        : "  Right now: processor " + cpuNow + " W measured" + (sysNow != null ? ", whole PC about " + sysNow + " W estimated." : ".");
        col.Children.Add(Section("Power",
            Row("Whole-PC power (estimate)", "Not a measurement. Processor and graphics power are read from the hardware; everything without a sensor (board, memory, drives, fans, USB) is a fixed allowance, and the sum is divided by the power supply's efficiency. The Brick writes \"est\" in front of it, in the header or in the Power block (Studio: + > PLAN K blocks > Power). Set the two values against a wall meter if you have one." + powerNow,
                HStack(restBox, M(effBox, 8, 0, 0, 0), M(Switch(c.PowerEst, delegate(bool on) { ChangeConfig(delegate(Config q) { q.PowerEst = on; }); }), 14, 0, 0, 0)), true)));

        col.Children.Add(Section("Custom block",
            Row("Your own numbers on the Brick", "One block (a big number and a few rows) filled from an address you type in, which answers with JSON - a home server, a meter, a weather station. Read-only: one GET, nothing in the answer is run or logged.  " + CustomBlock.Status(),
                Quiet("Set up...", delegate { Nav("custom"); }), true)));

        col.Children.Add(Section("Integrations",
            Row("Now playing", "Shows the title and artist Windows reports for the current player. Read-only; no audio is captured.", Switch(c.Media, delegate(bool on) { ChangeConfig(delegate(Config q) { q.Media = on; }); }), false),
            Row("Claude usage", "Reads the Claude Code sign-in on this PC and asks api.anthropic.com every 3 minutes. The token is sent to Anthropic only and never stored or logged.", Switch(c.ClaudeUsage, delegate(bool on) { ChangeConfig(delegate(Config q) { q.ClaudeUsage = on; }); }), true)));

        Button fanBtn = Quiet("Open Fans", delegate { Nav("fans"); });
        string fanClash = ""; try { fanClash = FanConflicts.Names(FanConflicts.Scan()); } catch { }
        col.Children.Add(Section("Hardware controls",
            Row("Fans", (fanClash.Length > 0 ? "Warning: " + fanClash + " is running and also controls fans - close it before switching a curve on here, or the two will fight.  " : "") + "Temperature-to-speed curves you draw on a graph, one per fan. Fans always return to automatic when the program exits, run at 100 % from 90 °C, and motherboard fans never go below 20 %." + (admin ? "" : "  Needs full sensor access."), fanBtn, false),
            Row("RGB lighting", "Not available. Memory lighting is deliberately left untouched - this program never writes to the memory modules' bus.", null, true)));

        string lib = SceneOps.LibraryRoot;
        long bytes = DirSize(SceneOps.SceneRoot) + DirSize(lib);
        col.Children.Add(Section("Asset storage",
            Row("Themes and pictures", Paths.ConfigDir + "  ·  " + (bytes / 1048576.0).ToString("F1") + " MB. Originals are kept; updates never delete this folder.",
                Quiet("Open folder", delegate { try { System.Diagnostics.Process.Start("explorer.exe", "\"" + Paths.ConfigDir + "\""); } catch { } }), true)));

        col.Children.Add(Section("Updates",
            Row("This PC", "Brick Studio build " + File.GetLastWriteTime(Paths.Exe).ToString("yyyy-MM-dd HH:mm") + (Paths.InstalledInProgramFiles ? "" : "  ·  development copy") + ". New versions are installed by running the newer BrickStudio-Setup; nothing is downloaded automatically.", null, false),
            Row("The Brick", "The display app is checked every time the Device page opens.", Quiet("Device", delegate { Nav("device"); }), true)));

        Expander adv = new Expander(); adv.Header = "Advanced"; adv.Foreground = Soft; adv.Margin = new Thickness(2, 6, 0, 0);
        StackPanel ap = new StackPanel(); ap.Margin = new Thickness(0, 10, 0, 0);
        ap.Children.Add(CardBox(new StackPanel { Children = {
            Row("Diagnostics", "Connection log and the last numbers that were sent.", Quiet("Open", delegate { Nav("device"); }), false),
            Row("Remove the Studio theme from the Brick", "The Brick goes back to the built-in dashboard. Your saved themes stay on this PC.", Quiet("Remove", delegate { DeviceJob("Removing the theme...", delegate { string r = SceneOps.RemoveFromBrick(); try { File.Delete(AppliedFile); } catch { } return r; }); }), true) } }));
        adv.Content = ap; col.Children.Add(adv);
        return sv;
    }
}
