// Video loops (MP4 and friends) -> PBV1 frames for the Brick. Decoding is done by Windows itself
// (Media Foundation through WPF's MediaPlayer); nothing is downloaded or executed.
using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

static partial class AssetConv
{
    // Samples the first maxSec seconds at fps frames per second, centre-cropped to 4:3 at half
    // resolution (drawn 2x on the Brick). Must run on a thread with a dispatcher (the UI thread).
    public static int VideoWallpaper(string src, string dst, int fps, double maxSec, Action<int, int> progress)
    {
        MediaPlayer mp = new MediaPlayer(); mp.ScrubbingEnabled = true; mp.IsMuted = true;
        bool opened = false, failed = false; string err = "";
        mp.MediaOpened += delegate { opened = true; };
        mp.MediaFailed += delegate(object s, ExceptionEventArgs e) { failed = true; err = e.ErrorException == null ? "" : e.ErrorException.Message; };
        mp.Open(new Uri(src)); mp.Pause();
        DateTime end = DateTime.Now.AddSeconds(20);
        while (!opened && !failed && DateTime.Now < end) StudioWindow.Pump(40);
        if (!opened) { mp.Close(); throw new InvalidDataException("Windows could not decode this video. " + err); }
        end = DateTime.Now.AddSeconds(2);
        while (!mp.NaturalDuration.HasTimeSpan && DateTime.Now < end) StudioWindow.Pump(40);
        double dur = mp.NaturalDuration.HasTimeSpan ? mp.NaturalDuration.TimeSpan.TotalSeconds : maxSec + 0.1;   // some files do not state a length
        int vw = mp.NaturalVideoWidth, vh = mp.NaturalVideoHeight;
        if (vw < 16 || vh < 16) { mp.Close(); throw new InvalidDataException("This file has no video track Windows can read."); }
        int n = Math.Max(2, Math.Min(240, (int)(Math.Min(dur - 0.1, maxSec) * fps)));
        bool ended = false;
        mp.MediaEnded += delegate { ended = true; };
        const int w = 512, h = 384;
        double sc = Math.Max((double)w / vw, (double)h / vh), dw = vw * sc, dh = vh * sc;
        Rect r = new Rect((w - dw) / 2, (h - dh) / 2, dw, dh);
        string part = dst + ".part"; int distinct = 0; long prevSum = -1;
        try
        {
            using (BinaryWriter bw = new BinaryWriter(File.Create(part)))
            {
                bw.Write(Encoding.ASCII.GetBytes("PBV1")); bw.Write((ushort)w); bw.Write((ushort)h); bw.Write((ushort)n); bw.Write((ushort)0); bw.Write((ushort)2);
                byte[] px = new byte[w * h * 4];
                // plays the clip once in real time and samples it; this does not depend on seeking,
                // which some MP4 layouts do not support
                mp.Position = TimeSpan.Zero; mp.Play();
                int written = 0;
                for (int i = 0; i < n; i++)
                {
                    double target = i / (double)fps;
                    DateTime limit = DateTime.Now.AddSeconds(4);
                    while (mp.Position.TotalSeconds < target && !ended && DateTime.Now < limit) StudioWindow.Pump(4);
                    if (ended && i > 1) break;
                    long sum = 0;
                    for (int attempt = 0; attempt < 40; attempt++)
                    {
                        DrawingVisual dv = new DrawingVisual();
                        using (DrawingContext dc = dv.RenderOpen()) { dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, w, h)); dc.DrawVideo(mp, r); }
                        RenderTargetBitmap rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                        rtb.Render(dv); rtb.CopyPixels(px, w * 4, 0);
                        sum = 0; for (int k = 0; k < px.Length; k += 997) sum += px[k] * (k % 251 + 1);
                        if (sum != 0 || i > 0) break;                   // the very first frame can take a moment to decode
                        StudioWindow.Pump(50);
                    }
                    written++;
                    if (sum != prevSum) distinct++;
                    prevSum = sum;
                    bw.Write((ushort)(1000 / fps));
                    Write565(bw, px, w * 4, w, h);
                    if (progress != null) progress(i + 1, n);
                }
                bw.Flush(); bw.BaseStream.Seek(8, SeekOrigin.Begin); bw.Write((ushort)written);   // the clip may have ended early
            }
            mp.Close();
            if (distinct < 2) throw new InvalidDataException("Could not read moving frames from this video.");
            if (File.Exists(dst)) File.Delete(dst);
            File.Move(part, dst);
            return distinct;
        }
        finally { try { mp.Close(); } catch { } if (File.Exists(part)) try { File.Delete(part); } catch { } }
    }
}
