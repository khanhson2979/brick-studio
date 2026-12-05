// Brick Studio: the FANS destination - one temperature-to-speed curve per fan, drawn on a graph.
// The page only edits FanConfig objects; the tray program's FanEngine applies them and owns every safety rule
// (see FanControl.cs). Nothing here talks to hardware.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PointF = System.Drawing.PointF;

// The graph: drag a point, double-click to add one, right-click a point to remove it.
class CurveEditor : FrameworkElement
{
    public List<PointF> Points = new List<PointF>();
    public float LiveTemp = -1, LiveDuty = -1, MinDuty;
    public event Action Changed;
    int drag = -1, hover = -1;
    const double ML = 44, MT = 30, MR = 16, MB = 40;
    static readonly Brush Fill = Frozen(Color.FromArgb(34, 0xC3, 0xD2, 0xA5));
    static readonly Pen Grid = FrozenPen(StudioWindow.Line, 1), Axis = FrozenPen(StudioWindow.Line2, 1), Curve = FrozenPen(StudioWindow.Matcha, 2),
        Floor = Dashed(StudioWindow.Titan), Live = FrozenPen(StudioWindow.Faint, 1);

    static Brush Frozen(Color c) { SolidColorBrush b = new SolidColorBrush(c); b.Freeze(); return b; }
    static Pen FrozenPen(Brush b, double w) { Pen p = new Pen(b, w); p.Freeze(); return p; }
    static Pen Dashed(Brush b) { Pen p = new Pen(b, 1); p.DashStyle = new DashStyle(new double[] { 4, 4 }, 0); p.Freeze(); return p; }

    public CurveEditor() { Height = 316; Focusable = false; SnapsToDevicePixels = true; }

    Rect Plot { get { return new Rect(ML, MT, Math.Max(10, ActualWidth - ML - MR), Math.Max(10, ActualHeight - MT - MB)); } }
    Point ToScreen(double t, double pct) { Rect r = Plot; return new Point(r.X + t / 100 * r.Width, r.Bottom - pct / 100 * r.Height); }
    PointF FromScreen(Point s)
    {
        Rect r = Plot;
        return new PointF((float)Math.Max(0, Math.Min(100, (s.X - r.X) / r.Width * 100)), (float)Math.Max(0, Math.Min(100, (r.Bottom - s.Y) / r.Height * 100)));
    }
    int Hit(Point s)
    {
        for (int i = 0; i < Points.Count; i++) { Point p = ToScreen(Points[i].X, Points[i].Y); if (Math.Abs(p.X - s.X) <= 9 && Math.Abs(p.Y - s.Y) <= 9) return i; }
        return -1;
    }
    void Fire() { InvalidateVisual(); if (Changed != null) Changed(); }

    FormattedText Text(string s, Brush c)
    {
        return new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(StudioWindow.Mono ?? new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 11, c);
    }

    protected override void OnRender(DrawingContext g)
    {
        g.DrawRoundedRectangle(StudioWindow.FieldBg, null, new Rect(0, 0, ActualWidth, ActualHeight), 8, 8);
        Rect r = Plot;
        for (int i = 0; i <= 10; i++)
        {
            double x = Math.Round(r.X + r.Width * i / 10) + 0.5, y = Math.Round(r.Bottom - r.Height * i / 10) + 0.5;
            g.DrawLine(Grid, new Point(x, r.Y), new Point(x, r.Bottom)); g.DrawLine(Grid, new Point(r.X, y), new Point(r.Right, y));
            FormattedText t = Text((i * 10).ToString(), StudioWindow.Titan);
            g.DrawText(t, new Point(x - t.Width / 2, r.Bottom + 6));
            g.DrawText(t, new Point(r.X - t.Width - 8, y - t.Height / 2));
        }
        g.DrawRectangle(null, Axis, new Rect(Math.Round(r.X) + 0.5, Math.Round(r.Y) + 0.5, Math.Round(r.Width), Math.Round(r.Height)));
        FormattedText ax = Text("temperature, °C", StudioWindow.Faint); g.DrawText(ax, new Point(r.Right - ax.Width, r.Bottom + 22));
        FormattedText ay = Text("speed, %", StudioWindow.Faint); g.DrawText(ay, new Point(r.X, r.Y - 20));

        if (MinDuty > 0) { double y = Math.Round(r.Bottom - r.Height * MinDuty / 100) + 0.5; g.DrawLine(Floor, new Point(r.X, y), new Point(r.Right, y)); }

        if (Points.Count > 0)
        {
            // the curve is flat before its first point and after its last one
            List<Point> line = new List<Point>();
            line.Add(ToScreen(0, Points[0].Y));
            foreach (PointF p in Points) line.Add(ToScreen(p.X, p.Y));
            line.Add(ToScreen(100, Points[Points.Count - 1].Y));
            StreamGeometry area = new StreamGeometry();
            using (StreamGeometryContext c = area.Open())
            {
                c.BeginFigure(new Point(r.X, r.Bottom), true, true);
                foreach (Point p in line) c.LineTo(p, true, false);
                c.LineTo(new Point(r.Right, r.Bottom), true, false);
            }
            area.Freeze(); g.DrawGeometry(Fill, null, area);
            for (int i = 1; i < line.Count; i++) g.DrawLine(Curve, line[i - 1], line[i]);
            for (int i = 0; i < Points.Count; i++)
            {
                Point p = ToScreen(Points[i].X, Points[i].Y); bool hot = i == drag || i == hover;
                g.DrawEllipse(hot ? StudioWindow.Ink : StudioWindow.Bg1, Curve, p, hot ? 6 : 5, hot ? 6 : 5);
            }
            int shown = drag >= 0 ? drag : hover;
            if (shown >= 0 && shown < Points.Count)
            {
                Point p = ToScreen(Points[shown].X, Points[shown].Y);
                FormattedText t = Text(Points[shown].X.ToString("F0") + " °C  →  " + Points[shown].Y.ToString("F0") + " %", StudioWindow.Ink);
                double tx = Math.Max(r.X + 4, Math.Min(r.Right - t.Width - 4, p.X - t.Width / 2)), ty = p.Y - 26 < r.Y ? p.Y + 12 : p.Y - 26;
                g.DrawRoundedRectangle(StudioWindow.Bg3, null, new Rect(tx - 6, ty - 3, t.Width + 12, t.Height + 6), 4, 4);
                g.DrawText(t, new Point(tx, ty));
            }
        }
        if (LiveTemp >= 0)
        {
            double x = Math.Round(r.X + Math.Min(100, LiveTemp) / 100 * r.Width) + 0.5;
            g.DrawLine(Live, new Point(x, r.Y), new Point(x, r.Bottom));
            if (LiveDuty >= 0) g.DrawEllipse(StudioWindow.Ink, null, new Point(x, r.Bottom - Math.Min(100, LiveDuty) / 100 * r.Height), 4, 4);
        }
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        Point s = e.GetPosition(this); int h = Hit(s);
        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2 && h < 0 && Points.Count < 12)
        {
            PointF p = FromScreen(s); p = new PointF((float)Math.Round(p.X), (float)Math.Round(p.Y));
            foreach (PointF q in Points) if (Math.Abs(q.X - p.X) < 1) return;
            Points.Add(p); Points.Sort(delegate(PointF a, PointF b) { return a.X.CompareTo(b.X); });
            Fire();
        }
        else if (e.ChangedButton == MouseButton.Left) { drag = h; if (h >= 0) CaptureMouse(); InvalidateVisual(); }
        else if (e.ChangedButton == MouseButton.Right && h >= 0 && Points.Count > 2) { Points.RemoveAt(h); hover = -1; Fire(); }
        e.Handled = true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        Point s = e.GetPosition(this);
        if (drag < 0) { int h = Hit(s); Cursor = h >= 0 ? Cursors.Hand : Cursors.Arrow; if (h != hover) { hover = h; InvalidateVisual(); } return; }
        PointF p = FromScreen(s);
        float lo = drag > 0 ? Points[drag - 1].X + 1 : 0, hi = drag < Points.Count - 1 ? Points[drag + 1].X - 1 : 100;
        Points[drag] = new PointF((float)Math.Round(Math.Max(lo, Math.Min(hi, p.X))), (float)Math.Round(p.Y));
        Fire();
    }
    protected override void OnMouseUp(MouseButtonEventArgs e) { if (drag >= 0) { drag = -1; ReleaseMouseCapture(); InvalidateVisual(); } }
    protected override void OnMouseLeave(MouseEventArgs e) { if (drag < 0 && hover >= 0) { hover = -1; InvalidateVisual(); } }
}

partial class StudioWindow
{
    readonly Dictionary<string, FanConfig> fanEdits = new Dictionary<string, FanConfig>();
    List<FanInfo> fanList = new List<FanInfo>(); List<TempInfo> fanTemps = new List<TempInfo>();
    string fanCur; bool fanDirty, fanAllGpu = true; int fanPeriod, fanTick;
    StackPanel fanRows, fanDetail; Border fanBanner; TextBlock fanLive, fanState; CurveEditor fanCurve; DispatcherTimer fanTimer;
    List<FanConflict> fanClashes = new List<FanConflict>();

    static bool FanTempUsable(TempInfo t) { return t.Name.IndexOf("Distance", StringComparison.OrdinalIgnoreCase) < 0; }

    // the pending edit of a fan: the saved curve, or a sensible default for a fan never set up
    FanConfig FanEdit(string id)
    {
        FanConfig c;
        if (fanEdits.TryGetValue(id, out c)) return c;
        c = AppHost.Fans.Get(id);
        if (c == null)
        {
            c = new FanConfig(); c.Id = id;
            FanInfo f = fanList.Find(delegate(FanInfo q) { return q.Id == id; });
            bool gpu = f != null && f.IsGpu;
            c.Curve = gpu ? FanConfig.DefaultGpuCurve() : FanConfig.DefaultBoardCurve();
            // GPU core for GPU fans, CPU package for the rest
            foreach (TempInfo t in fanTemps)
                if (gpu ? t.Id.IndexOf("/gpu-", StringComparison.Ordinal) >= 0 && t.Name.IndexOf("Core", StringComparison.OrdinalIgnoreCase) >= 0
                        : t.Id.IndexOf("cpu/", StringComparison.Ordinal) >= 0 && t.Name.IndexOf("Package", StringComparison.OrdinalIgnoreCase) >= 0) { c.Source = t.Id; break; }
        }
        fanEdits[id] = c;
        return c;
    }

    static string FanSpeed(FanInfo f) { return (f.Percent >= 0 ? f.Percent.ToString("F0") + " %" : "--") + (f.Rpm >= 0 ? "  ·  " + f.Rpm.ToString("F0") + " rpm" : ""); }

    UIElement FansPage()
    {
        ScrollViewer sv; StackPanel col = PageBody("Fans", "Draw a temperature-to-speed curve for each fan. A fan is only touched while its curve is switched on; every other fan stays with the motherboard or the graphics card.", out sv);
        fanBanner = new Border(); fanBanner.CornerRadius = new CornerRadius(10); fanBanner.Padding = new Thickness(18, 12, 18, 12); fanBanner.Margin = new Thickness(0, 0, 0, 14); fanBanner.BorderThickness = new Thickness(1);
        col.Children.Add(fanBanner); FanScanClashes();

        if (AppHost.Hw == null || AppHost.Fans == null)
        {
            col.Children.Add(Section("Fan curves", Row("Not available in this window", "Fan control runs in the tray program. Start Brick Studio from the Start menu and open Fans there.", null, true)));
            return sv;
        }
        fanEdits.Clear(); fanDirty = false; fanPeriod = AppHost.Fans.PeriodMs;
        fanList = AppHost.Hw.Fans; fanTemps = AppHost.Hw.Temps.FindAll(FanTempUsable);
        if (fanList.Count == 0)
        {
            string why = AppHost.Hw.Error.Length > 0 ? AppHost.Hw.Error : Startup.IsAdmin() ? "The sensor library found no fan it can set on this PC." : "Fan control needs administrator rights - switch on \"Full sensor access\" in Settings.";
            col.Children.Add(Section("Fan curves", Row("No controllable fan found", why, Quiet("Open Settings", delegate { Nav("settings"); }), true)));
            return sv;
        }
        if (fanCur == null || fanList.Find(delegate(FanInfo q) { return q.Id == fanCur; }) == null) fanCur = fanList[0].Id;

        Grid g = new Grid(); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(264) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) }); g.ColumnDefinitions.Add(new ColumnDefinition());
        StackPanel left = new StackPanel(); left.Children.Add(M(Caps("Fans on this PC"), 2, 8, 0, 8));
        fanRows = new StackPanel(); Border lc = CardBox(fanRows); lc.Padding = new Thickness(6); left.Children.Add(lc);
        StackPanel right = new StackPanel(); right.Children.Add(M(Caps("Curve"), 2, 8, 0, 8));
        fanDetail = new StackPanel(); right.Children.Add(CardBox(fanDetail));
        Grid.SetColumn(left, 0); Grid.SetColumn(right, 2); g.Children.Add(left); g.Children.Add(right);
        col.Children.Add(g);
        FanFillList(); FanFillDetail();

        if (fanTimer != null) fanTimer.Stop();
        fanTimer = new DispatcherTimer(); fanTimer.Interval = TimeSpan.FromSeconds(1);
        fanTimer.Tick += delegate
        {
            if (dest != "fans") { fanTimer.Stop(); return; }
            List<FanInfo> now = AppHost.Hw.Fans;
            bool changed = now.Count != fanList.Count; fanList = now; fanTemps = AppHost.Hw.Temps.FindAll(FanTempUsable);
            if (changed) { Nav("fans"); return; }
            FanFillList(); FanLive();
            if (++fanTick % 3 == 0) FanScanClashes();
        };
        fanTimer.Start();
        return sv;
    }

    // ---------------------------------------------------------------- other fan programs
    void FanScanClashes()
    {
        try { fanClashes = FanConflicts.Scan(); } catch { fanClashes = new List<FanConflict>(); }
        DockPanel d = new DockPanel();
        if (fanClashes.Count == 0)
        {
            fanBanner.Background = Hex("232A22"); fanBanner.BorderBrush = Hex("3A4636");
            d.Children.Add(Wrap(T("No other fan program is running.", 12.5, Matcha)));
        }
        else
        {
            FanConflict c = fanClashes[0];
            fanBanner.Background = Hex("33281F"); fanBanner.BorderBrush = Hex("6B4A33");
            Button b = Quiet(c.Service.Length > 0 ? "Stop that service" : "Close it", delegate { FanCloseClash(); }); b.VerticalAlignment = VerticalAlignment.Center; b.Margin = new Thickness(18, 0, 0, 0);
            DockPanel.SetDock(b, Dock.Right); d.Children.Add(b);
            StackPanel s = new StackPanel();
            s.Children.Add(T(FanConflicts.Names(fanClashes) + " is running and also controls " + c.Scope + ".", 13, Warn));
            TextBlock t = Wrap(T("Two programs setting the same fan fight each other: the speed jumps back and forth. Close it before switching a curve on here" + (c.Hint.Length > 0 ? ", " + c.Hint : "") + ".", 12, Dim));
            t.Margin = new Thickness(0, 3, 0, 0); s.Children.Add(t);
            d.Children.Add(s);
        }
        fanBanner.Child = d;
    }

    void FanCloseClash()
    {
        if (fanClashes.Count == 0) return;
        FanConflict c = fanClashes[0];
        string q = c.Service.Length > 0
            ? "Stop the service \"" + c.Name + "\"?\n\nIt stays stopped until Windows restarts (it is not removed or disabled). The fans it was holding keep their current speed until a curve here takes over."
            : "Close \"" + c.Name + "\"?\n\nIf it does not close within 3 seconds it is ended. Unsaved changes in that program are lost.";
        if (MessageBox.Show(this, q, "Brick Studio", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Mouse.OverrideCursor = Cursors.Wait; string err = FanConflicts.Close(c); Mouse.OverrideCursor = null;
        if (err.Length > 0) Toast("Could not stop " + c.Name + ": " + err);
        FanScanClashes();
    }

    // ---------------------------------------------------------------- the list on the left
    void FanFillList()
    {
        fanRows.Children.Clear();
        foreach (FanInfo f0 in fanList)
        {
            FanInfo f = f0; FanConfig c = FanEdit(f.Id); bool sel = f.Id == fanCur;
            Border b = new Border(); b.CornerRadius = new CornerRadius(7); b.Padding = new Thickness(12, 9, 12, 9); b.Background = sel ? Bg3 : Brushes.Transparent; b.Cursor = Cursors.Hand;
            StackPanel s = new StackPanel();
            string name = c.Label.Trim().Length > 0 ? c.Label.Trim() : f.Name;
            TextBlock n = T(name, 13, Ink); n.TextTrimming = TextTrimming.CharacterEllipsis; s.Children.Add(n);
            TextBlock sub = T(FanSpeed(f), 11.5, Dim); sub.FontFamily = Mono; sub.Margin = new Thickness(0, 3, 0, 0); s.Children.Add(sub);
            TextBlock mode = T(c.Enabled ? "curve" : "automatic", 11.5, c.Enabled ? Matcha : Faint); mode.Margin = new Thickness(0, 2, 0, 0); s.Children.Add(mode);
            b.Child = s; b.ToolTip = f.Name + "  -  " + f.Hardware;
            b.MouseLeftButtonUp += delegate { if (fanCur != f.Id) { fanCur = f.Id; FanFillList(); FanFillDetail(); } };
            fanRows.Children.Add(b);
        }
    }

    // ---------------------------------------------------------------- the selected fan
    void FanTouched() { fanDirty = true; if (fanState != null) { fanState.Text = "Not applied yet"; fanState.Foreground = Warn; } }

    void FanFillDetail()
    {
        fanDetail.Children.Clear();
        FanInfo f = fanList.Find(delegate(FanInfo q) { return q.Id == fanCur; });
        if (f == null) return;
        FanConfig c = FanEdit(f.Id);

        StackPanel head = new StackPanel(); head.Margin = new Thickness(18, 16, 18, 12);
        head.Children.Add(TH(f.Name, 16, Ink));
        TextBlock hwName = T(f.Hardware, 12, Dim); hwName.Margin = new Thickness(0, 3, 0, 0); head.Children.Add(hwName);
        fanLive = T("", 12, Soft); fanLive.FontFamily = Mono; fanLive.Margin = new Thickness(0, 8, 0, 0); head.Children.Add(fanLive);
        Border hb = new Border(); hb.BorderBrush = Line2; hb.BorderThickness = new Thickness(0, 0, 0, 1); hb.Child = head; fanDetail.Children.Add(hb);

        fanDetail.Children.Add(Row("Control this fan with the curve", "Off: the fan is left alone, exactly as if this program were not running.", Switch(c.Enabled, delegate(bool on) { c.Enabled = on; FanTouched(); FanFillList(); }), false));

        string[] names = new string[fanTemps.Count]; int sel = -1;
        for (int i = 0; i < fanTemps.Count; i++) { names[i] = fanTemps[i].Name + "  (" + fanTemps[i].Hardware + ")"; if (fanTemps[i].Id == c.Source) sel = i; }
        ComboBox src = Combo(names, sel, delegate(int i) { c.Source = fanTemps[i].Id; FanTouched(); FanLive(); }); src.Width = 300;
        fanDetail.Children.Add(Row("Follows this temperature", null, src, false));

        fanCurve = new CurveEditor(); fanCurve.Points = c.Curve; fanCurve.MinDuty = f.IsGpu ? f.Min : FanEngine.MoboFloor; fanCurve.Margin = new Thickness(18, 16, 18, 0);
        fanCurve.Changed += delegate { FanTouched(); };
        fanDetail.Children.Add(fanCurve);
        TextBlock hint = Wrap(T("Drag a point  ·  double-click to add one  ·  right-click a point to remove it.  The dot is the fan right now.", 11.5, Faint)); hint.Margin = new Thickness(18, 8, 18, 4); fanDetail.Children.Add(hint);
        TextBlock rule = Wrap(T(f.IsGpu
            ? "Below " + f.Min.ToString("F0") + " % (dashed line) the fan is handed back to the card, which stops it when it is cool. From " + FanEngine.CriticalTemp.ToString("F0") + " °C it always runs at 100 %."
            : "Motherboard fans never go below " + FanEngine.MoboFloor.ToString("F0") + " % (dashed line), so a fan cannot stall. From " + FanEngine.CriticalTemp.ToString("F0") + " °C it always runs at 100 %.", 11.5, Faint));
        rule.Margin = new Thickness(18, 0, 18, 14); fanDetail.Children.Add(rule);
        Border sep = new Border(); sep.BorderBrush = Line2; sep.BorderThickness = new Thickness(0, 1, 0, 0); fanDetail.Children.Add(sep);

        TextBox label = new TextBox(); label.Style = S("Field"); label.Height = 28; label.Width = 200; label.MaxLength = 19; label.Text = c.Label; label.VerticalContentAlignment = VerticalAlignment.Center;
        label.TextChanged += delegate { c.Label = label.Text.Trim(); FanTouched(); };
        label.LostFocus += delegate { FanFillList(); };
        fanDetail.Children.Add(Row("Name on the Brick", "Shown in the Fans block. Call it \"Pump\" if this header drives the pump.", label, false));

        int[] hy = { 0, 1, 2, 3, 4, 5, 8, 10 }; List<string> hyN = new List<string>(); int hySel = 0, best = 99;
        for (int i = 0; i < hy.Length; i++) { hyN.Add(hy[i] + " °C"); int dlt = (int)Math.Abs(hy[i] - c.Hysteresis); if (dlt < best) { best = dlt; hySel = i; } }
        ComboBox hc = Combo(hyN.ToArray(), hySel, delegate(int i) { c.Hysteresis = hy[i]; FanTouched(); }); hc.Width = 110;
        fanDetail.Children.Add(Row("Slow down only after a drop of", "Stops the fan from hunting up and down around one temperature.", hc, false));

        int[] pm = { 500, 1000, 2000, 3000, 5000, 10000 }; string[] pmN = { "0.5 s", "1 s", "2 s", "3 s", "5 s", "10 s" }; int pmSel = 2; best = int.MaxValue;
        for (int i = 0; i < pm.Length; i++) { int dlt = Math.Abs(pm[i] - fanPeriod); if (dlt < best) { best = dlt; pmSel = i; } }
        ComboBox pc = Combo(pmN, pmSel, delegate(int i) { fanPeriod = pm[i]; FanTouched(); }); pc.Width = 110;
        fanDetail.Children.Add(Row("Adjust every", "For all fans.", pc, false));

        if (f.IsGpu) fanDetail.Children.Add(Row("Same curve for every GPU fan", null, Switch(fanAllGpu, delegate(bool on) { fanAllGpu = on; FanTouched(); }), false));

        DockPanel foot = new DockPanel(); foot.Margin = new Thickness(18, 14, 18, 16);
        Button apply = Solid("Apply", delegate { FanApply(); }); apply.Height = 32; apply.MinWidth = 96; DockPanel.SetDock(apply, Dock.Right); foot.Children.Add(apply);
        fanState = T(fanDirty ? "Not applied yet" : "Fans return to automatic when Brick Studio exits.", 12, fanDirty ? Warn : Dim); foot.Children.Add(fanState);
        fanDetail.Children.Add(foot);
        FanLive();
    }

    void FanLive()
    {
        FanInfo f = fanList.Find(delegate(FanInfo q) { return q.Id == fanCur; });
        if (f == null || fanLive == null || fanCurve == null) return;
        float t = AppHost.Hw.TempOf(FanEdit(f.Id).Source);
        fanLive.Text = "now  " + FanSpeed(f) + (t >= 0 ? "  ·  source " + t.ToString("F0") + " °C" : "");
        fanCurve.LiveTemp = t; fanCurve.LiveDuty = f.Percent; fanCurve.InvalidateVisual();
    }

    void FanApply()
    {
        FanInfo cur = fanList.Find(delegate(FanInfo q) { return q.Id == fanCur; });
        if (cur != null && cur.IsGpu && fanAllGpu)
        {
            FanConfig src = FanEdit(fanCur);
            foreach (FanInfo f in fanList) if (f.IsGpu && f.Id != fanCur) { FanConfig c = src.Clone(); c.Id = f.Id; c.Label = FanEdit(f.Id).Label; fanEdits[f.Id] = c; }
        }
        bool board = false, gpu = false;
        foreach (FanConfig c in fanEdits.Values)
        {
            if (!c.Enabled) continue;
            if (c.Source.Length == 0) { Toast("Choose the temperature this fan follows first"); return; }
            FanConfig was = AppHost.Fans.Get(c.Id); if (was != null && was.Enabled) continue;      // already running: nothing new is switched on
            FanInfo f = fanList.Find(delegate(FanInfo q) { return q.Id == c.Id; });
            if (f != null && f.IsGpu) gpu = true; else board = true;
        }
        // never start a tug-of-war silently: name the other program and let the user decide
        if (board || gpu)
        {
            List<FanConflict> hit = FanConflicts.Relevant(FanConflicts.Scan(), board, gpu);
            if (hit.Count > 0 && MessageBox.Show(this, FanConflicts.Names(hit) + " is running and also controls " + hit[0].Scope + ".\n\nIf both set the same fan, its speed jumps back and forth. Close that program first" + (hit[0].Hint.Length > 0 ? ", " + hit[0].Hint : "") + ".\n\nSwitch the curve on anyway?",
                    "Brick Studio - another fan program", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) { FanScanClashes(); return; }
        }
        AppHost.Fans.PeriodMs = fanPeriod;
        foreach (FanConfig c in fanEdits.Values) AppHost.Fans.Set(c);
        if (AppHost.SaveFans != null) AppHost.SaveFans();
        fanDirty = false; fanState.Text = "Applied"; fanState.Foreground = Matcha;
        FanFillList();
    }
}
