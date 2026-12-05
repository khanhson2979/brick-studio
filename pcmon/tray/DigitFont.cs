// The big numbers on the Brick: the built-in font, or a font file the user picked on this PC.
//
// fonts.bin (written by pc/gen-font.ps1) holds seven bitmap fonts; three of them are the big digits.
// Each has a fixed box - line height, baseline, digit height, width of a zero - that the layouts rely on.
// Bake() fills those three boxes from another font file and writes the result to the user's data folder;
// the shipped fonts.bin is never changed. The picked font stays on this PC and on the user's own Brick.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Text;

static class DigitFont
{
    static readonly int[] Slots = { 3, 5, 6 };          // F_XL, F_C, F_N in device/pcmon.c
    const int Pad = 3;                                  // the renderer draws a glyph at x - 3
    const double CapOfAscent = 0.8158;                  // digit height / baseline offset of the box

    public static int Generation;                       // bumped on every change; previews restart their renderer

    public static string StockBin
    {
        get
        {
            foreach (string r in new string[] { "fonts.bin", @"pak\fonts.bin" }) { string p = Path.GetFullPath(Path.Combine(Paths.Dir, r)); if (File.Exists(p)) return p; }
            return Path.GetFullPath(Path.Combine(Paths.Dir, "fonts.bin"));
        }
    }
    static string CustomBin { get { return Path.Combine(Paths.ConfigDir, "fonts-custom.bin"); } }
    static string NameFile { get { return Path.Combine(Paths.ConfigDir, "digit-font.txt"); } }

    // the font file in use by previews and sent to the Brick
    public static string ActiveBin { get { return File.Exists(CustomBin) ? CustomBin : StockBin; } }

    // file name of the picked font, or null when the built-in one is in use
    public static string CustomName
    {
        get { try { if (File.Exists(CustomBin)) return Path.GetFileName(File.ReadAllText(NameFile).Trim()); } catch { } return File.Exists(CustomBin) ? "custom font" : null; }
    }

    public static void UseBuiltIn()
    {
        try { File.Delete(CustomBin); } catch { }
        try { File.Delete(NameFile); } catch { }
        Generation++;
    }

    class Slot { public int H, Ascent; public ushort[] Adv, W; public byte[][] Px; }

    static List<Slot> Read(string file)
    {
        using (BinaryReader r = new BinaryReader(File.OpenRead(file)))
        {
            if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "PCF2") throw new InvalidDataException("fonts.bin is not in the expected format");
            int n = (int)r.ReadUInt32(); List<Slot> list = new List<Slot>();
            for (int i = 0; i < n; i++)
            {
                Slot s = new Slot(); s.H = (int)r.ReadUInt32(); s.Ascent = (int)r.ReadUInt32(); int count = (int)r.ReadUInt32();
                s.Adv = new ushort[count]; s.W = new ushort[count]; s.Px = new byte[count][];
                for (int g = 0; g < count; g++) { s.Adv[g] = r.ReadUInt16(); s.W[g] = r.ReadUInt16(); }
                for (int g = 0; g < count; g++) s.Px[g] = r.ReadBytes(s.W[g] * s.H);
                list.Add(s);
            }
            return list;
        }
    }

    static void Write(string file, List<Slot> list)
    {
        string tmp = file + ".tmp";
        using (BinaryWriter w = new BinaryWriter(File.Create(tmp)))
        {
            w.Write(Encoding.ASCII.GetBytes("PCF2")); w.Write((uint)list.Count);
            foreach (Slot s in list)
            {
                w.Write((uint)s.H); w.Write((uint)s.Ascent); w.Write((uint)s.Adv.Length);
                for (int g = 0; g < s.Adv.Length; g++) { w.Write(s.Adv[g]); w.Write(s.W[g]); }
                for (int g = 0; g < s.Adv.Length; g++) w.Write(s.Px[g]);
            }
        }
        if (File.Exists(file)) File.Delete(file);
        File.Move(tmp, file);
    }

    // Returns null when done, otherwise a sentence for the user. Nothing is changed on failure.
    public static string Bake(string fontFile)
    {
        try
        {
            if (!File.Exists(fontFile)) return "That font file was not found.";
            if (!File.Exists(StockBin)) return "The built-in fonts are missing from this installation.";
            List<Slot> list = Read(StockBin);
            foreach (int si in Slots) if (si >= list.Count) return "The built-in fonts are older than this program.";

            using (PrivateFontCollection pfc = new PrivateFontCollection())
            using (Bitmap scratch = new Bitmap(8, 8))
            using (Graphics gs = Graphics.FromImage(scratch))
            using (StringFormat fmt = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                try { pfc.AddFontFile(fontFile); } catch { return "Windows could not read that file as a font."; }
                if (pfc.Families.Length == 0) return "Windows could not read that file as a font.";
                FontFamily fam = pfc.Families[0];
                FontStyle style = FontStyle.Regular;
                foreach (FontStyle st in new FontStyle[] { FontStyle.Regular, FontStyle.Bold, FontStyle.Italic, FontStyle.Bold | FontStyle.Italic })
                    if (fam.IsStyleAvailable(st)) { style = st; break; }
                fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                gs.TextRenderingHint = TextRenderingHint.AntiAlias;

                foreach (int si in Slots)
                {
                    Slot s = list[si];
                    double cap = s.Ascent * CapOfAscent;
                    RectangleF b;
                    using (GraphicsPath gp = new GraphicsPath()) { gp.AddString("0", fam, (int)style, 100f, new PointF(0, 0), fmt); b = gp.GetBounds(); }
                    if (b.Height < 1) return "That font has no digits.";
                    float size = (float)(100.0 * cap / b.Height);
                    using (GraphicsPath gp = new GraphicsPath()) { gp.AddString("0", fam, (int)style, size, new PointF(0, 0), fmt); b = gp.GetBounds(); }
                    float dy = s.Ascent - b.Bottom;
                    using (Font font = new Font(fam, size, style, GraphicsUnit.Pixel))
                    {
                        // a font whose zero is wider than the box is narrowed to it, so three digits still fit
                        double zero = gs.MeasureString("0", font, 10000, fmt).Width, sx = 1.0;
                        if (zero > s.Adv[16] && zero > 0) sx = s.Adv[16] / zero;
                        int lean = (int)Math.Ceiling(cap * 0.2);            // room for a slanted font's overhang
                        for (int g = 0; g < s.Adv.Length; g++)
                        {
                            string ch = g == 95 ? "°" : ((char)(32 + g)).ToString();
                            int adv = Math.Max(1, (int)Math.Round(gs.MeasureString(ch, font, 10000, fmt).Width * sx));
                            int w = adv + 2 * Pad + lean;
                            byte[] alpha = new byte[w * s.H];
                            using (Bitmap bmp = new Bitmap(w, s.H, PixelFormat.Format32bppArgb))
                            {
                                using (Graphics g2 = Graphics.FromImage(bmp))
                                {
                                    g2.Clear(Color.Black); g2.SmoothingMode = SmoothingMode.AntiAlias;
                                    g2.Transform = new Matrix((float)sx, 0, 0, 1, Pad, dy);
                                    using (GraphicsPath gp = new GraphicsPath()) { gp.AddString(ch, fam, (int)style, size, new PointF(0, 0), fmt); g2.FillPath(Brushes.White, gp); }
                                }
                                BitmapData d = bmp.LockBits(new Rectangle(0, 0, w, s.H), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                                byte[] raw = new byte[d.Stride * s.H];
                                System.Runtime.InteropServices.Marshal.Copy(d.Scan0, raw, 0, raw.Length);
                                bmp.UnlockBits(d);
                                for (int y = 0; y < s.H; y++) for (int x = 0; x < w; x++) alpha[y * w + x] = raw[y * d.Stride + x * 4 + 1];
                            }
                            s.Adv[g] = (ushort)adv; s.W[g] = (ushort)w; s.Px[g] = alpha;
                        }
                    }
                }
            }
            Directory.CreateDirectory(Paths.ConfigDir);
            Write(CustomBin, list);
            File.WriteAllText(NameFile, fontFile);
            Generation++;
            return null;
        }
        catch (Exception e) { return "Could not use that font: " + e.Message; }
    }
}
