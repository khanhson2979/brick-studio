// Brick Studio canvas (WPF): shows the frame produced by the production renderer and adds the editing
// chrome on top - selection outline, resize handles, alignment guides, zoom and pan.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

// Lucide icon drawn as a stroked path; colour follows the inherited Foreground
class Ico : FrameworkElement
{
    public static readonly DependencyProperty ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner(typeof(Ico), new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));
    static readonly Dictionary<string, Geometry> cache = new Dictionary<string, Geometry>();
    readonly Geometry geo; readonly double size, stroke;
    public Ico(string name, double size) : this(name, size, 1.75) { }
    public Ico(string name, double size, double stroke)
    {
        this.size = size; this.stroke = stroke;
        if (!cache.TryGetValue(name, out geo))
        {
            string d; geo = LucideIcons.Data.TryGetValue(name, out d) ? Geometry.Parse(d) : Geometry.Empty;
            if (geo.CanFreeze) geo.Freeze();
            cache[name] = geo;
        }
        Width = size; Height = size; IsHitTestVisible = false; SnapsToDevicePixels = false;
        VerticalAlignment = VerticalAlignment.Center;
    }
    protected override void OnRender(DrawingContext dc)
    {
        Pen p = new Pen((Brush)GetValue(ForegroundProperty), stroke);
        p.StartLineCap = PenLineCap.Round; p.EndLineCap = PenLineCap.Round; p.LineJoin = PenLineJoin.Round;
        dc.PushTransform(new ScaleTransform(size / 24.0, size / 24.0));
        dc.DrawGeometry(null, p, geo);
        dc.Pop();
    }
}

class StageView : FrameworkElement
{
    public SceneDoc Doc;
    public SceneLayer Sel, Hover;
    public bool SnapOn = true;
    public event EventHandler SelectionChanged, Changing, Committed, ZoomChanged;
    public event Action<Point> ContextRequested;

    readonly WriteableBitmap frame = new WriteableBitmap(SceneOps.CW, SceneOps.CH, 96, 96, PixelFormats.Bgr32, null);
    bool hasFrame;
    double zoom;                         // 0 = fit to the view
    double panX, panY;
    int panStartX, panStartY;
    public event EventHandler PictureMoved;   // the selected wallpaper was dragged and dropped
    int mode;                            // 0 idle, 1 move, 2..9 resize handle, 20 pan
    Point downScene, downScreen; Rect downRect; bool moved; double downPanX, downPanY;
    readonly List<double> guideX = new List<double>(), guideY = new List<double>();

    static readonly Brush Work = Fz(0x15, 0x17, 0x15), Empty = Fz(0x0E, 0x11, 0x10), Accent = Fz(0xC3, 0xD2, 0xA5), Guide = Fz(0xD9, 0x8C, 0x5F), Ink = Fz(0x1B, 0x1F, 0x1A), Edge = Fz(0x34, 0x39, 0x34);
    static Brush Fz(byte r, byte g, byte b) { SolidColorBrush s = new SolidColorBrush(Color.FromRgb(r, g, b)); s.Freeze(); return s; }
    public static readonly DependencyProperty SelAnimProperty = DependencyProperty.Register("SelAnim", typeof(double), typeof(StageView), new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static Typeface Mono = new Typeface("Consolas");

    public StageView()
    {
        Focusable = true; ClipToBounds = true; AllowDrop = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    // ---- geometry
    public double Scale
    {
        get
        {
            if (zoom > 0) return zoom;
            double s = Math.Min((ActualWidth - 72) / SceneOps.CW, (ActualHeight - 72) / SceneOps.CH);
            return s < 0.1 ? 0.1 : s;
        }
    }
    double Ox { get { return Math.Round((ActualWidth - SceneOps.CW * Scale) / 2 + (zoom > 0 ? panX : 0)); } }
    double Oy { get { return Math.Round((ActualHeight - SceneOps.CH * Scale) / 2 + (zoom > 0 ? panY : 0)); } }
    public Point ToScreen(double sx, double sy) { return new Point(Ox + sx * Scale, Oy + sy * Scale); }
    public Point ToScene(Point p) { return new Point((p.X - Ox) / Scale, (p.Y - Oy) / Scale); }
    Rect ScreenRect(SceneLayer l) { return new Rect(Ox + l.X * Scale, Oy + l.Y * Scale, Math.Max(4, l.W * Scale), Math.Max(4, l.H * Scale)); }
    public static bool Selectable(SceneLayer l) { return l != null && (l.Type == "widget" || l.Type == "image"); }

    public void SetZoom(double z)
    {
        if (z <= 0) { zoom = 0; panX = panY = 0; }
        else zoom = Math.Max(0.25, Math.Min(4, z));
        InvalidateVisual();
        if (ZoomChanged != null) ZoomChanged(this, EventArgs.Empty);
    }
    public void ZoomBy(double factor, Point around)
    {
        double before = Scale; Point sc = ToScene(around);
        double z = Math.Max(0.25, Math.Min(4, before * factor));
        zoom = z;
        // keep the scene point under the cursor where it is
        panX += around.X - (Math.Round((ActualWidth - SceneOps.CW * z) / 2 + panX) + sc.X * z);
        panY += around.Y - (Math.Round((ActualHeight - SceneOps.CH * z) / 2 + panY) + sc.Y * z);
        InvalidateVisual();
        if (ZoomChanged != null) ZoomChanged(this, EventArgs.Empty);
    }

    public void SetFrame(byte[] bgra)
    {
        frame.WritePixels(new Int32Rect(0, 0, SceneOps.CW, SceneOps.CH), bgra, SceneOps.CW * 4, 0);
        hasFrame = true;
        InvalidateVisual();
    }
    public BitmapSource Frame { get { return hasFrame ? frame : null; } }

    public void Select(SceneLayer l, bool raise)
    {
        if (l == Sel) { InvalidateVisual(); return; }
        Sel = l;
        DoubleAnimation a = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160));
        a.EasingFunction = new CubicEase();
        BeginAnimation(SelAnimProperty, a);
        if (raise && SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
        InvalidateVisual();
    }

    Rect[] Handles(Rect r)
    {
        double s = 8, h = s / 2, mx = r.X + r.Width / 2, my = r.Y + r.Height / 2;
        return new Rect[] {
            new Rect(r.X - h, r.Y - h, s, s), new Rect(mx - h, r.Y - h, s, s), new Rect(r.Right - h, r.Y - h, s, s),
            new Rect(r.X - h, my - h, s, s), new Rect(r.Right - h, my - h, s, s),
            new Rect(r.X - h, r.Bottom - h, s, s), new Rect(mx - h, r.Bottom - h, s, s), new Rect(r.Right - h, r.Bottom - h, s, s) };
    }

    static Rect Px(Rect r) { return new Rect(Math.Round(r.X) + 0.5, Math.Round(r.Y) + 0.5, Math.Round(r.Width), Math.Round(r.Height)); }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Work, null, new Rect(0, 0, ActualWidth, ActualHeight));
        double sc = Scale;
        Rect canvas = new Rect(Ox, Oy, Math.Round(SceneOps.CW * sc), Math.Round(SceneOps.CH * sc));
        for (int i = 6; i >= 1; i--)        // soft drop shadow under the canvas
        {
            SolidColorBrush sh = new SolidColorBrush(Color.FromArgb((byte)(10 - i), 0, 0, 0));
            dc.DrawRectangle(sh, null, new Rect(canvas.X - i * 2, canvas.Y - i * 2 + 8, canvas.Width + i * 4, canvas.Height + i * 4));
        }
        if (hasFrame) dc.DrawImage(frame, canvas); else dc.DrawRectangle(Empty, null, canvas);
        dc.DrawRectangle(null, new Pen(Edge, 1), Px(new Rect(canvas.X - 1, canvas.Y - 1, canvas.Width + 1, canvas.Height + 1)));

        foreach (double gx in guideX) { double x = Math.Round(Ox + gx * sc) + 0.5; dc.DrawLine(new Pen(Guide, 1), new Point(x, canvas.Y), new Point(x, canvas.Bottom)); }
        foreach (double gy in guideY) { double y = Math.Round(Oy + gy * sc) + 0.5; dc.DrawLine(new Pen(Guide, 1), new Point(canvas.X, y), new Point(canvas.Right, y)); }

        if (Hover != null && Hover != Sel && Hover.Visible && Selectable(Hover) && mode == 0)
        {
            Pen hp = new Pen(Accent, 1); hp.Brush = new SolidColorBrush(Color.FromArgb(120, 0xC3, 0xD2, 0xA5));
            dc.DrawRectangle(null, hp, Px(ScreenRect(Hover)));
        }
        if (Sel != null && Sel.Visible && Selectable(Sel))
        {
            Rect r = ScreenRect(Sel);
            double a = (double)GetValue(SelAnimProperty), grow = (1 - a) * 6;
            dc.PushOpacity(0.25 + 0.75 * a);
            dc.DrawRectangle(null, new Pen(Accent, 1.5), Px(new Rect(r.X - grow, r.Y - grow, r.Width + 2 * grow, r.Height + 2 * grow)));
            if (!Sel.Locked)
                foreach (Rect hr in Handles(r)) dc.DrawRectangle(Work, new Pen(Accent, 1.5), Px(hr));
            dc.Pop();
            if (mode != 0 && mode != 20 && moved)
            {
                string t = mode == 1 ? Sel.X + ", " + Sel.Y : Sel.W + " × " + Sel.H;
                FormattedText ft = new FormattedText(t, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Mono, 11, Ink);
                Rect b = new Rect(Math.Round(r.X + r.Width / 2 - ft.Width / 2 - 7), Math.Round(r.Bottom + 10), Math.Round(ft.Width + 14), 18);
                dc.DrawRoundedRectangle(Accent, null, b, 3, 3);
                dc.DrawText(ft, new Point(b.X + 7, b.Y + 2));
            }
        }
    }

    // ---- snapping
    double SnapAxis(double v, double[] offsets, bool xAxis, out bool guided)
    {
        guided = false;
        if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) return v;
        List<double> c = new List<double>();
        double full = xAxis ? SceneOps.CW : SceneOps.CH;
        c.Add(0); c.Add(full / 2); c.Add(full);
        if (Doc != null)
            foreach (SceneLayer l in Doc.Layers)
            {
                if (l == Sel || !l.Visible || !Selectable(l)) continue;
                if (xAxis) { c.Add(l.X); c.Add(l.X + l.W / 2.0); c.Add(l.X + l.W); } else { c.Add(l.Y); c.Add(l.Y + l.H / 2.0); c.Add(l.Y + l.H); }
            }
        double best = 7, res = v, line = 0;
        foreach (double off in offsets)
            foreach (double cand in c)
            {
                double d = Math.Abs(v + off - cand);
                if (d < best) { best = d; res = cand - off; line = cand; guided = true; }
            }
        if (guided) { if (xAxis) guideX.Add(line); else guideY.Add(line); return Math.Round(res); }
        return SnapOn ? Math.Round(v / 8.0) * 8 : Math.Round(v);
    }

    // ---- pointer (also driven by the scripted acceptance run through DoDown / DoMove / DoUp)
    SceneLayer HitLayer(Point p)
    {
        if (Doc == null) return null;
        for (int i = Doc.Layers.Count - 1; i >= 0; i--)
        {
            SceneLayer l = Doc.Layers[i];
            if (l.Visible && Selectable(l) && ScreenRect(l).Contains(p)) return l;
        }
        return null;
    }
    int HitHandle(Point p)
    {
        if (Sel == null || !Selectable(Sel) || Sel.Locked || !Sel.Visible) return -1;
        Rect[] hs = Handles(ScreenRect(Sel));
        for (int i = 0; i < hs.Length; i++) { Rect hit = hs[i]; hit.Inflate(4, 4); if (hit.Contains(p)) return i; }
        return -1;
    }

    public void DoDown(Point p)
    {
        Focus(); moved = false; mode = 0;
        if (Doc == null) return;
        int h = HitHandle(p);
        if (h >= 0) mode = 2 + h;
        else
        {
            SceneLayer hit = HitLayer(p);
            if (hit == null && Sel != null && Sel.Type == "wallpaper")
            {
                // the selected wallpaper is moved by dragging anywhere on the empty canvas
                mode = 30; downScene = ToScene(p); panStartX = Sel.PanX; panStartY = Sel.PanY; InvalidateVisual(); return;
            }
            if (hit != Sel) Select(hit, true);
            if (Sel != null && !Sel.Locked) mode = 1;
        }
        if (Sel != null) { downScene = ToScene(p); downRect = new Rect(Sel.X, Sel.Y, Sel.W, Sel.H); }
        InvalidateVisual();
    }

    public void DoMove(Point p)
    {
        if (mode == 30 && Sel != null)
        {
            Point q = ToScene(p);
            Sel.PanX = Math.Max(-100, Math.Min(100, panStartX - (int)((q.X - downScene.X) / 4)));
            Sel.PanY = Math.Max(-100, Math.Min(100, panStartY - (int)((q.Y - downScene.Y) / 3)));
            moved = true;
            return;
        }
        if (mode == 0 || mode == 20 || Sel == null) return;
        Point s = ToScene(p);
        double dx = s.X - downScene.X, dy = s.Y - downScene.Y;
        if (Math.Abs(dx) + Math.Abs(dy) < 2 && !moved) return;
        moved = true;
        guideX.Clear(); guideY.Clear();
        Rect r = downRect; bool g;
        if (mode == 1)
        {
            Sel.X = (int)SnapAxis(r.X + dx, new double[] { 0, r.Width / 2, r.Width }, true, out g);
            Sel.Y = (int)SnapAxis(r.Y + dy, new double[] { 0, r.Height / 2, r.Height }, false, out g);
        }
        else
        {
            int h = mode - 2;                                    // 0 TL 1 T 2 TR 3 L 4 R 5 BL 6 B 7 BR
            double x0 = r.X, y0 = r.Y, x1 = r.Right, y1 = r.Bottom; double[] z = { 0 };
            if (h == 0 || h == 3 || h == 5) x0 = SnapAxis(r.X + dx, z, true, out g);
            if (h == 2 || h == 4 || h == 7) x1 = SnapAxis(r.Right + dx, z, true, out g);
            if (h == 0 || h == 1 || h == 2) y0 = SnapAxis(r.Y + dy, z, false, out g);
            if (h == 5 || h == 6 || h == 7) y1 = SnapAxis(r.Bottom + dy, z, false, out g);
            if (x1 - x0 < 40) { if (h == 0 || h == 3 || h == 5) x0 = x1 - 40; else x1 = x0 + 40; }
            if (y1 - y0 < 30) { if (h == 0 || h == 1 || h == 2) y0 = y1 - 30; else y1 = y0 + 30; }
            if (Sel.Type == "image" && r.Height > 0 && Sel.Scale != "crop" && Sel.Scale != "stretch")
            {
                // pictures and logos scale uniformly; "Fill the box" and "Stretch" in the panel free the box
                double ar = r.Width / r.Height, w = x1 - x0, hh = y1 - y0;
                if (h == 1 || h == 6) w = hh * ar; else if (h == 3 || h == 4) hh = w / ar; else if (w / ar > hh) hh = w / ar; else w = hh * ar;
                if (h == 0 || h == 3 || h == 5) x0 = x1 - w; else if (h == 2 || h == 4 || h == 7) x1 = x0 + w; else { double cx = (r.X + r.Right) / 2; x0 = cx - w / 2; x1 = cx + w / 2; }
                if (h == 0 || h == 1 || h == 2) y0 = y1 - hh; else if (h == 5 || h == 6 || h == 7) y1 = y0 + hh; else { double cy = (r.Y + r.Bottom) / 2; y0 = cy - hh / 2; y1 = cy + hh / 2; }
            }
            Sel.X = (int)x0; Sel.Y = (int)y0; Sel.W = (int)(x1 - x0); Sel.H = (int)(y1 - y0);
        }
        if (Changing != null) Changing(this, EventArgs.Empty);
        InvalidateVisual();
    }

    public void DoUp()
    {
        if (mode == 30) { mode = 0; if (moved && PictureMoved != null) PictureMoved(this, EventArgs.Empty); InvalidateVisual(); return; }
        bool commit = mode != 0 && mode != 20 && moved;
        mode = 0; guideX.Clear(); guideY.Clear();
        InvalidateVisual();
        if (commit && Committed != null) Committed(this, EventArgs.Empty);
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        Point p = e.GetPosition(this);
        if (e.ChangedButton == MouseButton.Middle || (e.ChangedButton == MouseButton.Left && Keyboard.IsKeyDown(Key.Space)))
        {
            Focus(); mode = 20; downScreen = p; downPanX = panX; downPanY = panY;
            if (zoom <= 0) zoom = Scale;
            CaptureMouse(); Cursor = Cursors.ScrollAll; e.Handled = true; return;
        }
        if (e.ChangedButton == MouseButton.Left) { DoDown(p); CaptureMouse(); e.Handled = true; }
        else if (e.ChangedButton == MouseButton.Right)
        {
            Focus();
            SceneLayer hit = HitLayer(p);
            if (hit != Sel) Select(hit, true);
            if (ContextRequested != null) ContextRequested(p);
            e.Handled = true;
        }
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        Point p = e.GetPosition(this);
        if (mode == 20) { panX = downPanX + p.X - downScreen.X; panY = downPanY + p.Y - downScreen.Y; InvalidateVisual(); return; }
        if (mode != 0) { DoMove(p); return; }
        Cursor c = Cursors.Arrow;
        int h = HitHandle(p);
        Cursor[] cs = { Cursors.SizeNWSE, Cursors.SizeNS, Cursors.SizeNESW, Cursors.SizeWE, Cursors.SizeWE, Cursors.SizeNESW, Cursors.SizeNS, Cursors.SizeNWSE };
        SceneLayer hov = HitLayer(p);
        if (h >= 0) c = cs[h]; else if (hov != null && !hov.Locked) c = Cursors.SizeAll;
        Cursor = c;
        if (hov != Hover) { Hover = hov; InvalidateVisual(); }
    }
    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (mode == 20) { mode = 0; Cursor = Cursors.Arrow; if (ZoomChanged != null) ZoomChanged(this, EventArgs.Empty); }
        else DoUp();
        ReleaseMouseCapture();
    }
    protected override void OnMouseLeave(MouseEventArgs e) { if (Hover != null) { Hover = null; InvalidateVisual(); } }
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) ZoomBy(e.Delta > 0 ? 1.1 : 1 / 1.1, e.GetPosition(this));
        else if (zoom > 0)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) panX += e.Delta / 2.0; else panY += e.Delta / 2.0;
            InvalidateVisual();
        }
        e.Handled = true;
    }
}

// Animation timeline: one cell per frame, played part filled, draggable playhead
class TimelineBar : FrameworkElement
{
    public int Frames;
    double pos;
    public double Position { get { return pos; } set { pos = double.IsNaN(value) || value < 0 ? 0 : (value > 1 ? 1 : value); InvalidateVisual(); } }
    public event Action<double> Scrub;
    static Brush B(byte r, byte g, byte b) { SolidColorBrush s = new SolidColorBrush(Color.FromRgb(r, g, b)); s.Freeze(); return s; }
    static readonly Brush Bg = B(0x17, 0x1A, 0x17), Line = B(0x2A, 0x2F, 0x2A), Fill = B(0x23, 0x28, 0x23), Accent = B(0xC3, 0xD2, 0xA5);

    protected override void OnRender(DrawingContext dc)
    {
        // no room (a collapsed or squeezed row): draw nothing rather than ask for a negative rectangle
        if (ActualWidth < 8 || ActualHeight < 6 || double.IsNaN(pos)) return;
        Rect r = new Rect(0.5, 0.5, Math.Max(1, ActualWidth - 1), Math.Max(1, ActualHeight - 1));
        dc.DrawRoundedRectangle(Bg, new Pen(Line, 1), r, 6, 6);
        if (Frames <= 0) return;
        dc.PushClip(new RectangleGeometry(r, 6, 6));
        dc.DrawRectangle(Fill, null, new Rect(1, 1, (ActualWidth - 2) * pos, ActualHeight - 2));
        double cell = (ActualWidth - 2) / Frames;
        // ruler ticks at a readable pitch (never one hairline per frame), a taller one every fifth
        int step = 1; while (cell * step < 14) step = step == 1 ? 2 : (step == 2 ? 5 : step * 2);
        Pen tick = new Pen(B(0x3A, 0x40, 0x3A), 1);
        for (int i = step, k = 1; i < Frames; i += step, k++)
        {
            double x = Math.Round(1 + i * cell) + 0.5, hgt = k % 5 == 0 ? 10 : 5;
            dc.DrawLine(tick, new Point(x, ActualHeight - 1 - hgt), new Point(x, ActualHeight - 1));
        }
        double px = Math.Round(1 + (ActualWidth - 3) * pos);
        dc.DrawRectangle(Accent, null, new Rect(px, 0, 2, ActualHeight));
        dc.Pop();
    }
    void At(MouseEventArgs e) { if (Frames > 0 && Scrub != null && ActualWidth > 2) Scrub(Math.Max(0, Math.Min(1, e.GetPosition(this).X / ActualWidth))); }
    protected override void OnMouseDown(MouseButtonEventArgs e) { CaptureMouse(); At(e); }
    protected override void OnMouseMove(MouseEventArgs e) { if (IsMouseCaptured) At(e); }
    protected override void OnMouseUp(MouseButtonEventArgs e) { ReleaseMouseCapture(); }
}
