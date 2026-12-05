// Scripted acceptance run of Brick Studio: drives the real window through the editing workflow with
// the same pointer handlers a mouse uses, saves pictures of the actual window and writes a log.
//   BrickStudio.exe --studio-selftest <wallpaper|gif|video> <logo.png> <outdir>
//   BrickStudio.exe --studio-shot <png>          open as a user would (restores the last scene) and save a picture
using System;
using System.IO;
using System.Text;
using System.Windows;

static class StudioSelfTest
{
    static void Drag(StudioWindow f, SceneLayer l, double fromX, double fromY, double toX, double toY)
    {
        StageView s = f.Stage;
        s.DoDown(s.ToScreen(fromX, fromY));
        double dx = toX - l.X, dy = toY - l.Y;
        for (int i = 1; i <= 8; i++) { s.DoMove(s.ToScreen(fromX + dx * i / 8, fromY + dy * i / 8)); StudioWindow.Pump(15); }
        s.DoUp();
        StudioWindow.Pump(30);
    }

    public static int Shot(string png)
    {
        Application app = new Application();
        StudioWindow w = new StudioWindow();
        // not inside Loaded itself: WPF raises it from its render pass, and nothing repaints until it returns
        w.Loaded += delegate { w.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, (Action)delegate
        {
            StudioWindow.Pump(1800); w.WaitRender(); w.Shot(png);
            File.WriteAllText(png + ".txt", w.Doc.Name + "\r\n" + w.TelemetryLabel + "\r\n" + w.Diag + "\r\n" + w.Doc.Compile());
            w.Close();
        }); };
        app.Run(w);
        return 0;
    }

    // Builds the showcase scene through the editor itself (same calls the buttons make), applies it to
    // the Brick and saves pictures of the window.   BrickStudio.exe --studio-demo <video> <logo> <outdir>
    public static int Demo(string video, string logo, string outDir, bool dash)
    {
        Directory.CreateDirectory(outDir);
        StringBuilder log = new StringBuilder();
        Application app = new Application();
        StudioWindow f = new StudioWindow();
        f.Loaded += delegate { f.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, (Action)delegate
        {
            try
            {
                StudioWindow.Pump(500);
                if (dash)
                {
                    // the simple case: built-in theme dashboard over a wallpaper, nothing else
                    string dn = "Theme Wallpaper";
                    if (Directory.Exists(Path.Combine(SceneOps.SceneRoot, dn))) f.OpenScene(dn); else f.NewScene(dn);
                    f.Doc.Layers.Clear(); f.Doc.Dashboard = true; f.Doc.DashAlpha = 150; f.Doc.Vignette = false;
                    SceneLayer bk = f.ImportBackdrop(video);
                    log.AppendLine("backdrop: " + (bk == null ? "FAILED " + f.LastError : bk.Asset));
                    if (bk != null) bk.Scrim = 120;
                    f.Commit(); f.SelectLayer(null);
                    StudioWindow.Pump(1500); f.WaitRender(); f.SaveScene(false);
                    bool ok2; log.AppendLine("apply: " + SceneOps.Deploy(f.SceneDir, f.Doc, out ok2));
                    f.Shot(Path.Combine(outDir, "dash-editor.png"));
                    File.WriteAllText(Path.Combine(outDir, "dash.log"), log.ToString(), Encoding.UTF8);
                    f.Close(); return;
                }
                string name = "Ronin Night";
                if (Directory.Exists(Path.Combine(SceneOps.SceneRoot, name))) f.OpenScene(name); else f.NewScene(name);
                f.Doc.Layers.Clear(); f.Doc.Vignette = true; f.Doc.Background = "0A0E0C";
                SceneLayer back = f.ImportBackdrop(video);
                log.AppendLine("backdrop: " + (back == null ? "FAILED " + f.LastError : back.Asset));
                if (back != null) back.Scrim = 46;

                SceneLayer clock = f.AddPreset("t-clock", null); clock.X = 40; clock.Y = 36; clock.W = 280; clock.H = 88; clock.FontSize = 2;
                SceneLayer cpu = f.AddPreset("v-cput", null); cpu.X = 40; cpu.Y = 548; cpu.W = 288; cpu.H = 180;
                SceneLayer gpu = f.AddPreset("v-gpu", null); gpu.X = 696; gpu.Y = 548; gpu.W = 288; gpu.H = 180; gpu.Label = "GPU LOAD";
                SceneLayer ram = f.AddPreset("b-ram", null); ram.X = 352; ram.Y = 632; ram.W = 320; ram.H = 96;
                foreach (SceneLayer l in new SceneLayer[] { cpu, gpu, ram }) { l.Surface = "glass"; l.BgColor = "0A0E0C"; l.BgAlpha = 96; l.Blur = 2; l.Radius = 18; l.BorderW = 1; l.BorderColor = "5E645F"; l.Shadow = 1; }
                SceneLayer lg = f.ImportImage(logo);
                if (lg != null) { lg.W = 104; lg.H = 104; lg.X = 1024 - 104 - 40; lg.Y = 36; lg.Opacity = 235; f.SelectLayer(lg); f.Stage.DoDown(f.Stage.ToScreen(lg.X + 10, lg.Y + 10)); f.Stage.DoMove(f.Stage.ToScreen(lg.X + 14, lg.Y + 10)); f.Stage.DoMove(f.Stage.ToScreen(lg.X + 10, lg.Y + 10)); f.Stage.DoUp(); }
                f.Commit(); f.SelectLayer(cpu); f.RebuildInspector(); f.ShowLayers(false);
                StudioWindow.Pump(1500); f.WaitRender();
                f.SaveScene(false);
                bool ok; string res = SceneOps.Deploy(f.SceneDir, f.Doc, out ok);
                log.AppendLine("apply: " + res);
                f.Shot(Path.Combine(outDir, "demo-editor.png"));
                f.ShowLayers(false);
                log.AppendLine("telemetry shown in the preview: " + f.TelemetryLabel);
                log.AppendLine(f.Diag);
                File.WriteAllText(Path.Combine(outDir, "demo-scene.txt"), f.Doc.Compile());
            }
            catch (Exception e) { log.AppendLine("EXCEPTION: " + e); }
            File.WriteAllText(Path.Combine(outDir, "demo.log"), log.ToString(), Encoding.UTF8);
            f.Close();
        }); };
        app.Run(f);
        return 0;
    }

    // Templates, renamed titles and a timed logo effect.   BrickStudio.exe --studio-templates <logo> <outdir>
    public static int TemplatesRun(string logo, string outDir)
    {
        Directory.CreateDirectory(outDir);
        StringBuilder log = new StringBuilder(); int fails = 0;
        Application app = new Application();
        StudioWindow f = new StudioWindow();
        Action<bool, string> check = delegate(bool ok, string what) { log.AppendLine((ok ? "PASS  " : "FAIL  ") + what); if (!ok) fails++; };
        f.Loaded += delegate { f.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, (Action)delegate
        {
            try
            {
                StudioWindow.Pump(9000);                       // template thumbnails are rendered in the background
                f.Shot(Path.Combine(outDir, "tpl-1-picker.png"));
                foreach (StudioWindow.Template t in StudioWindow.Templates)
                {
                    SceneDoc d = t.Make();
                    check(d.Compile().StartsWith("pcscene1"), "template " + t.Id + " compiles (" + d.Layers.Count + " layers)");
                }
                f.NewFromTemplate("theme-1");
                check(f.Doc.Dashboard && f.Doc.Theme == 1, "new scene from the Midnight template: " + f.Doc.Name);
                f.Doc.Labels["CPU"] = "PROCESSOR"; f.Doc.Labels["HOST"] = "MY RIG"; f.Commit();
                check(f.Doc.Compile().Contains("N CPU=PROCESSOR") && f.Doc.Compile().Contains("N HOST=MY_RIG"), "titles renamed in the compiled scene");
                SceneLayer lg = f.ImportImage(logo);
                if (lg != null) { lg.W = 96; lg.H = 96; lg.X = 464; lg.Y = 336; lg.Fx = "glitch"; lg.FxEvery = 3000; lg.FxLasts = 800; f.SelectLayer(lg); f.Stage.DoDown(f.Stage.ToScreen(lg.X + 10, lg.Y + 10)); f.Stage.DoMove(f.Stage.ToScreen(lg.X + 14, lg.Y + 10)); f.Stage.DoMove(f.Stage.ToScreen(lg.X + 10, lg.Y + 10)); f.Stage.DoUp(); }
                f.Commit(); f.RebuildInspector();
                check(lg != null && f.Doc.Compile().Contains("fx=glitch fp=3000 fd=800"), "logo with a glitch effect every 3 s for 0.8 s");
                f.ShowLayers(false);
                StudioWindow.Pump(1200); f.WaitRender(); f.Shot(Path.Combine(outDir, "tpl-2-logo-effect.png"));
                f.SelectLayer(null); StudioWindow.Pump(400); f.WaitRender(); f.Shot(Path.Combine(outDir, "tpl-3-rename.png"));
                f.SaveScene(false);
                bool ok; string res = SceneOps.Deploy(f.SceneDir, f.Doc, out ok);
                check(ok, "apply to Brick: " + res);
                File.WriteAllText(Path.Combine(outDir, "tpl-scene.txt"), f.Doc.Compile());
            }
            catch (Exception e) { log.AppendLine("EXCEPTION: " + e); fails++; }
            log.AppendLine(fails == 0 ? "RESULT: all steps passed" : "RESULT: " + fails + " failure(s)");
            File.WriteAllText(Path.Combine(outDir, "tpl.log"), log.ToString(), Encoding.UTF8);
            f.Close();
        }); };
        app.Run(f);
        return fails == 0 ? 0 : 1;
    }

    // The everyday flow: default theme -> picture behind it (zoomed, shifted) -> logo in the theme colour -> apply.
    //   BrickStudio.exe --studio-flow <picture> <logo> <outdir>
    public static int Flow(string picture, string logo, string outDir)
    {
        Directory.CreateDirectory(outDir);
        StringBuilder log = new StringBuilder(); int fails = 0;
        Application app = new Application();
        StudioWindow f = new StudioWindow();
        Action<bool, string> check = delegate(bool ok, string what) { log.AppendLine((ok ? "PASS  " : "FAIL  ") + what); if (!ok) fails++; };
        f.Loaded += delegate { f.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, (Action)delegate
        {
            try
            {
                StudioWindow.Pump(5000);                       // lets the device check finish
                f.NewFromTemplate("theme-0");
                check(f.Doc.Dashboard && f.Doc.Theme == 0, "started from the default theme: " + f.Doc.Name);
                SceneLayer w = f.ImportBackdrop(picture);
                check(w != null && w.Type == "wallpaper", "picture added behind the dashboard: " + (w == null ? f.LastError : w.Asset));
                if (w != null)
                {
                    string before = w.Asset;
                    w.Zoom = 160; w.PanX = 60; w.PanY = -30; w.Scrim = 110; f.TestRasterBackdrop(w); f.Commit();
                    check(w.Asset != before && File.Exists(Path.Combine(f.SceneDir, w.Asset)), "zoomed to 160 % and shifted: " + w.Asset);
                    f.SelectLayer(w); f.ShowLayers(false); StudioWindow.Pump(800); f.WaitRender(); f.Shot(Path.Combine(outDir, "flow-1-picture.png"));
                }
                SceneLayer lg = f.ImportImage(logo);
                if (lg != null)
                {
                    lg.W = 88; lg.H = 88; lg.X = 468; lg.Y = 660; lg.Tint = StudioWindow.ThemeAccent[0]; lg.Fx = "pulse"; lg.FxEvery = 2000; lg.FxLasts = 2000;
                    f.SelectLayer(lg); f.Stage.DoDown(f.Stage.ToScreen(lg.X + 10, lg.Y + 10)); f.Stage.DoMove(f.Stage.ToScreen(lg.X + 14, lg.Y + 10)); f.Stage.DoMove(f.Stage.ToScreen(lg.X + 10, lg.Y + 10)); f.Stage.DoUp();
                    f.Commit(); f.RebuildInspector();
                }
                check(lg != null && File.Exists(Path.Combine(f.SceneDir, lg.Asset)), "logo recoloured to the theme accent");
                StudioWindow.Pump(800); f.WaitRender(); f.Shot(Path.Combine(outDir, "flow-2-logo.png"));
                f.SaveScene(false);
                bool ok; string res = SceneOps.Deploy(f.SceneDir, f.Doc, out ok);
                check(ok, "apply to Brick: " + res);
                log.AppendLine("device pill: " + f.DeviceLabel);
                File.WriteAllText(Path.Combine(outDir, "flow-scene.txt"), f.Doc.Compile());
            }
            catch (Exception e) { log.AppendLine("EXCEPTION: " + e); fails++; }
            log.AppendLine(fails == 0 ? "RESULT: all steps passed" : "RESULT: " + fails + " failure(s)");
            File.WriteAllText(Path.Combine(outDir, "flow.log"), log.ToString(), Encoding.UTF8);
            f.Close();
        }); };
        app.Run(f);
        return fails == 0 ? 0 : 1;
    }

    // The whole user journey, with drops built the way a browser builds them.
    //   BrickStudio.exe --studio-ux <picture> <logo.png> <outdir>
    public static int Ux(string picture, string logo, string outDir)
    {
        Directory.CreateDirectory(outDir);
        StringBuilder log = new StringBuilder(); int fails = 0;
        Application app = new Application();
        StudioWindow f = new StudioWindow();
        Action<bool, string> check = delegate(bool ok, string what) { log.AppendLine((ok ? "PASS  " : "FAIL  ") + what); if (!ok) fails++; };
        Func<string, string> grab = delegate(string name)       // keeps a copy of the Brick's screen on the Brick
        {
            string dev = AdbTool.FindBrick(), o; if (dev == null) return "no brick";
            StudioWindow.Pump(6000);
            AdbTool.Run("-s " + dev + " shell \"dd if=/dev/fb0 of=/tmp/" + name + ".raw bs=3145728 count=1 2>/dev/null; top -b -n 2 -d 2 | grep pcmon.elf | grep -v grep | tail -1\"", out o, 30000);
            return o.Trim();
        };
        f.Loaded += delegate { f.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, (Action)delegate
        {
            try
            {
                StudioWindow.Pump(5000);
                check(f.DeviceLabel == "Brick ready", "1 device found and the app is on it: " + f.DeviceLabel);
                f.NewFromTemplate("theme-1");
                check(f.Doc.Dashboard && f.Doc.Theme == 1, "2 started from a built-in theme: " + f.Doc.Name);

                // 3 a picture dragged from Explorer / saved from the web
                DataObject d1 = new DataObject(); d1.SetData(DataFormats.FileDrop, new string[] { picture });
                SceneLayer w = f.UseDropped(StudioWindow.SaveDropped(d1));
                check(w != null && w.Type == "wallpaper" && File.Exists(Path.Combine(f.SceneDir, w.Asset)), "3 dropped picture became the wallpaper: " + (w == null ? f.LastError : Path.GetFileName(w.Source)));
                if (w != null) { w.Scrim = 90; f.Commit(); }
                f.Doc.TextShadow = 2; f.Doc.DashAlpha = 140; f.Commit();
                check(f.Doc.Compile().Contains(" ts=2"), "4 text shadow on the dashboard");

                // 5 a picture dragged out of a browser: file contents + descriptor, no file on disk
                byte[] lb = File.ReadAllBytes(logo);
                byte[] desc = new byte[4 + 592]; desc[0] = 1; byte[] nm = Encoding.Unicode.GetBytes("brand-logo.png"); Buffer.BlockCopy(nm, 0, desc, 76, nm.Length);
                DataObject d2 = new DataObject(); d2.SetData("FileGroupDescriptorW", new MemoryStream(desc)); d2.SetData("FileContents", new MemoryStream(lb));
                SceneLayer lg = f.UseDropped(StudioWindow.SaveDropped(d2));
                check(lg != null && lg.Type == "image", "5 browser-style drop became a logo layer: " + (lg == null ? f.LastError : Path.GetFileName(lg.Source)));

                // 6 a page that only gives HTML with an inline picture
                DataObject d3 = new DataObject(); d3.SetData(DataFormats.Html, "<html><body><img alt=\"x\" src=\"data:image/png;base64," + Convert.ToBase64String(lb) + "\"></body></html>");
                string p3 = null; try { p3 = StudioWindow.SaveDropped(d3); } catch (Exception e) { log.AppendLine("   " + e.Message); }
                check(p3 != null && File.Exists(p3), "6 HTML drop with an inline picture is read");

                // 7 something that is not a picture is refused
                DataObject d4 = new DataObject(); d4.SetData("FileGroupDescriptorW", new MemoryStream(desc)); d4.SetData("FileContents", new MemoryStream(Encoding.ASCII.GetBytes("MZ this is not a picture at all, just bytes")));
                bool refused = false; try { StudioWindow.SaveDropped(d4); } catch { refused = true; }
                check(refused, "7 a non-picture drop is refused");

                if (lg != null)
                {
                    lg.W = 84; lg.H = 92; lg.X = 470; lg.Y = 338; lg.Fx = "glitch"; lg.FxEvery = 4000; lg.FxLasts = 700;
                    f.SelectLayer(lg); f.Stage.DoDown(f.Stage.ToScreen(lg.X + 10, lg.Y + 10)); f.Stage.DoMove(f.Stage.ToScreen(lg.X + 14, lg.Y + 10)); f.Stage.DoMove(f.Stage.ToScreen(lg.X + 10, lg.Y + 10)); f.Stage.DoUp();
                    f.Commit(); f.RebuildInspector();
                }
                f.SelectLayer(null); f.ShowLayers(false); StudioWindow.Pump(900); f.WaitRender(); f.Shot(Path.Combine(outDir, "ux-1-theme.png"));
                f.SaveScene(false);
                bool ok; string res = SceneOps.Deploy(f.SceneDir, f.Doc, out ok);
                check(ok, "8 apply to Brick: " + res);
                log.AppendLine("   brick: " + grab("ux1"));

                int before = f.Doc.Layers.Count;
                f.SplitDashboard();
                check(!f.Doc.Dashboard && f.Doc.Layers.Count == before + 14, "9 dashboard split into " + (f.Doc.Layers.Count - before) + " separate layers");
                SceneLayer cpu = f.Doc.Layers.Find(delegate(SceneLayer q) { return q.Type == "widget" && q.Sensor == "cpu" && q.Kind == "value"; });
                if (cpu != null) { cpu.Label = "PROCESSOR"; f.SelectLayer(cpu); f.Commit(); f.RebuildInspector(); }
                StudioWindow.Pump(900); f.WaitRender(); f.Shot(Path.Combine(outDir, "ux-2-split.png"));
                f.Undo(); f.Undo(); bool back = f.Doc.Dashboard; f.Redo(); f.Redo();
                check(back && !f.Doc.Dashboard, "10 undo brings the one-piece dashboard back, redo splits again");
                f.SaveScene(false);
                res = SceneOps.Deploy(f.SceneDir, f.Doc, out ok);
                check(ok, "11 apply the split version: " + res);
                log.AppendLine("   brick: " + grab("ux2"));
            }
            catch (Exception e) { log.AppendLine("EXCEPTION: " + e); fails++; }
            log.AppendLine(fails == 0 ? "RESULT: all steps passed" : "RESULT: " + fails + " failure(s)");
            File.WriteAllText(Path.Combine(outDir, "ux.log"), log.ToString(), Encoding.UTF8);
            f.Close();
        }); };
        app.Run(f);
        return fails == 0 ? 0 : 1;
    }

    // Two dropped logos on a black theme: one with the "data readout" effect.
    //   BrickStudio.exe --studio-logos <logoA> <logoB> <outdir>
    public static int Logos(string logoA, string logoB, string outDir)
    {
        Directory.CreateDirectory(outDir);
        StringBuilder log = new StringBuilder(); int fails = 0;
        Application app = new Application();
        StudioWindow f = new StudioWindow();
        Action<bool, string> check = delegate(bool ok, string what) { log.AppendLine((ok ? "PASS  " : "FAIL  ") + what); if (!ok) fails++; };
        f.Loaded += delegate { f.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, (Action)delegate
        {
            try
            {
                StudioWindow.Pump(4000);
                f.NewFromTemplate("theme-7");
                DataObject d1 = new DataObject(); d1.SetData(DataFormats.FileDrop, new string[] { logoA });
                SceneLayer a = f.UseDropped(StudioWindow.SaveDropped(d1));
                check(a != null && a.Type == "image", "logo A dropped: " + (a == null ? f.LastError : a.W + "x" + a.H + " after trimming its empty margin"));
                if (a != null)
                {
                    double ar = (double)a.H / a.W; a.W = 116; a.H = (int)(116 * ar); a.X = 640; a.Y = 728 - a.H; f.TestRaster(a);
                    a.Fx = "compute"; a.FxEvery = 5000; a.FxLasts = 2400; f.Commit();
                    check(f.Doc.Compile().Contains("fx=compute fp=5000 fd=2400"), "logo A has the data readout effect, 2.4 s every 5 s");
                }
                DataObject d2 = new DataObject(); d2.SetData(DataFormats.FileDrop, new string[] { logoB });
                SceneLayer b = f.UseDropped(StudioWindow.SaveDropped(d2));
                check(b != null && b.Type == "image", "logo B dropped: " + (b == null ? f.LastError : b.W + "x" + b.H));
                if (b != null) { b.W = 44; b.H = 44; b.X = 566; b.Y = 10; f.TestRaster(b); f.Commit(); }
                if (a != null) { f.SelectLayer(a); f.RebuildInspector(); }
                f.ShowLayers(false); StudioWindow.Pump(1200); f.WaitRender(); f.Shot(Path.Combine(outDir, "logos-editor.png"));
                f.SaveScene(false);
                bool ok; string res = SceneOps.Deploy(f.SceneDir, f.Doc, out ok);
                check(ok, "apply to Brick: " + res);
                string dev = AdbTool.FindBrick(), o;
                StudioWindow.Pump(5000);
                if (dev != null) AdbTool.Run("-s " + dev + " shell \"for i in 1 2 3 4 5 6 7 8 9 10; do dd if=/dev/fb0 of=/tmp/lg$i.raw bs=3145728 count=1 2>/dev/null; usleep 450000; done; top -b -n 2 -d 2 | grep pcmon.elf | grep -v grep | tail -1\"", out o, 60000); else o = "no brick";
                log.AppendLine("   brick: " + o.Trim());
            }
            catch (Exception e) { log.AppendLine("EXCEPTION: " + e); fails++; }
            log.AppendLine(fails == 0 ? "RESULT: all steps passed" : "RESULT: " + fails + " failure(s)");
            File.WriteAllText(Path.Combine(outDir, "logos.log"), log.ToString(), Encoding.UTF8);
            f.Close();
        }); };
        app.Run(f);
        return fails == 0 ? 0 : 1;
    }

    // The default three-screen PLAN K template: every screen rendered, screen management, drop chooser, Brick rotation.
    //   BrickStudio.exe --studio-screens <logo> <outdir>
    public static int Screens(string logo, string outDir)
    {
        Directory.CreateDirectory(outDir);
        StringBuilder log = new StringBuilder(); int fails = 0;
        Application app = new Application();
        StudioWindow f = new StudioWindow();
        Action<bool, string> check = delegate(bool ok, string what) { log.AppendLine((ok ? "PASS  " : "FAIL  ") + what); if (!ok) fails++; };
        f.Loaded += delegate { f.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, (Action)delegate
        {
            try
            {
                StudioWindow.Pump(3000);
                f.NewFromTemplate("plank");
                check(f.Doc.Screens.Count == 3 && f.Doc.Template == "plank", "PLAN K template has 3 screens: " + f.Doc.Screens[0].Name + " / " + f.Doc.Screens[1].Name + " / " + f.Doc.Screens[2].Name);
                check(!f.Doc.Dashboard && f.Doc.Layers.Exists(delegate(SceneLayer q) { return q.Kind == "sec" && q.Sensor == "cpu"; }), "screen 1 is made of editable blocks (" + f.Doc.Layers.Count + " layers), no monolithic dashboard");
                for (int i = 0; i < 3; i++)
                {
                    f.SelectScreen(i); StudioWindow.Pump(500); f.WaitRender(); StudioWindow.Pump(900); f.WaitRender();
                    f.SaveFrame(Path.Combine(outDir, "screen-" + (i + 1) + ".png"));
                    f.Shot(Path.Combine(outDir, "editor-screen-" + (i + 1) + ".png"));
                    check(f.Stage.Frame != null, "screen " + (i + 1) + " rendered by the device renderer");
                }
                f.SelectScreen(0);
                SceneLayer cpu = f.Doc.Layers.Find(delegate(SceneLayer q) { return q.Sensor == "cpu"; });
                f.SelectLayer(cpu); f.RebuildInspector(); StudioWindow.Pump(600); f.WaitRender(); f.Shot(Path.Combine(outDir, "editor-block-selected.png"));

                // blocks: the factory order must lay out exactly as the factory template, then hide / reorder
                Func<string, SceneLayer> blk = delegate(string id) { return f.Doc.Layers.Find(delegate(SceneLayer q) { return q.Kind == "sec" && q.Sensor == id; }); };
                string geo0 = ""; foreach (SceneLayer q in f.Doc.Layers) if (q.Kind == "sec") geo0 += q.Sensor + ":" + q.X + "," + q.Y + "," + q.W + "," + q.H + "," + q.Visible + ";";
                bool fit0 = f.ArrangeBlocks();
                string geo1 = ""; foreach (SceneLayer q in f.Doc.Layers) if (q.Kind == "sec") geo1 += q.Sensor + ":" + q.X + "," + q.Y + "," + q.W + "," + q.H + "," + q.Visible + ";";
                check(fit0 && geo0 == geo1, "auto-arrange reproduces the factory System layout" + (geo0 == geo1 ? "" : "\n   was " + geo0 + "\n   now " + geo1));
                f.TestBlock("gpu", false);
                check(!blk("gpu").Visible && blk("ram").X == 552 && blk("ram").Y == 66 && blk("drives").X == 552 && blk("drives").Y == 182, "GPU switched off: RAM and Drives move up into the right column");
                f.WaitRender(); StudioWindow.Pump(600); f.SaveFrame(Path.Combine(outDir, "blocks-no-gpu.png"));
                f.TestBlock("gpu", true); f.TestBlockBefore("drives", "cpu");
                check(blk("drives").X == 40 && blk("drives").Y == 66 && blk("cpu").X == 552, "Drives dragged above CPU: it takes the first slot, CPU the second");
                f.WaitRender(); StudioWindow.Pump(600); f.SaveFrame(Path.Combine(outDir, "blocks-reordered.png"));
                f.SelectLayer(null); f.RebuildInspector(); StudioWindow.Pump(400); f.Shot(Path.Combine(outDir, "editor-blocks-list.png"));
                f.TestScreenOp("restore", 0);
                f.SelectScreen(1); f.TestBlock("pump", false);
                check(blk("coolant").X == 40 && blk("coolant").Y == 66, "no pump on this PC: Coolant takes the first slot on Cooling");
                f.WaitRender(); StudioWindow.Pump(600); f.SaveFrame(Path.Combine(outDir, "blocks-no-pump.png"));
                f.TestScreenOp("restore", 0); f.SelectScreen(0);

                // a block moves to another screen, both screens are laid out again; reset brings it home
                Func<int, string, SceneLayer> on = delegate(int si, string id) { return f.Doc.Screens[si].Layers.Find(delegate(SceneLayer q) { return q.Kind == "sec" && q.Sensor == id; }); };
                f.TestMoveBlock("gpu", 1);
                check(on(0, "gpu") == null && on(1, "gpu") != null && on(0, "ram").X == 552 && on(0, "ram").Y == 66, "GPU moved to screen 2: gone from System, System re-arranged");
                f.WaitRender(); StudioWindow.Pump(600); f.SaveFrame(Path.Combine(outDir, "blocks-moved-from.png"));
                f.SelectScreen(1); f.WaitRender(); StudioWindow.Pump(600); f.SaveFrame(Path.Combine(outDir, "blocks-moved-to.png"));
                f.SelectLayer(null); f.RebuildInspector(); StudioWindow.Pump(400); f.Shot(Path.Combine(outDir, "editor-blocks-moved.png"));
                f.SetFree(true); SceneLayer fg = on(1, "gpu"); fg.X = 300; fg.Y = 200; f.TestBlock("claude", false);
                check(fg.X == 300 && fg.Y == 200, "free placement: a hand-placed block stays put when another one is switched off");
                f.AutoArrangeNow(); check(fg.X != 300, "Auto arrange lines the blocks up again");
                f.SetFree(false);
                f.SelectScreen(0); f.TestScreenOp("restore", 0);
                check(on(0, "gpu") != null && on(1, "gpu") == null, "Reset screen brings GPU home and removes it from screen 2");
                f.SelectScreen(1); f.TestScreenOp("restore", 0); f.SelectScreen(0);

                string before = f.Doc.ToJson();
                f.TestScreenOp("dup", 0); check(f.Doc.Screens.Count == 4 && f.Doc.Cur == 1, "duplicate screen -> 4 screens");
                f.TestScreenOp("right", 1); check(f.Doc.Screens[2].Name.EndsWith("copy") && f.Doc.Cur == 2, "move right keeps the moved screen selected (now #" + (f.Doc.Cur + 1) + ")");
                f.TestScreenOp("del", 2); check(f.Doc.Screens.Count == 3, "remove screen -> 3 screens");
                f.TestScreenOp("add", 0); check(f.Doc.Screens.Count == 4, "add screen -> 4 screens, framed with header and footer: " + f.Doc.Layers.Count + " layers");
                f.TestScreenOp("del", f.Doc.Cur);
                f.SelectScreen(0);

                SceneLayer lg = f.UseDroppedAs(logo, true);
                check(lg != null && lg.Type == "image", "dropped picture used as a logo layer: " + (lg == null ? f.LastError : lg.W + "x" + lg.H));
                if (lg != null) { double ar = (double)lg.H / lg.W; lg.W = 96; lg.H = Math.Max(8, (int)(96 * ar)); lg.X = 1024 - 40 - lg.W; lg.Y = 640; f.TestRaster(lg); f.Commit(); }
                SceneLayer wp = f.UseDroppedAs(logo, false);
                check(wp != null && (wp.Type == "wallpaper" || wp.Type == "anim"), "same picture can be chosen as the wallpaper instead");
                Func<int> walled = delegate { int n = 0; foreach (SceneScreen s in f.Doc.Screens) if (s.Layers.Exists(delegate(SceneLayer q) { return q.Type == "wallpaper" || q.Type == "anim"; })) n++; return n; };
                check(walled() == 1 && f.Doc.Layers.Contains(wp), "the wallpaper belongs to the screen it was put on: " + walled() + " of " + f.Doc.Screens.Count + " screens have one");
                f.TestScreenOp("add", 0); check(walled() == 1, "a new screen starts without the other screen's wallpaper"); f.TestScreenOp("del", f.Doc.Cur); f.SelectScreen(0);
                f.Doc.SharedBackdrop = true; f.Commit();
                check(walled() == f.Doc.Screens.Count, "\"Same wallpaper on every screen\" puts it on all " + f.Doc.Screens.Count + " screens");
                f.Doc.SharedBackdrop = false; f.Commit();
                f.Doc.Screens[1].Layers.RemoveAll(delegate(SceneLayer q) { return q.Type == "wallpaper" || q.Type == "anim"; }); f.Commit();
                check(walled() == f.Doc.Screens.Count - 1 && f.Doc.Layers.Contains(wp), "switched off again: removing it from screen 2 leaves the other screens alone");
                // a picture layer is never squeezed: the whole picture by default, cropped to the box on request
                if (lg != null && wp != null)
                {
                    SceneLayer pic = f.Doc.Layers.Find(delegate(SceneLayer q) { return q.Id == lg.Id; });
                    if (pic != null)
                    {
                        double ar0 = (double)pic.W / pic.H;
                        pic.W = 1024; pic.H = 768; f.TestRaster(pic);
                        check(Math.Abs((double)pic.W / pic.H - ar0) < 0.06 && pic.W <= 1024 && pic.H <= 768, "a picture layer typed to 1024x768 keeps its proportions: " + pic.W + "x" + pic.H);
                        pic.Scale = "crop"; pic.X = 0; pic.Y = 0; pic.W = 1024; pic.H = 768; f.TestRaster(pic);
                        check(pic.W == 1024 && pic.H == 768, "\"Fill the box\" covers 1024x768 by cropping: " + pic.W + "x" + pic.H);
                        f.Commit(); f.WaitRender(); StudioWindow.Pump(500); f.SaveFrame(Path.Combine(outDir, "picture-cover.png"));
                        f.SelectLayer(pic); StudioWindow.Pump(400); f.Shot(Path.Combine(outDir, "editor-picture-layer.png"));
                        f.SelectLayer(wp); StudioWindow.Pump(400); f.Shot(Path.Combine(outDir, "editor-wallpaper-layer.png"));
                    }
                    else check(false, "the logo layer is still on screen 1");
                }
                f.TestScreenOp("restore-all", 0);
                check(f.Doc.Screens.Count == 3 && !f.Doc.Layers.Exists(delegate(SceneLayer q) { return q.Type == "wallpaper" || q.Type == "image"; }), "restore factory template removes the edits");
                f.WaitRender(); f.SaveScene(false);

                // how one screen gives way to the next: written into the scene, playable in the editor;
                // a double-click on a screen asks the Brick for it
                Func<string> head = delegate { return f.Doc.Compile().Split('\n')[0]; };
                check(head().Contains(" tr=1 trd=450"), "a new theme changes screens with Depth for 0.45 s: " + head());
                f.Doc.Transition = "sweep"; f.Doc.TransitionMs = 600; f.Commit();
                check(head().Contains(" tr=4 trd=600"), "Sweep, 0.60 s is written into the scene: " + head());
                SceneDoc back = SceneDoc.FromJson(f.Doc.ToJson());
                check(back.Transition == "sweep" && back.TransitionMs == 600, "and survives saving and opening");
                f.SelectScreen(0); f.SelectLayer(null); f.RebuildInspector(); f.WaitRender(); StudioWindow.Pump(300);
                f.SaveFrame(Path.Combine(outDir, "change-before.png"));
                f.PreviewTransition(); StudioWindow.Pump(330);
                check(f.TransitionPlaying, "Preview plays the change in the editor");
                f.SaveFrame(Path.Combine(outDir, "change-mid.png"));
                DateTime until = DateTime.Now.AddSeconds(8); while (f.TransitionPlaying && DateTime.Now < until) StudioWindow.Pump(40);
                check(!f.TransitionPlaying, "the preview ends by itself (there and back)");
                f.WaitRender(); StudioWindow.Pump(300); f.SaveFrame(Path.Combine(outDir, "change-after.png"));
                f.TestScrollInspectorToEnd(); StudioWindow.Pump(400); f.Shot(Path.Combine(outDir, "editor-screen-change.png"));
                string why = f.ShowOnBrick(1);
                check(f.Doc.Cur == 1 && why != null, "double-click on screen 2 selects it; run outside the tray program it says why the Brick is not asked: " + why);
                string req = Path.Combine(outDir, "brick-command-check.txt");
                BrickCommand.GoToScreen(2); string sent = File.Exists(BrickCommand.RequestFile) ? File.ReadAllText(BrickCommand.RequestFile) : "";
                check(System.Text.RegularExpressions.Regex.IsMatch(sent, "^go=[0-9]{1,9}:2$"), "the request for the Brick is one token: " + sent);
                f.SelectScreen(0);
                if (Environment.GetEnvironmentVariable("BRICKSTUDIO_TEST_NODEVICE") == "1") { log.AppendLine("SKIP  apply to Brick (BRICKSTUDIO_TEST_NODEVICE=1): the Brick keeps the theme it shows"); throw new OperationCanceledException(); }
                f.Doc.Rotate = 4; bool ok; string res = SceneOps.Deploy(f.SceneDir, f.Doc, out ok);
                check(ok, "apply to Brick (rotation 4 s for the capture): " + res);
                string dev = AdbTool.FindBrick(), o = "no brick";
                if (dev != null)
                {
                    StudioWindow.Pump(4000);
                    AdbTool.Run("-s " + dev + " shell \"for i in 1 2 3 4 5 6 7 8 9 10 11 12; do dd if=/dev/fb0 of=/tmp/sc$i.raw bs=3145728 count=1 2>/dev/null; usleep 1150000; done; top -b -n 2 -d 2 | grep pcmon.elf | grep -v grep | tail -1\"", out o, 90000);
                }
                log.AppendLine("   brick: " + o.Trim());
                f.Doc.Rotate = 0; res = SceneOps.Deploy(f.SceneDir, f.Doc, out ok);
                check(ok, "apply to Brick (manual switching): " + res);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { log.AppendLine("EXCEPTION: " + e); fails++; }
            log.AppendLine(fails == 0 ? "RESULT: all steps passed" : "RESULT: " + fails + " failure(s)");
            File.WriteAllText(Path.Combine(outDir, "screens.log"), log.ToString(), Encoding.UTF8);
            f.Close();
        }); };
        app.Run(f);
        return fails == 0 ? 0 : 1;
    }

    // The six destinations of the unified window, as pictures.   BrickStudio.exe --studio-shell <outdir>
    public static int Shell(string outDir)
    {
        Directory.CreateDirectory(outDir);
        StringBuilder log = new StringBuilder(); int fails = 0;
        Application app = new Application();
        StudioWindow f = new StudioWindow();
        Action<bool, string> check = delegate(bool ok, string what) { log.AppendLine((ok ? "PASS  " : "FAIL  ") + what); if (!ok) fails++; };
        f.Loaded += delegate { f.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, (Action)delegate
        {
            try
            {
                StudioWindow.Pump(6000);
                if (AppHost.Hw == null)
                {
                    Hw demo = new Hw(); FanEngine eng = new FanEngine();
                    string[] nm = { "GPU Fan 1", "GPU Fan 2", "Fan #1", "Fan #2" }; float[] pc = { 0, 0, 45, 30 }, rp = { 0, 0, 1200, 800 };
                    for (int i = 0; i < nm.Length; i++) { FanInfo fi = new FanInfo(); fi.Id = "/demo/control/" + i; fi.Name = nm[i]; fi.IsGpu = i < 2; fi.Hardware = i < 2 ? "Demo graphics card" : "Demo fan controller"; fi.Percent = pc[i]; fi.Rpm = rp[i]; fi.Min = i < 2 ? 30 : 0; demo.Fans.Add(fi); }
                    TempInfo t1 = new TempInfo(); t1.Id = "/intelcpu/0/temperature/0"; t1.Name = "CPU Package"; t1.Hardware = "Demo processor"; t1.Value = 52; demo.Temps.Add(t1);
                    TempInfo t2 = new TempInfo(); t2.Id = "/gpu-nvidia/0/temperature/0"; t2.Name = "GPU Core"; t2.Hardware = "Demo graphics card"; t2.Value = 44; demo.Temps.Add(t2);
                    FanConfig on = new FanConfig(); on.Id = "/demo/control/2"; on.Enabled = true; on.Source = t1.Id; on.Label = "Front"; on.Curve = FanConfig.DefaultBoardCurve(); eng.Set(on);
                    AppHost.Hw = demo; AppHost.Fans = eng; AppHost.SaveFans = delegate { };
                }
                foreach (string d in new string[] { "device", "templates", "settings", "fans", "lights", "custom", "studio" })
                {
                    f.Nav(d); StudioWindow.Pump(d == "device" ? 5000 : 1500);
                    f.Shot(Path.Combine(outDir, "app-" + d + ".png"));
                    check(f.Destination == d, "destination " + d + " opens");
                }
            }
            catch (Exception e) { log.AppendLine("EXCEPTION: " + e); fails++; }
            log.AppendLine(fails == 0 ? "RESULT: all steps passed" : "RESULT: " + fails + " failure(s)");
            File.WriteAllText(Path.Combine(outDir, "shell.log"), log.ToString(), Encoding.UTF8);
            f.Close();
        }); };
        app.Run(f);
        return fails == 0 ? 0 : 1;
    }

    public static int Run(string wall, string logo, string outDir)
    {
        Directory.CreateDirectory(outDir);
        StringBuilder log = new StringBuilder(); int fails = 0;
        Application app = new Application();
        StudioWindow f = new StudioWindow();
        Action<bool, string> check = delegate(bool ok, string what) { log.AppendLine((ok ? "PASS  " : "FAIL  ") + what); if (!ok) fails++; };
        f.Loaded += delegate { f.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, (Action)delegate
        {
            try
            {
                StudioWindow.Pump(600);
                f.NewScene("Slice " + DateTime.Now.ToString("HHmmss")); f.WaitRender(); f.Shot(Path.Combine(outDir, "01-blank.png"));
                check(f.Doc.Layers.Count == 0, "1-2 blank 1024x768 scene: " + f.Doc.Name);

                SceneLayer w = f.ImportBackdrop(wall); f.WaitRender();
                check(w != null && File.Exists(Path.Combine(f.SceneDir, w.Asset)), "3 backdrop imported: " + (w == null ? "none - " + f.LastError : w.Type + " " + w.Asset + " " + new FileInfo(Path.Combine(f.SceneDir, w.Asset)).Length + " bytes"));

                SceneLayer cpu = f.AddPreset("v-cput", null);
                Drag(f, cpu, cpu.X + cpu.W / 2.0, cpu.Y + cpu.H / 2.0, 80, 520);
                SceneLayer gpu = f.AddPreset("v-gpu", null);
                f.WaitRender(); f.Shot(Path.Combine(outDir, "02-widgets-added.png"));
                Drag(f, gpu, gpu.X + gpu.W / 2.0, gpu.Y + gpu.H / 2.0, 664, 112);
                check(cpu.X == 80 && cpu.Y == 520, "4,6 CPU temperature widget dragged to " + cpu.X + "," + cpu.Y + " (want 80,520)");
                check(gpu.X == 664 && gpu.Y == 112, "5,6 GPU load widget dragged to " + gpu.X + "," + gpu.Y + " (want 664,112)");

                f.SelectLayer(cpu); StudioWindow.Pump(200);
                StageView s = f.Stage;
                s.DoDown(s.ToScreen(cpu.X + cpu.W, cpu.Y + cpu.H));
                for (int i = 1; i <= 6; i++) { s.DoMove(s.ToScreen(cpu.X + 300 + 96 * i / 6.0, cpu.Y + 170 + 24 * i / 6.0)); StudioWindow.Pump(15); }
                f.Shot(Path.Combine(outDir, "03-resizing.png"));
                s.DoUp();
                check(cpu.W == 400 && cpu.H == 192, "7 resized with the bottom-right handle to " + cpu.W + "x" + cpu.H + " (want 400x192)");

                cpu.Surface = "glass"; cpu.BgAlpha = 110; cpu.Blur = 2; cpu.BgColor = "0A0E0C"; gpu.Surface = "none";
                f.Commit(); f.RebuildInspector(); f.WaitRender();
                check(f.Doc.Compile().Contains("sf=glass") && f.Doc.Compile().Contains("bl=2") && f.Doc.Compile().Contains("sf=none"), "8 surfaces: CPU glass with real blur, GPU transparent");

                SceneLayer lg = f.ImportImage(logo); f.WaitRender();
                int before = f.Doc.Layers.IndexOf(lg);
                f.SelectLayer(lg); f.MoveLayer(-1); f.MoveLayer(-1);
                int after = f.Doc.Layers.IndexOf(lg);
                check(lg != null && after == before - 2, "9-10 logo added and reordered: layer index " + before + " -> " + after + " (below both widgets)");
                Drag(f, lg, lg.X + lg.W / 2.0, lg.Y + lg.H / 2.0, 1024 - lg.W - 48, 768 - lg.H - 48);

                int n = f.Doc.Layers.Count; int lx = lg.X;
                f.Undo(); bool undone = f.Doc.Layers.Find(delegate(SceneLayer q) { return q.Id == lg.Id; }).X != lx;
                f.Redo(); bool redone = f.Doc.Layers.Find(delegate(SceneLayer q) { return q.Id == lg.Id; }).X == lx;
                check(undone && redone && f.Doc.Layers.Count == n, "undo / redo round trip");
                cpu = f.Doc.Layers.Find(delegate(SceneLayer q) { return q.Id == cpu.Id; });

                f.SelectLayer(cpu);
                StudioWindow.Pump(1500);
                f.ShowLayers(false);
                f.SelectLayer(null); StudioWindow.Pump(300); f.Shot(Path.Combine(outDir, "04-scene-inspector.png"));
                f.SelectLayer(cpu); StudioWindow.Pump(300);

                f.SaveScene(false);
                check(File.Exists(Path.Combine(f.SceneDir, "scene.json")) && File.Exists(Path.Combine(f.SceneDir, "scene.txt")), "11 saved: " + f.SceneDir);
                bool ok; string res = SceneOps.Deploy(f.SceneDir, f.Doc, out ok);
                check(ok, "12 apply to Brick: " + res);
                f.WaitRender(); f.Shot(Path.Combine(outDir, "05-final-editor.png"));
                log.AppendLine("telemetry shown in the preview: " + f.TelemetryLabel);
                File.WriteAllText(Path.Combine(outDir, "scene.txt"), f.Doc.Compile());
            }
            catch (Exception e) { log.AppendLine("EXCEPTION: " + e); fails++; }
            log.AppendLine(fails == 0 ? "RESULT: all steps passed" : "RESULT: " + fails + " failure(s)");
            File.WriteAllText(Path.Combine(outDir, "selftest.log"), log.ToString(), Encoding.UTF8);
            f.Close();
        }); };
        try { app.Run(f); }
        catch (Exception e) { File.WriteAllText(Path.Combine(outDir, "selftest.log"), log + "\r\nCRASH: " + e, Encoding.UTF8); return 2; }
        return fails == 0 ? 0 : 1;
    }
}
