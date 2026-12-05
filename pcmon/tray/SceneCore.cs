// Brick Studio: the visual scene editor (Wallpaper-Engine / Rainmeter / SensorPanel style) for the Brick.
//
// A scene is a versioned declarative document (scene.json): canvas, ordered layers (wallpaper, animated
// background, images/logos, freeform telemetry widgets bound to sensor ids) with position, size,
// appearance and compositing. Nothing in a scene is executable.
//
// The preview is NOT re-drawn with GDI: it is rendered by scenehost.exe, the production Brick renderer
// built for the PC, from the very same compiled scene.txt that is pushed to the device.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

// ------------------------------------------------------------------ document
public class SceneLayer
{
    public string Id = Guid.NewGuid().ToString("N").Substring(0, 8);
    public string Type = "widget";          // wallpaper | anim | image | widget
    public string Name = "Layer";
    public int X, Y, W = 300, H = 170;
    public bool Visible = true, Locked;
    public int Opacity = 255, Scrim;
    public string Asset = "", Source = "";  // device file name; original file it was made from
    public string Kind = "value";           // value | bar | spark | text | clock | gauge
    public int Glow;                        // image: glow 0..3 in the picture's own colour
    public int BorderW, Shadow, Blur;       // border px (0 = none), drop shadow 0..3, real backdrop blur 0..3
    public string BorderColor = "FFFFFF";
    public double Min, Max = 100;           // range for bar / gauge
    public bool Ease = true;                // numbers roll to the new value instead of jumping
    public string Sensor = "", Label = "", Unit = "", Text = "";
    public int Decimals, FontSize = 2, Align;
    public string Surface = "glass";        // none | glass | frost | solid | outline
    public string Fg = "E8E6DD", Accent = "C3D2A5", BgColor = "000000";
    public int BgAlpha = 120, Radius = 16;
    public int TextShadow;                  // widget: drop shadow under its text, 0..3 px
    public string Fit = "fill";             // wallpaper: fill (no bars, cropped) | fit (whole picture)
    public int Zoom = 100, PanX, PanY;      // wallpaper: extra zoom in percent, pan -100..100 across the cropped part
    public string Scale = "fit";            // image: fit (whole picture, proportions kept) | crop (fills its box, edges cut off) | stretch
    public bool KeyBg;                      // image: make its flat background colour (taken from the top-left pixel) transparent
    public string Tint = "";                // image: recolour to this one colour (alpha kept), "" = original colours
    public string Fx = "none";              // image effect: none | glitch | pulse | blink | float
    public int FxEvery = 3000, FxLasts = 600;   // it plays for FxLasts ms at the start of every FxEvery ms
}

// one screen of a theme: its own ordered layers; the Brick shows one screen at a time
public class SceneScreen
{
    public string Name = "Screen";
    public int Duration;                    // seconds on screen while rotating; 0 = the theme's interval
    public bool Enabled = true;
    public bool Free;                       // blocks stay where the user put them (no automatic arrangement)
    public List<SceneLayer> Layers = new List<SceneLayer>();
}

public class SceneDoc
{
    public List<SceneScreen> Screens = new List<SceneScreen>();
    public int Cur;                         // screen being edited
    public int Rotate, Resume = 30;         // auto-rotate every Rotate seconds (0 = off); wait Resume seconds after a key press
    public string Transition = "depth";     // how one screen gives way to the next (TransitionIds)
    public int TransitionMs = 450;          // and for how long, 200..1200 ms
    public static readonly string[] TransitionIds = { "depth", "slide", "fade", "zoom", "sweep", "blinds", "glitch", "mix" };
    public static readonly string[] TransitionNames = { "Depth", "Slide", "Fade", "Zoom", "Sweep", "Panels", "Glitch", "Mix - another one each time" };
    static readonly int[] TransitionCodes = { 1, 0, 2, 3, 4, 5, 6, 9 };       // TR_* in device/scene.inc
    public string Accent = "";              // "" = the theme's own accent colour
    public bool ThemeBg;                    // background colour follows the theme (so A on the Brick recolours the whole screen)
    public bool SharedBackdrop;             // on: one wallpaper for every screen (the others follow the screen being edited); off: each screen has its own
    public string Template = "";            // factory template this scene was made from ("" = none), for Restore

    public SceneDoc() { Screens.Add(new SceneScreen { Name = "Screen 1" }); Layers = Screens[0].Layers; }
    public void SelectScreen(int i) { if (Screens.Count == 0) Screens.Add(new SceneScreen { Name = "Screen 1" }); Cur = Math.Max(0, Math.Min(Screens.Count - 1, i)); Layers = Screens[Cur].Layers; }
    public IEnumerable<SceneLayer> AllLayers() { foreach (SceneScreen s in Screens) foreach (SceneLayer l in s.Layers) yield return l; }
    List<SceneScreen> Shown() { List<SceneScreen> on = Screens.FindAll(delegate(SceneScreen s) { return s.Enabled; }); if (on.Count == 0) on.Add(Screens[Cur]); return on; }
    // index of the edited screen among the screens the Brick will show (-1: it is switched off)
    public int ShownIndex() { return Shown().IndexOf(Screens[Cur]); }

    public int Version = 1;
    public string Name = "Untitled";
    public int Width = 1024, Height = 768;
    public string Background = "14181C";
    public bool Vignette, Scanlines;
    public bool Dashboard;            // draw the Brick's built-in theme dashboard over the backdrop
    public int DashAlpha = 150;       // opacity of the theme's cards, 0..255
    public int TextShadow;            // drop shadow under the dashboard's text, 0..3 px
    public int Theme = -1;            // built-in theme the dashboard starts in (-1 = whatever the Brick shows)
    public Dictionary<string, string> Labels = new Dictionary<string, string>();   // renamed dashboard titles, e.g. CPU -> PROCESSOR
    public static readonly string[] ThemeNames = { "PLAN K", "Midnight", "Synthwave", "Amber", "Matrix", "Crimson", "Arctic", "Mono", "CRT" };
    public static readonly string[] LabelKeys = { "HOST", "CPU", "GPU", "RAM", "DRIVES", "PUMP", "COOLANT", "FANS", "CLAUDE" };
    public List<SceneLayer> Layers;         // the layers of the screen being edited (not stored: see ToJson)

    static string Enc(string s)
    {
        StringBuilder b = new StringBuilder();
        foreach (char ch in s ?? "")
        {
            if (ch == ' ') b.Append('_');
            else if (ch == '°') b.Append((char)127);            // degree sign lives at glyph 127 in the device font
            else if (ch > 32 && ch < 127 && ch != '=' && ch != '_') b.Append(ch);
            else if (ch == '_') b.Append('-');
        }
        return b.ToString();
    }

    // the device document: one line per visible layer, bottom to top
    public string Compile()
    {
        StringBuilder b = new StringBuilder();
        System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
        b.Append("pcscene1 bg=" + Background + (Vignette ? " vig=1" : "") + (Scanlines ? " scan=1" : "") + (Dashboard ? " dash=1 da=" + Math.Max(0, Math.Min(255, DashAlpha)) + (Theme >= 0 ? " th=" + Theme : "") + (TextShadow > 0 ? " ts=" + TextShadow : "") : "") +
                 (ThemeBg ? " tbg=1" : "") + (Theme >= 0 && !Dashboard ? " th=" + Theme : "") + (Accent != null && Accent.Length == 6 ? " ac=" + Accent : "") +
                 (Shown().Count > 1 && Rotate > 0 ? " rot=" + Rotate + " rs=" + Math.Max(0, Resume) : "") +
                 (Shown().Count > 1 ? " tr=" + TransitionCodes[Math.Max(0, Array.IndexOf(TransitionIds, Transition))] + " trd=" + Math.Max(200, Math.Min(1200, TransitionMs)) : "") + "\n");
        if (Dashboard && Labels != null)
            foreach (string k in LabelKeys)
            {
                string v; if (!Labels.TryGetValue(k, out v) || v == null) continue;
                v = Enc(v.Trim()); if (v.Length > 12) v = v.Substring(0, 12);
                if (v.Length > 0 && v != k) b.Append("N " + k + "=" + v + "\n");
            }
        List<SceneScreen> shown = Shown();
        foreach (SceneScreen sc in shown)
        foreach (SceneLayer l in Seq(sc, shown.Count > 1, b))
        {
            if (!l.Visible) continue;
            if (l.Type == "wallpaper") b.Append("L t=wall f=" + l.Asset + " scrim=" + l.Scrim + " op=" + l.Opacity + "\n");
            else if (l.Type == "anim") b.Append("L t=anim f=" + l.Asset + " x=" + l.X + " y=" + l.Y + " op=" + l.Opacity + " scrim=" + l.Scrim + "\n");
            else if (l.Type == "image") b.Append("L t=img f=" + l.Asset + " x=" + l.X + " y=" + l.Y + " op=" + l.Opacity + (l.Fx != null && l.Fx != "none" ? " fx=" + l.Fx + " fp=" + Math.Max(200, l.FxEvery) + " fd=" + Math.Max(50, Math.Min(l.FxLasts, l.FxEvery)) : "") + (l.Shadow > 0 ? " sh=" + Math.Min(3, l.Shadow) : "") + (l.Glow > 0 ? " gl=" + Math.Min(3, l.Glow) : "") + "\n");
            else
            {
                b.Append("L t=wid k=" + l.Kind + " x=" + l.X + " y=" + l.Y + " w=" + l.W + " h=" + l.H + " sf=" + l.Surface +
                         " fg=" + l.Fg + " ac=" + l.Accent + " bgc=" + l.BgColor + " bga=" + l.BgAlpha + " rad=" + l.Radius +
                         " fs=" + l.FontSize + " dec=" + l.Decimals + " al=" + l.Align);
                if (l.BorderW > 0) b.Append(" bw=" + l.BorderW + " bc=" + l.BorderColor);
                if (l.Shadow > 0) b.Append(" sh=" + l.Shadow);
                if (l.Blur > 0) b.Append(" bl=" + l.Blur);
                if (l.TextShadow > 0) b.Append(" tsh=" + l.TextShadow);
                if (!l.Ease) b.Append(" ez=0");
                if (l.Kind == "bar" || l.Kind == "gauge") b.Append(" mn=" + l.Min.ToString("0.##", inv) + " mx=" + l.Max.ToString("0.##", inv));
                if (l.Sensor.Length > 0) b.Append(" s=" + Enc(l.Sensor));
                if (l.Label.Length > 0) b.Append(" lbl=" + Enc(l.Label));
                if (l.Unit.Length > 0) b.Append(" unit=" + Enc(l.Unit));
                if (l.Text.Length > 0) b.Append(" txt=" + Enc(l.Text));
                b.Append("\n");
            }
        }
        return b.ToString();
    }

    // emits the screen marker, then hands back the screen's layers
    static List<SceneLayer> Seq(SceneScreen sc, bool marker, StringBuilder b)
    {
        if (marker) b.Append("S name=" + Enc(sc.Name) + (sc.Duration > 0 ? " dur=" + sc.Duration : "") + "\n");
        return sc.Layers;
    }

    public string ToJson()
    {
        List<SceneLayer> keep = Layers; Layers = null;          // the layers live in Screens; do not write them twice
        try { return new JavaScriptSerializer().Serialize(this); } finally { Layers = keep; }
    }
    public static SceneDoc FromJson(string s)
    {
        SceneDoc d = new JavaScriptSerializer().Deserialize<SceneDoc>(s);
        if (d == null) throw new InvalidDataException("not a scene document");
        if (d.Screens == null) d.Screens = new List<SceneScreen>();
        d.Screens.RemoveAll(delegate(SceneScreen q) { return q == null; });
        // documents from before screens existed keep their layers at the top level
        bool legacy = d.Layers != null && (d.Screens.Count == 0 || (d.Screens.Count == 1 && d.Screens[0].Layers != null && d.Screens[0].Layers.Count == 0 && d.Layers.Count > 0));
        if (legacy) { d.Screens.Clear(); d.Screens.Add(new SceneScreen { Name = "Screen 1", Layers = d.Layers }); }
        if (d.Screens.Count == 0) d.Screens.Add(new SceneScreen { Name = "Screen 1" });
        if (d.Screens.Count > 8) d.Screens.RemoveRange(8, d.Screens.Count - 8);
        foreach (SceneScreen q in d.Screens) { if (q.Layers == null) q.Layers = new List<SceneLayer>(); if (q.Layers.Count > 40) q.Layers.RemoveRange(40, q.Layers.Count - 40); if (q.Name == null) q.Name = "Screen"; }
        d.SelectScreen(d.Cur);
        if (d.Labels == null) d.Labels = new Dictionary<string, string>();
        foreach (SceneLayer l in d.AllLayers()) { if (l.Fx == null) l.Fx = "none"; if (l.Scale != "crop" && l.Scale != "stretch") l.Scale = "fit"; }
        if (d.Accent == null) d.Accent = "";
        if (d.Template == null) d.Template = "";
        if (Array.IndexOf(TransitionIds, d.Transition) < 0) d.Transition = "depth";
        d.TransitionMs = Math.Max(200, Math.Min(1200, d.TransitionMs));
        // classic dashboards saved before screens existed showed only their first page in the editor
        if (d.Dashboard && d.Screens.Count == 1)
        {
            if (d.Screens[0].Name == "Screen 1") d.Screens[0].Name = "System";
            SceneScreen two = new SceneScreen { Name = "Cooling and AI" };
            JavaScriptSerializer js = new JavaScriptSerializer();
            foreach (SceneLayer l in d.Screens[0].Layers)
                if (l.Type == "wallpaper" || l.Type == "anim") { SceneLayer c = js.Deserialize<SceneLayer>(js.Serialize(l)); c.Id = Guid.NewGuid().ToString("N").Substring(0, 8); two.Layers.Add(c); }
            d.Screens.Add(two); d.SelectScreen(0);
        }
        return d;
    }
}

// ------------------------------------------------------------------ asset conversion (PC side, no decoder on the Brick)
static partial class AssetConv
{
    const int CW = 1024, CH = 768;
    static readonly int[] Bayer = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };
    static int C(int v) { return v < 0 ? 0 : (v > 255 ? 255 : v); }

    static Image Open(string path)
    {
        FileInfo fi = new FileInfo(path);
        if (!fi.Exists) throw new FileNotFoundException(path);
        if (fi.Length > 96L * 1024 * 1024) throw new InvalidDataException("The file is too large (over 96 MB).");
        Image img = Image.FromFile(path);
        if (img.Width > 12000 || img.Height > 12000 || img.Width < 1 || img.Height < 1) { img.Dispose(); throw new InvalidDataException("The picture size is not supported."); }
        return img;
    }

    static byte[] Bits(Bitmap b, out int stride)
    {
        BitmapData d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        byte[] by = new byte[d.Stride * b.Height];
        Marshal.Copy(d.Scan0, by, 0, by.Length);
        stride = d.Stride;
        b.UnlockBits(d);
        return by;
    }

    static void Write565(BinaryWriter w, Bitmap b)
    {
        int st; byte[] s = Bits(b, out st);
        Write565(w, s, st, b.Width, b.Height);
    }

    // BGRA bytes -> RGB565 with ordered dither
    public static void Write565(BinaryWriter w, byte[] s, int st, int width, int height)
    {
        byte[] o = new byte[width * height * 2]; int oi = 0;
        for (int y = 0; y < height; y++)
        {
            int row = y * st;
            for (int x = 0; x < width; x++)
            {
                int i = row + x * 4, t = Bayer[(y & 3) * 4 + (x & 3)] - 8;       // ordered dither against banding
                int bl = C(s[i] + (t >> 1)), g = C(s[i + 1] + (t >> 2)), r = C(s[i + 2] + (t >> 1));
                int v = ((r >> 3) << 11) | ((g >> 2) << 5) | (bl >> 3);
                o[oi++] = (byte)(v & 255); o[oi++] = (byte)(v >> 8);
            }
        }
        w.Write(o);
    }

    static void Write8888(BinaryWriter w, Bitmap b)
    {
        int st; byte[] s = Bits(b, out st);
        byte[] o = new byte[b.Width * b.Height * 4];
        for (int y = 0; y < b.Height; y++) Buffer.BlockCopy(s, y * st, o, y * b.Width * 4, b.Width * 4);   // BGRA == 0xAARRGGBB LE
        w.Write(o);
    }

    static Bitmap Cover(Image src, int w, int h)
    {
        Bitmap c = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(c))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            double sc = Math.Max((double)w / src.Width, (double)h / src.Height);
            int dw = (int)Math.Ceiling(src.Width * sc), dh = (int)Math.Ceiling(src.Height * sc);
            g.DrawImage(src, (w - dw) / 2, (h - dh) / 2, dw, dh);
        }
        return c;
    }

    // content-stable asset name: the same source converted the same way gets the same file name, so the
    // Brick's cache is reused across scenes instead of pushing megabytes again
    public static string StableId(string path, string variant)
    {
        using (System.Security.Cryptography.SHA1 sha = System.Security.Cryptography.SHA1.Create())
        using (FileStream fs = File.OpenRead(path))
        {
            byte[] h = sha.ComputeHash(fs);
            byte[] v = sha.ComputeHash(Encoding.UTF8.GetBytes(BitConverter.ToString(h) + "|" + variant));
            return BitConverter.ToString(v, 0, 5).Replace("-", "").ToLowerInvariant();
        }
    }

    public static bool IsVideo(string path)
    {
        string e = Path.GetExtension(path).ToLowerInvariant();
        return e == ".mp4" || e == ".m4v" || e == ".mov" || e == ".wmv" || e == ".avi" || e == ".webm" || e == ".mkv";
    }

    public static bool IsAnimated(string path)
    {
        if (IsVideo(path)) return true;
        try { using (Image i = Open(path)) return i.FrameDimensionsList.Length > 0 && i.GetFrameCount(new FrameDimension(i.FrameDimensionsList[0])) > 1; }
        catch { return false; }
    }

    // full-screen picture placed by the user: fill (cover) or fit (whole picture), extra zoom, pan
    static Bitmap Place(Image src, bool fit, int zoom, int panX, int panY)
    {
        Bitmap c = new Bitmap(CW, CH, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(c))
        {
            g.Clear(Color.Black);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            double sx = (double)CW / src.Width, sy = (double)CH / src.Height;
            double sc = (fit ? Math.Min(sx, sy) : Math.Max(sx, sy)) * Math.Max(100, Math.Min(400, zoom)) / 100.0;
            int dw = (int)Math.Ceiling(src.Width * sc), dh = (int)Math.Ceiling(src.Height * sc);
            double x = (CW - dw) / 2.0 - Math.Max(-100, Math.Min(100, panX)) / 100.0 * Math.Abs(dw - CW) / 2.0;
            double y = (CH - dh) / 2.0 - Math.Max(-100, Math.Min(100, panY)) / 100.0 * Math.Abs(dh - CH) / 2.0;
            g.DrawImage(src, (int)Math.Round(x), (int)Math.Round(y), dw, dh);
        }
        return c;
    }
    public static void Wallpaper(string src, string dst, bool fit, int zoom, int panX, int panY)
    {
        using (Image img = Open(src))
        using (Bitmap c = Place(img, fit, zoom, panX, panY))
        using (BinaryWriter w = new BinaryWriter(File.Create(dst)))
        {
            w.Write(Encoding.ASCII.GetBytes("PBI1")); w.Write((ushort)CW); w.Write((ushort)CH);
            Write565(w, c);
        }
    }

    // makes the flat background of a PBA1 image transparent: the colour of its top-left pixel, with a soft edge
    public static void KeyBackground(string pba)
    {
        byte[] b = File.ReadAllBytes(pba);
        if (b.Length < 12 || b[11] < 200) return;                 // the corner is already transparent
        int kb = b[8], kg = b[9], kr = b[10];
        for (int i = 8; i + 3 < b.Length; i += 4)
        {
            int d = Math.Max(Math.Abs(b[i] - kb), Math.Max(Math.Abs(b[i + 1] - kg), Math.Abs(b[i + 2] - kr)));
            if (d < 36) b[i + 3] = 0; else if (d < 96) b[i + 3] = (byte)(b[i + 3] * (d - 36) / 60);
        }
        File.WriteAllBytes(pba, b);
    }

    // recolours a PBA1 image to one colour, keeping its transparency (logo matched to a theme)
    public static void Tint(string pba, string hex)
    {
        byte[] b = File.ReadAllBytes(pba);
        byte r = Convert.ToByte(hex.Substring(0, 2), 16), g = Convert.ToByte(hex.Substring(2, 2), 16), bl = Convert.ToByte(hex.Substring(4, 2), 16);
        for (int i = 8; i + 3 < b.Length; i += 4) { b[i] = bl; b[i + 1] = g; b[i + 2] = r; }
        File.WriteAllBytes(pba, b);
    }

    // opaque full-screen wallpaper -> PBI1 (RGB565 + dither)
    public static void Wallpaper(string src, string dst)
    {
        using (Image img = Open(src))
        using (Bitmap c = Cover(img, CW, CH))
        using (BinaryWriter w = new BinaryWriter(File.Create(dst)))
        {
            w.Write(Encoding.ASCII.GetBytes("PBI1")); w.Write((ushort)CW); w.Write((ushort)CH);
            Write565(w, c);
        }
    }

    // transparent image / logo -> PBA1 (alpha kept). tw/th <= 0: natural size, limited to the canvas.
    public static void Picture(string src, string dst, int tw, int th, out int ow, out int oh) { Picture(src, dst, tw, th, "fit", out ow, out oh); }

    // mode says what happens when the box tw x th does not have the picture's proportions:
    //   fit     the whole picture, never squeezed: the result is the largest size that fits inside the box
    //   crop    the picture fills the box and what does not fit is cut off at the edges
    //   stretch the picture is squeezed to the box (only when asked for)
    public static void Picture(string src, string dst, int tw, int th, string mode, out int ow, out int oh)
    {
        using (Image img = Open(src))
        {
            if (tw <= 0 || th <= 0)
            {
                double sc = Math.Min(1.0, Math.Min((double)CW / img.Width, (double)CH / img.Height));
                tw = Math.Max(1, (int)(img.Width * sc)); th = Math.Max(1, (int)(img.Height * sc));
            }
            tw = Math.Min(CW, Math.Max(8, tw)); th = Math.Min(CH, Math.Max(8, th));
            if (mode != "crop" && mode != "stretch")
            {
                // a box within a pixel of the picture's proportions is kept as it is (rounding while dragging)
                int eh = (int)Math.Round((double)tw * img.Height / img.Width), ew = (int)Math.Round((double)th * img.Width / img.Height);
                if (Math.Abs(eh - th) > 1 && Math.Abs(ew - tw) > 1)
                {
                    double sc = Math.Min((double)tw / img.Width, (double)th / img.Height);
                    tw = Math.Max(8, Math.Min(tw, (int)Math.Round(img.Width * sc))); th = Math.Max(8, Math.Min(th, (int)Math.Round(img.Height * sc)));
                }
            }
            using (Bitmap c = new Bitmap(tw, th, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(c))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.Clear(Color.Transparent);
                    if (mode == "crop")
                    {
                        double sc = Math.Max((double)tw / img.Width, (double)th / img.Height);
                        int dw = (int)Math.Ceiling(img.Width * sc), dh = (int)Math.Ceiling(img.Height * sc);
                        g.DrawImage(img, (tw - dw) / 2, (th - dh) / 2, dw, dh);
                    }
                    else g.DrawImage(img, 0, 0, tw, th);
                }
                using (BinaryWriter w = new BinaryWriter(File.Create(dst)))
                {
                    w.Write(Encoding.ASCII.GetBytes("PBA1")); w.Write((ushort)tw); w.Write((ushort)th);
                    Write8888(w, c);
                }
            }
            ow = tw; oh = th;
        }
    }

    // animated GIF -> PBV1: opaque RGB565 frames with per-frame delay; long clips are stored at half
    // resolution (drawn 2x) so the Brick streams ~0.4 MB per frame instead of 1.5 MB.
    public static int AnimatedWallpaper(string src, string dst, Action<int, int> progress)
    {
        using (Image img = Open(src))
        {
            FrameDimension fd = new FrameDimension(img.FrameDimensionsList[0]);
            int n = Math.Min(240, img.GetFrameCount(fd));
            int[] delays = new int[n];
            try { byte[] pv = img.GetPropertyItem(0x5100).Value; for (int i = 0; i < n && i * 4 + 3 < pv.Length; i++) delays[i] = BitConverter.ToInt32(pv, i * 4) * 10; } catch { }
            int scale = n > 12 ? 2 : 1, w = CW / scale, h = CH / scale;
            using (BinaryWriter bw = new BinaryWriter(File.Create(dst)))
            {
                bw.Write(Encoding.ASCII.GetBytes("PBV1")); bw.Write((ushort)w); bw.Write((ushort)h); bw.Write((ushort)n); bw.Write((ushort)0); bw.Write((ushort)scale);
                for (int i = 0; i < n; i++)
                {
                    img.SelectActiveFrame(fd, i);
                    using (Bitmap c = Cover(img, w, h))
                    {
                        bw.Write((ushort)Math.Min(65535, delays[i] > 0 ? delays[i] : 80));
                        Write565(bw, c);
                    }
                    if (progress != null) progress(i + 1, n);
                }
            }
            return n;
        }
    }
}
