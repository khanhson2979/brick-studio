// Fan control for Brick Studio: temperature -> fan speed curves (like MSI Afterburner's fan tab),
// for GPU fans and motherboard fan headers.
//
// Safety rules, in one place:
//   * A fan is only touched while its curve is switched on. Switching it off, closing Brick Studio,
//     logging off or an unhandled error hands every fan back to its own automatic control.
//   * If the temperature source disappears, the fan goes back to automatic control.
//   * At or above CriticalTemp the fan runs at 100 % no matter what the curve says.
//   * Motherboard fans never go below MoboFloor percent (a stopped case/CPU fan is not safe to
//     leave to a curve). GPU fans below the card's minimum are handed back to the card, which
//     is how its own zero-rpm mode works.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Text;
using System.Windows.Forms;

class FanConfig
{
    public string Id = "";
    public bool Enabled;
    public string Source = "";            // temperature sensor identifier
    public float Hysteresis = 2;          // degrees the temperature must drop before the fan slows down
    public string Label = "";             // name shown on the Brick; "Pump" / "Bơm" marks the pump
    public List<PointF> Curve = new List<PointF>();   // X = temperature C, Y = percent, sorted by X

    public static List<PointF> DefaultGpuCurve()
    {
        return new List<PointF>(new PointF[] { new PointF(55, 6), new PointF(63, 7), new PointF(70, 59), new PointF(80, 80), new PointF(90, 100) });
    }
    public static List<PointF> DefaultBoardCurve()
    {
        return new List<PointF>(new PointF[] { new PointF(30, 30), new PointF(50, 40), new PointF(65, 60), new PointF(75, 80), new PointF(85, 100) });
    }

    public float Eval(float t)
    {
        if (Curve.Count == 0) return 100;
        if (t <= Curve[0].X) return Curve[0].Y;
        for (int i = 1; i < Curve.Count; i++)
            if (t <= Curve[i].X)
            {
                PointF a = Curve[i - 1], b = Curve[i];
                return b.X - a.X < 0.001f ? b.Y : a.Y + (b.Y - a.Y) * (t - a.X) / (b.X - a.X);
            }
        return Curve[Curve.Count - 1].Y;
    }

    public FanConfig Clone()
    {
        FanConfig c = new FanConfig();
        c.Id = Id; c.Enabled = Enabled; c.Source = Source; c.Hysteresis = Hysteresis; c.Label = Label;
        c.Curve = new List<PointF>(Curve);
        return c;
    }

    // one line of config.ini:  Fan=<id>|<0/1>|<source>|<hysteresis>|<t:p,t:p,...>|<label>
    public string Serialize()
    {
        CultureInfo inv = CultureInfo.InvariantCulture;
        StringBuilder pts = new StringBuilder();
        foreach (PointF p in Curve) { if (pts.Length > 0) pts.Append(','); pts.Append(p.X.ToString("F0", inv) + ":" + p.Y.ToString("F0", inv)); }
        return Id + "|" + (Enabled ? "1" : "0") + "|" + Source + "|" + Hysteresis.ToString("F0", inv) + "|" + pts + "|" + Label.Replace("|", " ").Replace("\r", " ").Replace("\n", " ");
    }

    public static FanConfig Parse(string s)
    {
        string[] f = s.Split('|');
        if (f.Length < 5 || f[0].Length == 0) return null;
        CultureInfo inv = CultureInfo.InvariantCulture;
        FanConfig c = new FanConfig();
        c.Id = f[0]; c.Enabled = f[1] == "1"; c.Source = f[2];
        float h; if (float.TryParse(f[3], NumberStyles.Float, inv, out h)) c.Hysteresis = Math.Max(0, Math.Min(20, h));
        foreach (string pt in f[4].Split(','))
        {
            string[] xy = pt.Split(':');
            float x, y;
            if (xy.Length == 2 && float.TryParse(xy[0], NumberStyles.Float, inv, out x) && float.TryParse(xy[1], NumberStyles.Float, inv, out y))
                c.Curve.Add(new PointF(Math.Max(0, Math.Min(100, x)), Math.Max(0, Math.Min(100, y))));
        }
        c.Curve.Sort(delegate(PointF a, PointF b) { return a.X.CompareTo(b.X); });
        if (c.Curve.Count < 2) return null;
        if (f.Length >= 6) c.Label = f[5];
        return c;
    }
}

class FanEngine
{
    public const float CriticalTemp = 90;
    public const float MoboFloor = 20;

    class State { public float Duty = -2, Temp = -1; public bool Controlled; public DateTime Applied = DateTime.MinValue; }

    readonly object gate = new object();
    readonly Dictionary<string, FanConfig> cfgs = new Dictionary<string, FanConfig>();
    readonly Dictionary<string, State> states = new Dictionary<string, State>();
    public int PeriodMs = 2000;
    DateTime lastRun = DateTime.MinValue;

    public FanConfig Get(string id) { lock (gate) { FanConfig c; return cfgs.TryGetValue(id, out c) ? c.Clone() : null; } }
    public void Set(FanConfig c) { lock (gate) { cfgs[c.Id] = c.Clone(); State s; if (states.TryGetValue(c.Id, out s)) { s.Duty = -2; s.Applied = DateTime.MinValue; } lastRun = DateTime.MinValue; } }
    public bool AnyEnabled() { lock (gate) { foreach (FanConfig c in cfgs.Values) if (c.Enabled) return true; return false; } }

    public Dictionary<string, string> Labels()
    {
        Dictionary<string, string> d = new Dictionary<string, string>();
        lock (gate) { foreach (FanConfig c in cfgs.Values) if (c.Label.Trim().Length > 0) d[c.Id] = c.Label.Trim(); }
        return d;
    }

    public void Load(IEnumerable<string> lines)
    {
        lock (gate)
        {
            cfgs.Clear();
            foreach (string l in lines)
            {
                if (l.StartsWith("FanPeriodMs=")) { int n; if (int.TryParse(l.Substring(12), out n)) PeriodMs = Math.Max(500, Math.Min(30000, n)); }
                else if (l.StartsWith("Fan=")) { FanConfig c = FanConfig.Parse(l.Substring(4)); if (c != null) cfgs[c.Id] = c; }
            }
        }
    }

    public List<string> Save()
    {
        List<string> l = new List<string>();
        lock (gate)
        {
            l.Add("FanPeriodMs=" + PeriodMs);
            foreach (FanConfig c in cfgs.Values) l.Add("Fan=" + c.Serialize());
        }
        return l;
    }

    // called about once a second from the sensor thread, right after Hw.Update()
    public void Tick(Hw hw)
    {
        lock (gate)
        {
            DateTime now = DateTime.UtcNow;
            if ((now - lastRun).TotalMilliseconds < PeriodMs) return;
            lastRun = now;
            foreach (FanInfo fan in hw.Fans)
            {
                FanConfig c; State st;
                if (!states.TryGetValue(fan.Id, out st)) { st = new State(); states[fan.Id] = st; }
                bool want = cfgs.TryGetValue(fan.Id, out c) && c.Enabled;
                if (!want)
                {
                    if (st.Controlled) { hw.SetFan(fan.Id, -1); st.Controlled = false; st.Duty = -2; }
                    continue;
                }
                float t = hw.TempOf(c.Source);
                if (t < 0)
                {
                    // no temperature: do not guess, give the fan back to the hardware
                    if (st.Controlled) { hw.SetFan(fan.Id, -1); st.Controlled = false; st.Duty = -2; }
                    continue;
                }
                float target = t >= CriticalTemp ? 100 : c.Eval(t);
                if (!fan.IsGpu) target = Math.Max(target, MoboFloor);
                // slow down only after the temperature has really dropped
                if (st.Duty >= 0 && target < st.Duty && t > st.Temp - c.Hysteresis) target = st.Duty;
                bool auto = fan.IsGpu && target < fan.Min;        // below the card's minimum: its own zero-rpm logic
                float apply = auto ? -1 : (float)Math.Round(target);
                if (Math.Abs(apply - st.Duty) >= 1 || (now - st.Applied).TotalSeconds > 15)
                {
                    if (hw.SetFan(fan.Id, apply)) { st.Duty = apply; st.Temp = t; st.Applied = now; st.Controlled = true; }
                }
            }
        }
    }

    public void ReleaseAll(Hw hw)
    {
        lock (gate) { hw.ReleaseAll(); foreach (State s in states.Values) { s.Controlled = false; s.Duty = -2; } }
    }
}

// Other programs that set fan speeds. Two programs writing the same fan fight each other (the speed
// jumps back and forth), so Brick Studio looks for them and says so - it never closes one by itself.
class FanConflict
{
    public string Name = "", Proc = "", Service = "", Hint = "";
    public bool Board, Gpu;
    public string Scope { get { return Board && Gpu ? "motherboard and GPU fans" : Gpu ? "GPU fans" : "motherboard fans"; } }
}

static class FanConflicts
{
    // process name, shown name, scope (b = motherboard headers, g = GPU), service name ("" = ordinary app), what to do inside that app
    static readonly string[][] Known =
    {
        new string[] { "AsusFanControlService", "ASUS Fan Xpert (Armoury Crate)", "b", "AsusFanControlService", "or set its fans back to default in Armoury Crate > Fan Xpert" },
        new string[] { "AISuite3", "ASUS AI Suite 3", "b", "", "" },
        new string[] { "MSIAfterburner", "MSI Afterburner", "g", "", "or switch its own fan curve off in Afterburner" },
        new string[] { "FanControl", "Fan Control", "bg", "", "" },
        new string[] { "speedfan", "SpeedFan", "bg", "", "" },
        new string[] { "ArgusMonitor", "Argus Monitor", "bg", "", "" },
        new string[] { "SignalRgb", "SignalRGB", "b", "", "it only clashes if you use SignalRGB's Cooling page" },
        new string[] { "NZXT CAM", "NZXT CAM", "bg", "", "" },
        new string[] { "PrecisionX_x64", "EVGA Precision X1", "g", "", "" },
        new string[] { "GPUTweakIII", "ASUS GPU Tweak III", "g", "", "" },
        new string[] { "LibreHardwareMonitor", "Libre Hardware Monitor", "bg", "", "it only clashes if you set fan speeds in it" },
        new string[] { "OpenHardwareMonitor", "Open Hardware Monitor", "bg", "", "it only clashes if you set fan speeds in it" },
        new string[] { "MSI.CentralServer", "MSI Center", "b", "", "" },
        new string[] { "SIV", "Gigabyte SIV", "b", "", "" },
    };

    public static List<FanConflict> Scan()
    {
        List<FanConflict> found = new List<FanConflict>();
        HashSet<string> running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try { foreach (System.Diagnostics.Process p in System.Diagnostics.Process.GetProcesses()) { try { running.Add(p.ProcessName); } catch { } p.Dispose(); } } catch { }
        foreach (string[] k in Known)
        {
            if (!running.Contains(k[0])) continue;
            FanConflict c = new FanConflict(); c.Proc = k[0]; c.Name = k[1]; c.Board = k[2].IndexOf('b') >= 0; c.Gpu = k[2].IndexOf('g') >= 0; c.Service = k[3]; c.Hint = k[4];
            found.Add(c);
        }
        return found;
    }

    // the ones that touch the kind of fan a curve is switched on for
    public static List<FanConflict> Relevant(List<FanConflict> all, bool board, bool gpu)
    {
        return all.FindAll(delegate(FanConflict c) { return (c.Board && board) || (c.Gpu && gpu); });
    }

    public static string Names(List<FanConflict> l)
    {
        StringBuilder sb = new StringBuilder();
        foreach (FanConflict c in l) { if (sb.Length > 0) sb.Append(", "); sb.Append(c.Name); }
        return sb.ToString();
    }

    // Only ever called from a button the user pressed, after a confirmation. An app is asked to close first and
    // ended if it does not; a service is stopped (not disabled - it is back after a restart). Returns "" or the reason it failed.
    public static string Close(FanConflict c)
    {
        try
        {
            if (c.Service.Length > 0)
            {
                System.Diagnostics.ProcessStartInfo si = new System.Diagnostics.ProcessStartInfo("sc.exe", "stop \"" + c.Service + "\"");
                si.UseShellExecute = false; si.CreateNoWindow = true;
                using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(si)) { p.WaitForExit(15000); }
                for (int i = 0; i < 20 && System.Diagnostics.Process.GetProcessesByName(c.Proc).Length > 0; i++) System.Threading.Thread.Sleep(250);
            }
            else
            {
                foreach (System.Diagnostics.Process p in System.Diagnostics.Process.GetProcessesByName(c.Proc))
                {
                    try { if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow(); } catch { }
                    if (!p.WaitForExit(3000)) { p.Kill(); p.WaitForExit(3000); }
                }
            }
            return System.Diagnostics.Process.GetProcessesByName(c.Proc).Length == 0 ? "" : "it is still running (it may need administrator rights, or it restarts itself)";
        }
        catch (Exception e) { return e.Message; }
    }
}
