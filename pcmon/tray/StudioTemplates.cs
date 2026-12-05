// Brick Studio: ready-made starting points. Nobody should have to begin from an empty canvas - pick a
// template (every built-in Brick theme is one), then rename, restyle, add a wallpaper or a logo.
using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

partial class StudioWindow
{
    public class Template { public string Id, Title, Note; public Func<SceneDoc> Make; }

    static SceneLayer Tw(string kind, string sensor, int x, int y, int w, int h)
    {
        Preset p = Array.Find(Presets, delegate(Preset q) { return q.Kind == kind && q.Sensor == sensor; });
        if (p == null) p = Array.Find(Presets, delegate(Preset q) { return q.Kind == kind; });
        SceneLayer l = FromPreset(p);
        l.X = x; l.Y = y; l.W = w; l.H = h;
        if (kind != "clock" && kind != "text") { l.Surface = "glass"; l.BgColor = "0A0E0C"; l.BgAlpha = 110; l.Radius = 18; l.BorderW = 1; l.BorderColor = "3A403A"; }
        return l;
    }
    static SceneDoc ThemeDoc(int theme)
    {
        // the classic dashboard has two pages; each is a screen here so both can be seen and decorated
        SceneDoc d = new SceneDoc(); d.Dashboard = true; d.Theme = theme; d.DashAlpha = 150;
        d.Screens[0].Name = "System"; d.Screens.Add(new SceneScreen { Name = "Cooling and AI" }); d.SelectScreen(0);
        return d;
    }

    static List<Template> templates;
    public static List<Template> Templates
    {
        get
        {
            if (templates != null) return templates;
            templates = new List<Template>();
            templates.Add(new Template { Id = "plank", Title = "PLAN K", Note = "3 screens · every block editable", Make = delegate { return PlanKDoc(0); } });
            for (int i = 0; i < SceneDoc.ThemeNames.Length; i++)
            {
                int th = i;
                templates.Add(new Template { Id = "theme-" + i, Title = SceneDoc.ThemeNames[i], Note = "Classic dashboard", Make = delegate { return ThemeDoc(th); } });
            }
            templates.Add(new Template { Id = "hud", Title = "Glass HUD", Note = "Widgets for a wallpaper", Make = delegate
            {
                SceneDoc d = new SceneDoc(); d.Background = "10140F"; d.Vignette = true;
                SceneLayer c = Tw("clock", "", 40, 36, 280, 88); d.Layers.Add(c);
                d.Layers.Add(Tw("value", "cput", 40, 548, 288, 180));
                SceneLayer r = Tw("bar", "ram", 352, 632, 320, 96); d.Layers.Add(r);
                SceneLayer g = Tw("value", "gpu", 696, 548, 288, 180); g.Label = "GPU LOAD"; d.Layers.Add(g);
                return d;
            } });
            templates.Add(new Template { Id = "gauges", Title = "Gauges", Note = "Four radial gauges", Make = delegate
            {
                SceneDoc d = new SceneDoc(); d.Background = "121512";
                d.Layers.Add(Tw("clock", "", 372, 40, 280, 88));
                string[] s = { "cpu", "gpu", "cput", "gput" };
                for (int i = 0; i < 4; i++) d.Layers.Add(Tw("gauge", s[i], 40 + i * 240, 240, 224, 260));
                d.Layers.Add(Tw("bar", "ram", 40, 560, 944, 96));
                return d;
            } });
            templates.Add(new Template { Id = "graphs", Title = "Graphs", Note = "History lines", Make = delegate
            {
                SceneDoc d = new SceneDoc(); d.Background = "101314";
                d.Layers.Add(Tw("spark", "cpu", 40, 40, 460, 240));
                d.Layers.Add(Tw("spark", "gpu", 524, 40, 460, 240));
                d.Layers.Add(Tw("value", "cput", 40, 304, 300, 170));
                d.Layers.Add(Tw("value", "gput", 362, 304, 300, 170));
                d.Layers.Add(Tw("value", "gpuw", 684, 304, 300, 170));
                d.Layers.Add(Tw("spark", "ram", 40, 498, 944, 220));
                return d;
            } });
            templates.Add(new Template { Id = "clock", Title = "Minimal clock", Note = "Clock and one line", Make = delegate
            {
                SceneDoc d = new SceneDoc(); d.Background = "0E100E"; d.Vignette = true;
                SceneLayer c = Tw("clock", "", 212, 250, 600, 150); c.FontSize = 3; c.Align = 1; d.Layers.Add(c);
                SceneLayer t = Tw("text", "", 212, 420, 600, 70); t.Text = "YOUR TEXT"; t.FontSize = 1; t.Align = 1; t.Fg = "858B87"; d.Layers.Add(t);
                return d;
            } });
            templates.Add(new Template { Id = "blank", Title = "Blank", Note = "Empty canvas", Make = delegate { return new SceneDoc(); } });
            return templates;
        }
    }

    public void NewFromTemplate(string id)
    {
        Template t = Templates.Find(delegate(Template q) { return q.Id == id; });
        if (t == null) return;
        NewScene(UniqueName(t.Id == "blank" ? "Scene" : t.Title));
        string name = doc.Name;
        doc = t.Make(); doc.Name = name; screenThumbs.Clear();
        undo.Clear(); redo.Clear(); committed = doc.ToJson();
        stage.Select(null, false);
        AfterDocChange(); RebuildInspector();
        WaitRender(); SaveScene(false); BuildScreenThumbs();
        ShowLayers(true);
        Toast(t.Id == "blank" ? "Blank scene created" : "Started from the " + t.Title + " template - change anything you like");
    }

    readonly Dictionary<string, BitmapSource> templateThumbs = new Dictionary<string, BitmapSource>();
    readonly Dictionary<string, Image> templateImages = new Dictionary<string, Image>();

    // called on the thumbnail thread with the shared renderer process
    void BuildTemplateThumbs(PreviewHost h, string dir)
    {
        foreach (Template t in Templates)
        {
            SceneDoc d = t.Make();
            bool ok = false;
            for (int i = 0; i < 6; i++) ok = h.Render(dir, d.Compile(), SceneOps.SampleLine, 0, 0.2);   // a few frames so rolling numbers settle
            if (!ok) continue;
            const int k = 4; int w = SceneOps.CW / k, hh = SceneOps.CH / k;
            byte[] small = new byte[w * hh * 4];
            for (int y = 0; y < hh; y++)
                for (int x = 0; x < w; x++)
                {
                    int b = 0, g = 0, r = 0;
                    for (int j = 0; j < k; j++)
                        for (int i = 0; i < k; i++) { int o = ((y * k + j) * SceneOps.CW + x * k + i) * 4; b += h.Frame[o]; g += h.Frame[o + 1]; r += h.Frame[o + 2]; }
                    int p = (y * w + x) * 4; small[p] = (byte)(b / 16); small[p + 1] = (byte)(g / 16); small[p + 2] = (byte)(r / 16);
                }
            BitmapSource bs = BitmapSource.Create(w, hh, 96, 96, PixelFormats.Bgr32, null, small, w * 4); bs.Freeze();
            string id = t.Id;
            Dispatcher.BeginInvoke((Action)delegate
            {
                templateThumbs[id] = bs;
                Image img; if (templateImages.TryGetValue(id, out img)) { img.Source = bs; img.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))); }
            });
        }
    }

    // formats GDI+ cannot read (WebP...) are converted once to PNG by Windows' own codecs
    static string PngIfNeeded(string path)
    {
        string e = Path.GetExtension(path).ToLowerInvariant();
        if (e != ".webp" && e != ".heic" && e != ".avif" && e != ".tif" && e != ".tiff") return path;
        string dir = Path.Combine(SceneOps.LibraryRoot, "converted"); Directory.CreateDirectory(dir);
        string dst = Path.Combine(dir, Path.GetFileNameWithoutExtension(path) + "-" + new FileInfo(path).Length + ".png");
        if (File.Exists(dst)) return dst;
        BitmapDecoder dec = BitmapDecoder.Create(new Uri(path), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        PngBitmapEncoder enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(dec.Frames[0]));
        using (FileStream fs = File.Create(dst)) enc.Save(fs);
        return dst;
    }

    // logos often come with a wide empty margin; cut it off so the layer box hugs the mark
    static string TrimIfNeeded(string path)
    {
        try
        {
            BitmapDecoder dec = BitmapDecoder.Create(new Uri(path), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            FormatConvertedBitmap f = new FormatConvertedBitmap(dec.Frames[0], PixelFormats.Bgra32, null, 0);
            int w = f.PixelWidth, h = f.PixelHeight; if (w * (long)h > 36000000) return path;
            byte[] px = new byte[w * h * 4]; f.CopyPixels(px, w * 4, 0);
            int x0 = w, y0 = h, x1 = -1, y1 = -1;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    if (px[(y * w + x) * 4 + 3] > 12) { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
            if (x1 < 0) return path;
            int cw = x1 - x0 + 1, ch = y1 - y0 + 1;
            if (cw > w * 0.94 && ch > h * 0.94) return path;
            string dir = Path.Combine(SceneOps.LibraryRoot, "converted"); Directory.CreateDirectory(dir);
            string dst = Path.Combine(dir, Path.GetFileNameWithoutExtension(path) + "-trim.png");
            PngBitmapEncoder enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(new CroppedBitmap(f, new Int32Rect(x0, y0, cw, ch))));
            using (FileStream fs = File.Create(dst)) enc.Save(fs);
            return dst;
        }
        catch { return path; }
    }

    // ---------------------------------------------------------------- built-in theme -> separate layers
    // bg, card, text, dim, cpu, gpu, ram, net - the same palettes as themes[] in device/pcmon.c
    static readonly string[][] ThemePal = {
        new string[] { "202320", "2A2F2B", "E8E6DD", "858B87", "C3D2A5", "A9BD86", "CDD8B8", "858B87" },
        new string[] { "0B0F14", "161C25", "E8EEF4", "8794A3", "4CC2FF", "7BE05C", "C79BF2", "FFB454" },
        new string[] { "12071F", "1F0F33", "F6E9FF", "A58BC4", "00E5FF", "FF4FD8", "B388FF", "FFD166" },
        new string[] { "0A0700", "171003", "FFC24A", "9A7426", "FFB000", "FFD27A", "FF8C1A", "FFE0A3" },
        new string[] { "020A04", "07160B", "B9FFC9", "4F9E63", "39FF7A", "9DFF5C", "2EE6A6", "D4FF8A" },
        new string[] { "0F0608", "1C0D11", "FFE9EC", "B08A91", "FF4D5E", "FF9F43", "FF6FA3", "FFD166" },
        new string[] { "E9EEF3", "FFFFFF", "0F1B2A", "62748A", "0A84FF", "16A34A", "7C3AED", "D97706" },
        new string[] { "000000", "0E0E0E", "FFFFFF", "8C8C8C", "FFFFFF", "D9D9D9", "BFBFBF", "A6A6A6" },
        new string[] { "020A02", "061206", "4AFF6A", "2A914A", "4AFF6A", "7DFF8C", "39FFBA", "AAFF66" },
    };

    // Replaces the one-piece dashboard with widgets in the theme's colours. Not pixel-identical to the
    // built-in layout: it is a starting point where every tile is its own layer.
    public void SplitDashboard()
    {
        int th = doc.Theme >= 0 && doc.Theme < ThemePal.Length ? doc.Theme : 0;
        string[] p = ThemePal[th];
        bool backed = doc.Layers.Exists(delegate(SceneLayer q) { return q.Type == "wallpaper" || q.Type == "anim"; });
        List<SceneLayer> add = new List<SceneLayer>();
        Func<string, string, int, int, int, int, string, SceneLayer> tile = delegate(string kind, string sensor, int x, int y, int w, int h, string accent)
        {
            SceneLayer l = Tw(kind, sensor, x, y, w, h);
            l.Fg = p[2]; l.Accent = accent; l.BgColor = p[1]; l.BorderW = 0; l.Radius = 18; l.FontSize = 2;
            l.Surface = backed ? "glass" : "solid"; l.BgAlpha = backed ? Math.Max(60, doc.DashAlpha) : 255; l.Blur = backed ? 1 : 0;
            l.TextShadow = backed ? Math.Max(1, doc.TextShadow) : 0;
            add.Add(l); return l;
        };
        string host; if (!doc.Labels.TryGetValue("HOST", out host) || host.Length == 0) host = "BRICK STUDIO";
        SceneLayer title = Tw("text", "", 20, 8, 480, 48); title.Text = host; title.Name = "Title"; title.FontSize = 1; title.Fg = p[2]; title.TextShadow = backed ? 2 : 0; add.Add(title);
        SceneLayer clk = Tw("clock", "", 724, 8, 284, 48); clk.FontSize = 1; clk.Align = 2; clk.Fg = p[2]; clk.TextShadow = backed ? 2 : 0; add.Add(clk);
        tile("value", "cpu", 16, 64, 236, 170, p[4]); tile("value", "cput", 268, 64, 236, 170, p[4]);
        tile("value", "gpu", 520, 64, 236, 170, p[5]); tile("value", "gput", 772, 64, 236, 170, p[5]);
        tile("spark", "cpu", 16, 250, 488, 150, p[4]); tile("spark", "gpu", 520, 250, 488, 150, p[5]);
        tile("bar", "ram", 16, 416, 488, 110, p[6]);
        tile("value", "cpuf", 16, 542, 236, 170, p[4]); tile("value", "pump", 268, 542, 236, 170, p[7]).FontSize = 1;
        tile("value", "gpuw", 520, 416, 236, 150, p[5]); tile("value", "wtemp", 772, 416, 236, 150, p[7]);
        tile("spark", "ram", 520, 582, 488, 130, p[6]);
        foreach (string k in new string[] { "CPU", "GPU", "RAM" })      // renamed titles carry over
        {
            string v; if (!doc.Labels.TryGetValue(k, out v) || v.Length == 0) continue;
            foreach (SceneLayer l in add) if (l.Label == k) l.Label = v;
        }
        int at = doc.Layers.FindLastIndex(delegate(SceneLayer q) { return q.Type == "wallpaper" || q.Type == "anim"; }) + 1;
        doc.Layers.InsertRange(at, add);
        doc.Dashboard = false; if (!backed) doc.Background = p[0];
        stage.Select(null, false); Commit(); RebuildInspector(); ShowLayers(true);
        Toast("The dashboard is now " + add.Count + " separate layers - move, restyle or delete any of them");
    }

    // ---------------------------------------------------------------- copy / paste of layers
    static string clipLayer;
    void CopySel()
    {
        SceneLayer s = stage.Sel; if (s == null || s.Type == "wallpaper" || s.Type == "anim") return;
        clipLayer = new JavaScriptSerializer().Serialize(s);
        clipSeq = GetClipboardSequenceNumber();
        Toast("Copied " + s.Name);
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    static uint clipSeq;                       // what the Windows clipboard held when a layer was last copied
    // Ctrl+V: whichever was copied last - a layer here, or a picture / file / picture link anywhere in Windows
    void PasteAny()
    {
        if (clipLayer != null && GetClipboardSequenceNumber() == clipSeq) { PasteLayer(); return; }
        try
        {
            IDataObject d = Clipboard.GetDataObject();
            if (d != null) { string f = SaveDropped(d); AskDropped(f); return; }
        }
        catch (Exception ex) { if (clipLayer == null) { Toast("Nothing to paste here: " + ex.Message); return; } }
        PasteLayer();
    }
    void PasteLayer()
    {
        if (clipLayer == null) return;
        SceneLayer c = new JavaScriptSerializer().Deserialize<SceneLayer>(clipLayer);
        c.Id = Guid.NewGuid().ToString("N").Substring(0, 8);
        bool same = doc.Layers.Exists(delegate(SceneLayer q) { return q.X == c.X && q.Y == c.Y && q.W == c.W && q.H == c.H; });
        if (same) { c.X = Math.Min(SceneOps.CW - 40, c.X + 24); c.Y = Math.Min(SceneOps.CH - 40, c.Y + 24); }
        if (c.Type == "image" && !File.Exists(Path.Combine(sceneDir, c.Asset)))       // pasted into another scene: rebuild its file here
        {
            if (!File.Exists(c.Source)) { Toast("The picture this layer came from is no longer on disk"); return; }
            try { RasterImage(c); } catch (Exception e) { Toast("Could not paste: " + e.Message); return; }
        }
        doc.Layers.Add(c);
        stage.Select(c, false); Commit(); RebuildInspector();
        Toast("Pasted " + c.Name);
    }
}
