// Brick Studio: drop a picture straight from a web browser (or Explorer) onto the window.
// The dropped data is treated as data only: it must be a picture / GIF / video by its first bytes,
// is size-limited, and is never executed.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media.Imaging;

partial class StudioWindow
{
    const long DropMax = 64L * 1024 * 1024;
    static string DropDir { get { string d = Path.Combine(SceneOps.LibraryRoot, "dropped"); Directory.CreateDirectory(d); return d; } }

    // which kind of file the bytes are, by signature (never by the name the web page gave it)
    static string Sniff(byte[] b, int n)
    {
        if (n >= 8 && b[0] == 0x89 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G') return ".png";
        if (n >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return ".jpg";
        if (n >= 6 && b[0] == 'G' && b[1] == 'I' && b[2] == 'F' && b[3] == '8') return ".gif";
        if (n >= 2 && b[0] == 'B' && b[1] == 'M') return ".bmp";
        if (n >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F')
        {
            string riff = Encoding.ASCII.GetString(b, 8, 4);
            if (riff == "WEBP") return ".webp";
            if (riff == "AVI ") return ".avi";
        }
        if (n >= 12 && b[4] == 'f' && b[5] == 't' && b[6] == 'y' && b[7] == 'p')
        {
            string brand = Encoding.ASCII.GetString(b, 8, 4);
            if (brand == "avif" || brand == "avis") return ".avif";
            if (brand == "heic" || brand == "heix" || brand == "hevc" || brand == "mif1" || brand == "msf1") return ".heic";
            if (brand == "qt  ") return ".mov";
            return ".mp4";
        }
        if (n >= 4 && b[0] == 0x1A && b[1] == 0x45 && b[2] == 0xDF && b[3] == 0xA3) return ".webm";      // also Matroska; the name decides below
        if (n >= 4 && b[0] == 0x30 && b[1] == 0x26 && b[2] == 0xB2 && b[3] == 0x75) return ".wmv";
        if (n >= 4 && ((b[0] == 'I' && b[1] == 'I' && b[2] == 42 && b[3] == 0) || (b[0] == 'M' && b[1] == 'M' && b[2] == 0 && b[3] == 42))) return ".tif";
        if (n >= 4 && b[0] == 'I' && b[1] == 'I' && b[2] == 0xBC) return ".jxr";
        if (n >= 4 && b[0] == 0 && b[1] == 0 && b[2] == 1 && b[3] == 0) return ".ico";
        if (n >= 4 && b[0] == 'D' && b[1] == 'D' && b[2] == 'S' && b[3] == ' ') return ".dds";
        return null;
    }

    // Pictures Windows' classic decoder cannot read (WebP, AVIF, HEIC, JPEG XR, DDS) are converted to PNG once,
    // through the codecs Windows itself has. Everything else is returned as it is.
    public static string Normalise(string file)
    {
        string ext = Path.GetExtension(file).ToLowerInvariant();
        if (ext != ".webp" && ext != ".avif" && ext != ".heic" && ext != ".heif" && ext != ".jxr" && ext != ".wdp" && ext != ".dds") return file;
        string dst = Path.Combine(DropDir, SceneOps.Safe(Path.GetFileNameWithoutExtension(file)) + "-" + AssetConv.StableId(file, "png") + ".png");
        if (File.Exists(dst)) return dst;
        try
        {
            BitmapDecoder dec = BitmapDecoder.Create(new Uri(file), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            PngBitmapEncoder enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(dec.Frames[0]));
            using (FileStream fs = File.Create(dst)) enc.Save(fs);
            return dst;
        }
        catch (Exception)
        {
            try { if (File.Exists(dst)) File.Delete(dst); } catch { }
            string what = ext == ".webp" ? "WebP" : ext == ".avif" ? "AVIF" : ext == ".heic" || ext == ".heif" ? "HEIC" : ext.TrimStart('.').ToUpperInvariant();
            string store = ext == ".webp" ? "\"WebP Image Extensions\"" : ext == ".avif" ? "\"AV1 Video Extension\"" : ext == ".heic" || ext == ".heif" ? "\"HEIF Image Extensions\"" : null;
            throw new InvalidDataException("Windows on this PC cannot open " + what + " pictures" + (store != null ? " - install " + store + " from the Microsoft Store, or save the picture as PNG" : " - save it as PNG first") + ".");
        }
    }
    // an animated WebP has the animation flag in its VP8X header; only its first frame can be used
    public static bool IsAnimatedWebp(string file)
    {
        try { using (FileStream f = File.OpenRead(file)) { byte[] b = new byte[21]; return f.Read(b, 0, 21) == 21 && b[12] == 'V' && b[13] == 'P' && b[14] == '8' && b[15] == 'X' && (b[20] & 2) != 0; } }
        catch { return false; }
    }
    static string SaveStream(Stream s, string nameHint)
    {
        byte[] head = new byte[32]; int n = 0, r;
        while (n < head.Length && (r = s.Read(head, n, head.Length - n)) > 0) n += r;
        string ext = Sniff(head, n);
        if (ext == null)
        {
            string txt = Encoding.ASCII.GetString(head, 0, n).TrimStart((char)0xFEFF, '?', ' ', '\r', '\n', '\t').ToLowerInvariant();
            if (txt.StartsWith("<svg") || txt.StartsWith("<?xml")) throw new InvalidDataException("SVG drawings are not supported - export it as PNG first.");
            throw new InvalidDataException("That is not a picture, GIF or video.");
        }
        string hinted = Path.GetExtension(nameHint ?? "").ToLowerInvariant();
        if (ext == ".webm" && hinted == ".mkv") ext = ".mkv";
        if (ext == ".mp4" && hinted == ".m4v") ext = ".m4v";
        string stem = SceneOps.Safe(Path.GetFileNameWithoutExtension(nameHint ?? ""));
        if (stem.Length == 0 || stem == "Untitled") stem = "dropped";
        if (stem.Length > 40) stem = stem.Substring(0, 40);
        string dst = Path.Combine(DropDir, stem + "-" + DateTime.Now.ToString("HHmmss") + ext), part = dst + ".part";
        long total = n;
        try
        {
            using (FileStream f = File.Create(part))
            {
                f.Write(head, 0, n);
                byte[] buf = new byte[81920];
                while ((r = s.Read(buf, 0, buf.Length)) > 0)
                {
                    total += r; if (total > DropMax) throw new InvalidDataException("That file is larger than 64 MB.");
                    f.Write(buf, 0, r);
                }
            }
            File.Move(part, dst);
        }
        finally { if (File.Exists(part)) try { File.Delete(part); } catch { } }
        return dst;
    }

    static string Download(string url)
    {
        Uri u;
        if (!Uri.TryCreate(url, UriKind.Absolute, out u) || (u.Scheme != "http" && u.Scheme != "https")) throw new InvalidDataException("Only http and https pictures can be fetched.");
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        HttpWebRequest q = (HttpWebRequest)WebRequest.Create(u);
        q.Timeout = 15000; q.ReadWriteTimeout = 15000; q.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) BrickStudio"; q.Accept = "image/gif,image/png,image/jpeg,image/bmp,video/mp4;q=0.9,image/webp;q=0.5,image/*;q=0.4,video/*;q=0.4";     // sites that negotiate would otherwise send animated WebP, which cannot be played
        q.AllowAutoRedirect = true; q.MaximumAutomaticRedirections = 4;
        using (WebResponse resp = q.GetResponse())
        {
            if (resp.ContentLength > DropMax) throw new InvalidDataException("That file is larger than 64 MB.");
            using (Stream s = resp.GetResponseStream()) return SaveStream(s, Path.GetFileName(u.AbsolutePath));
        }
    }

    // Turns whatever the browser put on the drag into a local file. Order matters: the real file bytes
    // (keeps GIF animation) before a link, and a flattened bitmap only as the last resort.
    public static string SaveDropped(IDataObject d)
    {
        if (d.GetDataPresent(DataFormats.FileDrop))
        {
            string[] files = d.GetData(DataFormats.FileDrop) as string[];
            if (files != null && files.Length > 0 && File.Exists(files[0])) using (FileStream fs = File.OpenRead(files[0])) return SaveStream(fs, files[0]);
        }
        if (d.GetDataPresent("FileContents"))
        {
            string name = null;
            try
            {
                MemoryStream g = d.GetData("FileGroupDescriptorW") as MemoryStream;
                if (g != null) { byte[] gb = g.ToArray(); if (gb.Length >= 76 + 4) { name = Encoding.Unicode.GetString(gb, 76, Math.Min(520, gb.Length - 76)); int z = name.IndexOf('\0'); if (z >= 0) name = name.Substring(0, z); } }
            }
            catch { }
            Stream c = d.GetData("FileContents") as Stream;
            if (c != null) { try { if (c.CanSeek) c.Position = 0; return SaveStream(c, name); } catch (InvalidDataException) { } }
        }
        List<string> urls = new List<string>();
        if (d.GetDataPresent(DataFormats.Html))
        {
            string html = d.GetData(DataFormats.Html) as string ?? "";
            foreach (Match m in Regex.Matches(html, "<img[^>]+src\\s*=\\s*[\"']([^\"']+)[\"']", RegexOptions.IgnoreCase)) urls.Add(WebUtility.HtmlDecode(m.Groups[1].Value));
        }
        foreach (string f in new string[] { "UniformResourceLocatorW", "UniformResourceLocator", DataFormats.UnicodeText, DataFormats.Text })
        {
            if (!d.GetDataPresent(f)) continue;
            object o = d.GetData(f); string s = o as string;
            if (s == null && o is MemoryStream) { byte[] b = ((MemoryStream)o).ToArray(); s = (f.EndsWith("W") ? Encoding.Unicode : Encoding.Default).GetString(b); }
            if (s != null) { int z = s.IndexOf('\0'); if (z >= 0) s = s.Substring(0, z); s = s.Trim(); if (s.Length > 0) urls.Add(s); }
        }
        Exception last = null;
        foreach (string u in urls)
        {
            try
            {
                if (u.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
                {
                    int k = u.IndexOf("base64,", StringComparison.OrdinalIgnoreCase);
                    if (k < 0) continue;
                    using (MemoryStream ms = new MemoryStream(Convert.FromBase64String(u.Substring(k + 7)))) return SaveStream(ms, "dropped");
                }
                if (u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || u.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return Download(u);
            }
            catch (Exception e) { last = e; }
        }
        if (d.GetDataPresent(DataFormats.Bitmap))
        {
            BitmapSource bs = d.GetData(DataFormats.Bitmap) as BitmapSource;
            if (bs != null)
            {
                string dst = Path.Combine(DropDir, "dropped-" + DateTime.Now.ToString("HHmmss") + ".png");
                PngBitmapEncoder enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bs));
                using (FileStream fs = File.Create(dst)) enc.Save(fs);
                return dst;
            }
        }
        if (last != null) throw last;
        throw new InvalidDataException("Nothing in that drop is a picture. Drag the picture itself, not the page.");
    }

    // big pictures, GIFs and videos become the wallpaper; small ones a logo layer
    public SceneLayer UseDropped(string file)
    {
        file = Normalise(file);
        bool asLogo = false;
        if (!AssetConv.IsVideo(file) && Path.GetExtension(file).ToLowerInvariant() != ".gif")
        {
            try
            {
                BitmapDecoder dec = BitmapDecoder.Create(new Uri(file), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                asLogo = Math.Max(dec.Frames[0].PixelWidth, dec.Frames[0].PixelHeight) < 480;
            }
            catch { }
        }
        SceneLayer l = asLogo ? ImportImage(file) : ImportBackdrop(file);
        if (l != null) { ShowLayers(true); Toast(asLogo ? "Added as a logo layer - drag it where you want it" : BackdropToast()); }
        return l;
    }

    // ---- the drop catcher (see DropZone.cs): pictures dropped while running as administrator arrive through its inbox
    double lastInbox;
    void TakeDropped()
    {
        foreach (string f in DropZone.Take())
        {
            try
            {
                if (f.StartsWith("!")) { Toast("Could not use that: " + (f.Length > 220 ? f.Substring(1, 219) : f.Substring(1))); continue; }
                // only what the catcher itself saved, and only if it still is a picture, GIF or video by its bytes
                string full = Path.GetFullPath(f);
                if (!full.StartsWith(Path.GetFullPath(DropDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) continue;
                byte[] head = new byte[32]; int n;
                using (FileStream fs = File.OpenRead(full)) n = fs.Read(head, 0, head.Length);
                if (Sniff(head, n) == null) continue;
                if (dest != "studio") Nav("studio");
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();
                AskDropped(full);
            }
            catch (Exception ex) { Toast("Could not use that: " + ex.Message); }
        }
    }
    // Running as administrator, Windows delivers no drag from a browser or a folder to this window. A helper at
    // normal rights takes the drop on an invisible window laid over this one (DropZone.cs). The self-tests can
    // ask for the helper at normal rights too, and then this window refuses drops itself, as it would elevated.
    static bool CatcherForced { get { return Environment.GetEnvironmentVariable("BRICKSTUDIO_TEST_DROPCATCHER") == "1"; } }
    void StartDropCatcher()
    {
        if (!Startup.IsAdmin() && !CatcherForced) return;
        string err = DropZone.Open(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        if (err != null) Toast(err);
    }

    void HookDrop()
    {
        AllowDrop = !CatcherForced;
        Loaded += delegate { StartDropCatcher(); };
        if (CatcherForced) return;                              // as when elevated: no drag reaches this window
        Func<DragEventArgs, bool> ours = delegate(DragEventArgs e) { return !e.Data.GetDataPresent("pcmon-layer") && !e.Data.GetDataPresent("pcmon-block"); };      // our own drags are not pictures
        PreviewDragOver += delegate(object s, DragEventArgs e)
        {
            if (!ours(e)) return;
            e.Effects = DragDropEffects.Copy; e.Handled = true;
            if (!dropHint) { dropHint = true; Busy("Drop the picture here to use it"); }
        };
        PreviewDragLeave += delegate(object s, DragEventArgs e)
        {
            Point p = e.GetPosition(this);
            if (dropHint && (p.X <= 0 || p.Y <= 0 || p.X >= ActualWidth || p.Y >= ActualHeight)) { dropHint = false; Busy(null); }
        };
        PreviewDrop += delegate(object s, DragEventArgs e)
        {
            if (!ours(e)) return;
            e.Handled = true; dropHint = false;
            try
            {
                Busy("Getting the picture..."); Pump(30);
                string f = SaveDropped(e.Data);
                Busy(null);
                AskDropped(f);
            }
            catch (Exception ex) { Busy(null); LastError = "drop: " + ex.Message; Toast("Could not use that: " + ex.Message); }
        };
    }
    bool dropHint;
}
