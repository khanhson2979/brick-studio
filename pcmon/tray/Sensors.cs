// Hardware access for Brick Studio through LibreHardwareMonitorLib (open source, MPL-2.0):
// CPU temperature, fan speeds, liquid-cooling sensors, and fan control.
// Needs administrator rights and the PawnIO driver; without them Open() still works but
// most motherboard sensors are simply missing.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using LibreHardwareMonitor.Hardware;

class FanInfo
{
    public string Id;            // LibreHardwareMonitor identifier of the control, e.g. /gpu-nvidia/0/control/1
    public string Name;          // "GPU Fan 1", "Fan #2" ...
    public string Hardware;      // the part the control belongs to: a graphics card, the board's fan chip ...
    public bool IsGpu;
    public float Percent = -1;   // current duty
    public float Rpm = -1;       // matching speed sensor, when one exists
    public float Min, Max = 100; // limits the hardware accepts
}

class TempInfo
{
    public string Id, Name, Hardware;
    public float Value = -1;
}

class Hw : IDisposable
{
    Computer computer;
    readonly object gate = new object();
    readonly Dictionary<string, ISensor> controls = new Dictionary<string, ISensor>();
    public string Error = "";
    public bool Ready;
    public Dictionary<string, string> Labels = new Dictionary<string, string>();   // control id -> user's name for that fan

    public List<FanInfo> Fans = new List<FanInfo>();
    public List<TempInfo> Temps = new List<TempInfo>();
    public float CpuTemp = -1, Pump = -1, Coolant = -1, Flow = -1;
    // Watts the hardware itself reports: the processor package, the graphics cards, and the cooler's pump and fans.
    // GpuPower < 0 = a graphics card is fitted but reports no power, so no total can be estimated.
    public float CpuPower = -1, GpuPower = -1, OtherPower = 0;
    // Whole-PC power is an ESTIMATE, never a reading: measured parts + a fixed allowance for everything that has no
    // sensor (board, memory, drives, fans, USB), divided by the power supply's efficiency. The Brick writes "est" in front of it.
    public bool PowerEst = true; public int PowerRest = 60, PowerEff = 90;
    public float SystemPower
    {
        get
        {
            if (!PowerEst || CpuPower <= 0 || GpuPower < 0) return -1;
            return (CpuPower + GpuPower + OtherPower + PowerRest) / (Math.Max(50, Math.Min(100, PowerEff)) / 100f);
        }
    }
    public List<KeyValuePair<string, float>> FanRpms = new List<KeyValuePair<string, float>>();   // non-GPU fans that are turning

    public void Open()
    {
        try
        {
            Computer c = new Computer();
            c.IsCpuEnabled = true; c.IsGpuEnabled = true; c.IsMotherboardEnabled = true; c.IsControllerEnabled = true;
            c.IsMemoryEnabled = false; c.IsStorageEnabled = false; c.IsNetworkEnabled = false; c.IsPsuEnabled = false; c.IsBatteryEnabled = false;
            c.Open();
            lock (gate) { computer = c; Ready = true; }
            Update();
        }
        catch (Exception e) { Error = e.GetType().Name + ": " + e.Message; Ready = false; }
    }

    static IEnumerable<IHardware> All(Computer c)
    {
        foreach (IHardware h in c.Hardware)
        {
            yield return h;
            foreach (IHardware s in h.SubHardware) { yield return s; foreach (IHardware s2 in s.SubHardware) yield return s2; }
        }
    }

    static bool IsGpu(IHardware h) { return h.HardwareType == HardwareType.GpuNvidia || h.HardwareType == HardwareType.GpuAmd || h.HardwareType == HardwareType.GpuIntel; }

    // re-reads every sensor; call about once a second
    public void Update()
    {
        lock (gate)
        {
            if (computer == null) return;
            List<FanInfo> fans = new List<FanInfo>();
            List<TempInfo> temps = new List<TempInfo>();
            List<KeyValuePair<string, float>> rpms = new List<KeyValuePair<string, float>>();
            float cpu = -1, cpuRank = 99, pump = -1, coolant = -1, flow = -1;
            float cpuW = -1, gpuW = 0, otherW = 0; bool gpuDark = false;
            controls.Clear();
            try
            {
                foreach (IHardware h in All(computer))
                {
                    h.Update();
                    bool gpu = IsGpu(h);
                    bool aqua = h.Name.IndexOf("D5", StringComparison.OrdinalIgnoreCase) >= 0 || h.Identifier.ToString().IndexOf("aquacomputer", StringComparison.OrdinalIgnoreCase) >= 0;
                    Dictionary<int, float> fanRpm = new Dictionary<int, float>();
                    foreach (ISensor s in h.Sensors) if (s.SensorType == SensorType.Fan && s.Value.HasValue) fanRpm[s.Index] = s.Value.Value;
                    // power: the package reading of a processor or graphics card (not its parts, which would count twice)
                    float pkg = -1, top = -1;
                    foreach (ISensor s in h.Sensors)
                    {
                        if (s.SensorType != SensorType.Power || !s.Value.HasValue || s.Value.Value <= 0 || s.Value.Value > 2000) continue;
                        string pn = s.Name ?? "";
                        if (pn.IndexOf("Package", StringComparison.OrdinalIgnoreCase) >= 0 && pkg < 0) pkg = s.Value.Value;
                        if (s.Value.Value > top) top = s.Value.Value;
                        if (aqua) otherW += s.Value.Value;
                    }
                    if (h.HardwareType == HardwareType.Cpu && pkg > 0) cpuW = cpuW < 0 ? pkg : cpuW + pkg;
                    // integrated Intel graphics draw from the processor package, which is already counted
                    if (h.HardwareType == HardwareType.GpuNvidia || h.HardwareType == HardwareType.GpuAmd)
                    {
                        float g = pkg > 0 ? pkg : top;
                        if (g > 0) gpuW += g; else gpuDark = true;
                    }

                    foreach (ISensor s in h.Sensors)
                    {
                        float v = s.Value.HasValue ? s.Value.Value : -1;
                        string n = s.Name ?? "";
                        switch (s.SensorType)
                        {
                            case SensorType.Temperature:
                                if (v <= 0 || v > 150) break;
                                TempInfo t = new TempInfo(); t.Id = s.Identifier.ToString(); t.Name = n; t.Hardware = h.Name; t.Value = v;
                                temps.Add(t);
                                if (h.HardwareType == HardwareType.Cpu)
                                {
                                    // prefer the package / Tctl reading, then the hottest core
                                    float rank = n.IndexOf("Package", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Tctl", StringComparison.OrdinalIgnoreCase) >= 0 ? 0
                                               : n.IndexOf("Core Max", StringComparison.OrdinalIgnoreCase) >= 0 ? 1
                                               : n.IndexOf("Average", StringComparison.OrdinalIgnoreCase) >= 0 ? 2 : 3;
                                    if (rank < cpuRank || (rank == cpuRank && rank == 3 && v > cpu)) { cpu = v; cpuRank = rank; }
                                }
                                if (aqua && coolant < 0 && (n.IndexOf("Coolant", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Water", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Liquid", StringComparison.OrdinalIgnoreCase) >= 0)) coolant = v;
                                break;
                            case SensorType.Fan:
                                if (v <= 0) break;
                                // the user can rename a fan header in the fan window; "Pump" / "Bơm" marks the pump
                                string lbl;
                                if (Labels.TryGetValue(h.Identifier + "/control/" + s.Index, out lbl) && lbl.Length > 0) n = lbl;
                                if ((n.IndexOf("Pump", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Bơm", StringComparison.OrdinalIgnoreCase) >= 0) && (aqua || pump < 0)) { pump = v; break; }
                                if (!gpu) rpms.Add(new KeyValuePair<string, float>(n, v));
                                break;
                            case SensorType.Flow:
                                if (v > 0 && flow < 0) flow = v;
                                break;
                            case SensorType.Control:
                                if (s.Control == null) break;
                                FanInfo f = new FanInfo();
                                f.Id = s.Identifier.ToString(); f.Name = n; f.Hardware = h.Name; f.IsGpu = gpu; f.Percent = v;
                                f.Min = s.Control.MinSoftwareValue; f.Max = s.Control.MaxSoftwareValue;
                                float r; if (fanRpm.TryGetValue(s.Index, out r)) f.Rpm = r;
                                fans.Add(f);
                                controls[f.Id] = s;
                                break;
                        }
                    }
                }
            }
            catch (Exception e) { Error = e.GetType().Name + ": " + e.Message; }
            Fans = fans; Temps = temps; FanRpms = rpms;
            CpuTemp = cpu; Pump = pump; Coolant = coolant; Flow = flow;
            CpuPower = cpuW; GpuPower = gpuDark ? -1 : gpuW; OtherPower = otherW;
        }
    }

    public float TempOf(string id)
    {
        foreach (TempInfo t in Temps) if (t.Id == id) return t.Value;
        return -1;
    }

    // percent < 0 hands the fan back to the hardware's own automatic control
    public bool SetFan(string id, float percent)
    {
        lock (gate)
        {
            ISensor s;
            if (!controls.TryGetValue(id, out s) || s.Control == null) return false;
            try
            {
                if (percent < 0) s.Control.SetDefault();
                else s.Control.SetSoftware(Math.Max(s.Control.MinSoftwareValue, Math.Min(s.Control.MaxSoftwareValue, percent)));
                return true;
            }
            catch (Exception e) { Error = e.GetType().Name + ": " + e.Message; return false; }
        }
    }

    public void ReleaseAll()
    {
        lock (gate)
        {
            foreach (ISensor s in controls.Values) { try { if (s.Control != null && s.Control.ControlMode != ControlMode.Default) s.Control.SetDefault(); } catch { } }
        }
    }

    // text for the agent: the same key=value tokens the Brick understands
    public string FrameFragment()
    {
        CultureInfo inv = CultureInfo.InvariantCulture;
        StringBuilder b = new StringBuilder();
        if (CpuTemp > 0) b.Append(" cput=" + CpuTemp.ToString("F0", inv));
        if (Pump > 0) b.Append(" pump=" + Pump.ToString("F0", inv));
        if (Coolant > 0) b.Append(" wtemp=" + Coolant.ToString("F1", inv));
        if (Flow > 0) b.Append(" flow=" + Flow.ToString("F0", inv));
        if (CpuPower > 0) b.Append(" cpuw=" + CpuPower.ToString("F0", inv));
        float sys = SystemPower;
        if (sys > 0) b.Append(" sysw=" + sys.ToString("F0", inv));
        int n = 0;
        foreach (KeyValuePair<string, float> f in FanRpms)
        {
            if (n++ >= 6) break;
            StringBuilder name = new StringBuilder();
            foreach (char ch in f.Key) { if (ch == ' ') name.Append('_'); else if (ch > 32 && ch < 127 && ch != ':' && ch != '=') name.Append(ch); }
            string nm = name.Length > 19 ? name.ToString(0, 19) : name.ToString();
            if (nm.Length == 0) nm = "Fan";
            b.Append(" fan=" + nm + ":" + f.Value.ToString("F0", inv));
        }
        return b.ToString();
    }

    // full listing for diagnostics (BrickStudio.exe --dump-sensors <file>)
    public string Dump()
    {
        StringBuilder b = new StringBuilder();
        b.AppendLine("ready=" + Ready + " error=" + Error);
        lock (gate)
        {
            if (computer == null) return b.ToString();
            foreach (IHardware h in All(computer))
            {
                h.Update();
                b.AppendLine("[" + h.HardwareType + "] " + h.Name + "  " + h.Identifier);
                foreach (ISensor s in h.Sensors)
                {
                    string extra = "";
                    if (s.Control != null) extra = "  CONTROL mode=" + s.Control.ControlMode + " min=" + s.Control.MinSoftwareValue + " max=" + s.Control.MaxSoftwareValue;
                    b.AppendLine("    " + s.SensorType.ToString().PadRight(12) + (s.Name ?? "").PadRight(28) + (s.Value.HasValue ? s.Value.Value.ToString("F1", CultureInfo.InvariantCulture) : "n/a").PadLeft(9) + "  " + s.Identifier + extra);
                }
            }
        }
        return b.ToString();
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (computer == null) return;
            ReleaseAll();
            try { computer.Close(); } catch { }
            computer = null; Ready = false;
        }
    }
}
