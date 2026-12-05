// Brick Studio back end that is independent of any UI toolkit: where scenes live, the live preview
// process (the production renderer built for the PC) and the atomic deploy to the Brick.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

static class SceneOps
{
    public const int CW = 1024, CH = 768;
    public static string SceneRoot { get { return Path.Combine(Paths.ConfigDir, "scenes"); } }
    public static string LibraryRoot { get { return Path.Combine(Paths.ConfigDir, "library"); } }
    public static string ThumbRoot { get { return Path.Combine(Paths.ConfigDir, "thumbs"); } }
    static string Find(params string[] rel)
    {
        foreach (string r in rel) { string p = Path.GetFullPath(Path.Combine(Paths.Dir, r)); if (File.Exists(p) || Directory.Exists(p)) return p; }
        return Path.GetFullPath(Path.Combine(Paths.Dir, rel[0]));
    }
    public static string HostExe { get { return Find("scenehost.exe"); } }
    public static string FontsBin { get { return DigitFont.ActiveBin; } }      // built-in, or with the user's number font
    public static string UiFontDir { get { return Find("uifonts", @"..\tray\uifonts"); } }
    // demonstration values for previews; "sample=1" makes the renderer label them SAMPLE DATA instead of LIVE
    public const string SampleLine = "pcmon1 sample=1 host=YOUR-PC time=12:00:00 cpun=Your_processor thr=16 cpu=37 cput=58 cpuf=4.50 gpun=Your_graphics_card gpu=64 gput=61 gpuw=220 cpuw=95 sysw=420 xt=CUSTOM xs=sample xv=12.3 xd=1 xr=FIRST_ROW:123 xr=SECOND_ROW:45.6 xr=THIRD_ROW:7.89 gpufan=38 ramu=12 ramt=32 vramu=6 vramt=12 upt=15200 pump=3000 wtemp=30.0 flow=150 dn=1048576 up=262144 disk=C:200:500 disk=D:600:1000 fan=CPU_Fan:1100 fan=Chassis_1:800 cplan=Sample meter=5-hour:37:133 meter=Weekly:62:4010 mt=Song_title ma=Artist_name mapp=Media_player mpos=84 mdur=215 mplay=1";

    public static string Safe(string name)
    {
        StringBuilder b = new StringBuilder();
        foreach (char c in name ?? "") if (char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_') b.Append(c);
        string s = b.ToString().Trim();
        return s.Length == 0 ? "Scene" : (s.Length > 40 ? s.Substring(0, 40) : s);
    }

    public static string ReadLast() { try { return File.ReadAllText(Path.Combine(Paths.ConfigDir, "studio-last.txt")).Trim(); } catch { return null; } }
    public static void WriteLast(string name) { try { Directory.CreateDirectory(Paths.ConfigDir); File.WriteAllText(Path.Combine(Paths.ConfigDir, "studio-last.txt"), name); } catch { } }

    public static void Save(string dir, SceneDoc doc)
    {
        Directory.CreateDirectory(dir);
        string tmp = Path.Combine(dir, "scene.json.tmp");
        File.WriteAllText(tmp, doc.ToJson(), Encoding.UTF8);
        string dst = Path.Combine(dir, "scene.json");
        if (File.Exists(dst)) File.Delete(dst);
        File.Move(tmp, dst);
        File.WriteAllText(Path.Combine(dir, "scene.txt"), doc.Compile(), Encoding.ASCII);
    }

    // latest telemetry frame written by the agent; null when there is none or it is stale
    public static string LiveLine()
    {
        try
        {
            string f = Path.Combine(Paths.ConfigDir, "lastframe.txt");
            if (File.Exists(f) && (DateTime.Now - File.GetLastWriteTime(f)).TotalSeconds < 5) return File.ReadAllText(f).Trim();
        }
        catch { }
        return null;
    }

    // frame count and total duration of a converted animation (PBV1 / PBAN)
    public static bool AnimInfo(string file, out int frames, out int totalMs)
    {
        frames = 0; totalMs = 0;
        try
        {
            using (FileStream fs = File.OpenRead(file))
            using (BinaryReader r = new BinaryReader(fs))
            {
                string m = Encoding.ASCII.GetString(r.ReadBytes(4));
                bool opaque = m == "PBV1";
                if (!opaque && m != "PBAN") return false;
                int w = r.ReadUInt16(), h = r.ReadUInt16(), n = r.ReadUInt16(); r.ReadUInt16();
                if (opaque) r.ReadUInt16();
                long fsz = (long)w * h * (opaque ? 2 : 4);
                for (int i = 0; i < n && fs.Position + 2 <= fs.Length; i++)
                {
                    int d = r.ReadUInt16(); totalMs += d < 20 ? 20 : d; frames++;
                    fs.Seek(fsz, SeekOrigin.Current);
                }
                return frames > 0;
            }
        }
        catch { return false; }
    }

    // push only what changed, then swap scene.txt atomically; a failed deploy leaves the previous scene running
    public static string Deploy(string dir, SceneDoc d, out bool ok)
    {
        ok = false;
        string dev = AdbTool.FindBrick();
        if (dev == null) return "Brick not found on USB - scene saved, not applied";
        string pak = Paths.PakDir, o;
        List<string> assets = new List<string>();
        foreach (SceneLayer l in d.AllLayers()) if (l.Visible && l.Asset.Length > 0 && !assets.Contains(l.Asset)) assets.Add(l.Asset);
        int pushed = 0;
        foreach (string a in assets)
        {
            string local = Path.Combine(dir, a);
            if (!File.Exists(local)) return "Missing asset " + a + " - not applied";
            AdbTool.Run("-s " + dev + " shell \"wc -c < " + pak + "/" + a + " 2>/dev/null\"", out o, 15000);
            long remote; long.TryParse(o.Trim(), out remote);
            if (remote == new FileInfo(local).Length) continue;                         // already cached on the Brick
            if (AdbTool.Run("-s " + dev + " push \"" + local + "\" " + pak + "/" + a + ".part", out o, 240000) != 0) return "Could not copy " + a + ": " + o.Trim();
            AdbTool.Run("-s " + dev + " shell \"mv -f " + pak + "/" + a + ".part " + pak + "/" + a + "\"", out o, 15000);
            pushed++;
        }
        string sceneLocal = Path.Combine(dir, "scene.txt");
        File.WriteAllText(sceneLocal, d.Compile(), Encoding.ASCII);
        if (AdbTool.Run("-s " + dev + " push \"" + sceneLocal + "\" " + pak + "/scene.txt.new", out o, 30000) != 0) return "Could not copy the scene: " + o.Trim();
        string keep = string.Join(" ", assets.ToArray());
        string sh = "cd " + pak + " && mv -f scene.txt.new scene.txt && for f in s_*; do case ' " + keep + " ' in *\\ $f\\ *) ;; *) rm -f $f ;; esac; done; sync";
        if (AdbTool.Run("-s " + dev + " shell \"" + sh + "\"", out o, 30000) != 0) return "Could not activate the scene: " + o.Trim();
        ok = true;
        try { File.WriteAllText(Path.Combine(Paths.ConfigDir, "applied.txt"), d.Name ?? ""); } catch { }
        // Apply also opens the app when the Brick is sitting in its menu; a running game is never interrupted
        string open = "";
        if (AdbTool.Run("-s " + dev + " shell \"sh " + pak + "/autolaunch.sh\"", out o, 20000) == 0)
        {
            string r = o.Trim();
            if (r.StartsWith("launched")) open = " - opened the display on the Brick";
            else if (r == "busy") open = " - the Brick is busy with a game or tool; open Tools > BrickStudio to see it";
        }
        return "Applied to Brick" + (pushed > 0 ? " - " + pushed + " new picture" + (pushed == 1 ? "" : "s") + " copied" : "") + open;
    }

    public static string RemoveFromBrick()
    {
        string dev = AdbTool.FindBrick(), o;
        if (dev == null) return "Brick not found on USB";
        AdbTool.Run("-s " + dev + " shell \"cd " + Paths.PakDir + " && rm -f scene.txt s_*; sync\"", out o, 20000);
        return "Scene removed - Brick shows the built-in dashboard";
    }
}

// One long-lived scenehost.exe (the production Brick renderer built for this PC) in serve mode.
// Not thread-safe: use from a single render thread.
class PreviewHost : IDisposable
{
    Process proc;
    int fontGen = -1;
    string curDir, curScene, curTel;
    public readonly byte[] Frame = new byte[SceneOps.CW * SceneOps.CH * 4];
    public string Error;
    public int Screen;                              // which screen of the scene to render
    public int Go;                                  // +1 / -1: change to the next / previous screen as the Brick does (with the effect), once
    public bool Free;                               // a change of screen is playing: the renderer keeps the screen it is on

    bool Start()
    {
        if (proc != null && !proc.HasExited)
        {
            if (fontGen == DigitFont.Generation) return true;
            try { proc.Kill(); } catch { }                       // the number font changed: start again with the new file
        }
        fontGen = DigitFont.Generation;
        if (!File.Exists(SceneOps.HostExe)) { Error = "scenehost.exe is missing"; return false; }
        ProcessStartInfo psi = new ProcessStartInfo(SceneOps.HostExe, "\"" + SceneOps.FontsBin + "\" --serve");
        psi.UseShellExecute = false; psi.CreateNoWindow = true; psi.RedirectStandardInput = true; psi.RedirectStandardOutput = true;
        proc = Process.Start(psi);
        curDir = curScene = curTel = null;
        Send("");                                   // a blank first line absorbs any encoding preamble
        curTel = "\u0001";                          // force the first telemetry / no-telemetry command
        return true;
    }

    void Send(string s)
    {
        byte[] b = Encoding.ASCII.GetBytes(s + "\n");
        proc.StandardInput.BaseStream.Write(b, 0, b.Length);
    }

    // telemetry null = no data (widgets show "--"). Returns false and sets Error when the scene is invalid.
    public bool Render(string dir, string sceneText, string telemetry, double t, double dt)
    {
        try
        {
            if (!Start()) return false;
            if (dir != curDir) { Send("C " + dir); curDir = dir; curScene = null; }
            if (sceneText != curScene)
            {
                File.WriteAllText(Path.Combine(dir, "preview.txt"), sceneText, Encoding.ASCII);
                Send("S preview.txt"); curScene = sceneText;
            }
            if (telemetry != curTel)
            {
                Send(telemetry == null ? "N" : "T " + telemetry.Replace("\n", " ").Replace("\r", " "));
                curTel = telemetry;
            }
            if (Go != 0) { Send("G " + Go); Go = 0; }
            else if (!Free) Send("P " + Screen);
            Send("R " + t.ToString("F3", CultureInfo.InvariantCulture) + " " + dt.ToString("F3", CultureInfo.InvariantCulture));
            proc.StandardInput.BaseStream.Flush();
            Stream o = proc.StandardOutput.BaseStream;
            int st = o.ReadByte();
            if (st != 0) { Error = st == 3 ? "scene or asset is not valid" : "renderer stopped"; if (st < 0) Kill(); return false; }
            int got = 0;
            while (got < Frame.Length)
            {
                int n = o.Read(Frame, got, Frame.Length - got);
                if (n <= 0) { Error = "renderer stopped"; Kill(); return false; }
                got += n;
            }
            Error = null;
            return true;
        }
        catch (Exception e) { Error = e.Message; Kill(); return false; }
    }

    void Kill() { try { if (proc != null && !proc.HasExited) proc.Kill(); } catch { } proc = null; }
    public void Dispose() { try { if (proc != null && !proc.HasExited) { Send("Q"); proc.StandardInput.BaseStream.Flush(); if (!proc.WaitForExit(500)) proc.Kill(); } } catch { } proc = null; }
}
