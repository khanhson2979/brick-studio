// Brick Studio - the Windows scene editor (WPF shell). The scene engine, telemetry, USB transport and
// device renderer are untouched: this window only edits the scene document and shows frames rendered
// by the production renderer (scenehost.exe).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;

partial class StudioWindow : Window
{
    // ---- palette (PLAN K - Industrial Precision)
    public static readonly Brush Bg0 = Hex("151715"), Bg1 = Hex("202320"), BgRail = Hex("1A1D1A"), Bg2 = Hex("272B27"), Bg3 = Hex("2E332E"),
        Line = Hex("2A2F2A"), Line2 = Hex("343934"), Ink = Hex("E8E6DD"), Soft = Hex("C9CCC4"), Titan = Hex("858B87"), Dim = Hex("9BA19D"), Faint = Hex("5E645F"),
        Matcha = Hex("C3D2A5"), MatchaInk = Hex("1B1F1A"), Warn = Hex("D98C5F"), FieldBg = Hex("171A17");
    public static Brush Hex(string h)
    {
        try { SolidColorBrush b = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#" + h)); b.Freeze(); return b; }
        catch { return Brushes.Magenta; }
    }
    public static FontFamily Ui, Head, Mono;

    // ---- document state
    SceneDoc doc = new SceneDoc();
    string sceneDir;
    readonly Stack<string> undo = new Stack<string>(), redo = new Stack<string>();
    string committed = "";
    bool unsaved;

    // ---- preview
    readonly StageView stage = new StageView();
    readonly TimelineBar timeline = new TimelineBar();
    readonly DispatcherTimer tick = new DispatcherTimer(DispatcherPriority.Render);
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly object gate = new object();
    readonly AutoResetEvent wake = new AutoResetEvent(false);
    class Job { public string Dir, Text, Tel; public double T, Dt; public int Screen, Go; public bool Free; }
    int trPhase, trGo; double trUntil;      // preview of a change of screen: 1 going to the next screen, 2 resting there, 3 coming back
    Job pending; bool inFlight, closing, dirty = true, playing = true, liveMode;
    double previewTime, lastTick, lastRenderT, easeUntil, lastTelCheck;
    string telLine; int animFrames, animMs; string renderError;
    bool syncPending; double lastSync; bool liveSync;
    double lastDevicePoll = -10;

    // ---- chrome widgets that change at run time
    TextBox titleBox; TextBlock savedLabel, devText, zoomText, timeText, frameText, fpsText, syncText, telText, toastText, hintText;
    Border devDot, telPill, telDot, toast, busy; TextBlock busyText;
    ButtonBase undoBtn, redoBtn, playBtn2; ToggleButton snapBtn; CheckBox liveSyncSwitch;
    RadioButton segSample, segLive;
    Grid root;
    ContentControl libHost, inspHost;

    public StudioWindow()
    {
        LoadFonts();
        Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(StudioTheme.Xaml));
        Title = "Brick Studio"; Width = 1440; Height = 900; MinWidth = 1120; MinHeight = 700;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Bg0; Foreground = Ink; FontFamily = Ui; FontSize = 13;
        UseLayoutRounding = true; SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        WindowChrome wc = new WindowChrome(); wc.CaptionHeight = 40; wc.ResizeBorderThickness = new Thickness(6); wc.GlassFrameThickness = new Thickness(0); wc.CornerRadius = new CornerRadius(0); wc.UseAeroCaptionButtons = false;
        WindowChrome.SetWindowChrome(this, wc);
        try { using (System.Drawing.Icon ic = System.Drawing.Icon.ExtractAssociatedIcon(Process.GetCurrentProcess().MainModule.FileName)) Icon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(ic.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); } catch { }

        BuildShell();
        StateChanged += delegate { root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0); };
        PreviewKeyDown += OnKey;
        Closing += delegate { closing = true; tick.Stop(); try { if (sceneDir != null && !noSaveOnClose) SaveScene(false); } catch { } wake.Set(); };

        stage.SelectionChanged += delegate { OnSelection(); };
        stage.Changing += delegate { RefreshTransformFields(); Dirty(); };
        stage.Committed += delegate { ResizeImageIfNeeded(); Commit(); RebuildInspector(); };
        stage.ZoomChanged += delegate { UpdateZoomText(); };
        stage.ContextRequested += delegate(Point p) { ShowLayerMenu(stage); };
        stage.PictureMoved += delegate { RasterBackdrop(stage.Sel); Commit(); RebuildInspector(); };
        timeline.Scrub += delegate(double f) { if (animMs > 0) { previewTime = f * animMs / 1000.0; SetPlaying(false); Dirty(); } };

        liveMode = SceneOps.LiveLine() != null;
        (liveMode ? segLive : segSample).IsChecked = true;

        string last = SceneOps.ReadLast();
        if (last != null && File.Exists(Path.Combine(SceneOps.SceneRoot, last, "scene.json"))) OpenScene(last);
        else { NewScene(UniqueName("PLAN K")); string nm0 = doc.Name; doc = PlanKDoc(0); doc.Name = nm0; committed = doc.ToJson(); SceneOps.Save(sceneDir, doc); AfterDocChange(); RebuildInspector(); }   // first run starts from the default theme, not an empty canvas
        ShowLayers(false);

        Thread th = new Thread(RenderLoop); th.IsBackground = true; th.Name = "scene-preview"; th.Start();
        tick.Interval = TimeSpan.FromMilliseconds(33);
        tick.Tick += delegate { Ticks++; try { Tick(); string z = Math.Round(stage.Scale * 100) + "%"; if (zoomText.Text != z) zoomText.Text = z; } catch (Exception e) { LastError = e.ToString(); } };
        tick.Start();
        HookDrop();
        Loaded += delegate { BuildThumbs(); };
    }

    public static void LoadFonts()
    {
        if (Ui != null) return;
        string dir = SceneOps.UiFontDir;
        if (Directory.Exists(dir))
        {
            Uri u = new Uri(dir.TrimEnd('\\') + "\\");
            Ui = new FontFamily(u, "./#Inter, Segoe UI");
            // the static Space Grotesk files register under the family name of their lightest named instance
            Head = new FontFamily(u, "./#Space Grotesk, ./#Space Grotesk Light, Segoe UI");
            Mono = new FontFamily(u, "./#IBM Plex Mono, Consolas");
        }
        else { Ui = new FontFamily("Segoe UI"); Head = new FontFamily("Segoe UI Semibold"); Mono = new FontFamily("Consolas"); }
        StageView.Mono = new Typeface(Mono, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
    }

    // ================================================================ small builders
    public static TextBlock T(string s, double size, Brush c) { TextBlock t = new TextBlock(); t.Text = s; t.FontSize = size; t.Foreground = c; t.VerticalAlignment = VerticalAlignment.Center; return t; }
    public static TextBlock TM(string s, double size, Brush c) { TextBlock t = T(s, size, c); t.FontFamily = Mono; return t; }
    public static TextBlock TH(string s, double size, Brush c) { TextBlock t = T(s, size, c); t.FontFamily = Head; t.FontWeight = FontWeights.SemiBold; return t; }
    public static TextBlock Caps(string s) { TextBlock t = T(s.ToUpperInvariant(), 11, Titan); t.FontWeight = FontWeights.Medium; return t; }
    Style S(string key) { return (Style)FindResource(key); }
    static StackPanel HStack(params UIElement[] kids) { StackPanel p = new StackPanel(); p.Orientation = Orientation.Horizontal; foreach (UIElement k in kids) p.Children.Add(k); return p; }
    static T M<T>(T e, double l, double t, double r, double b) where T : FrameworkElement { e.Margin = new Thickness(l, t, r, b); return e; }

    Button Btn(string icon, string text, string tip, Action act)
    {
        Button b = new Button(); b.Style = S("Ghost");
        StackPanel p = new StackPanel(); p.Orientation = Orientation.Horizontal;
        if (icon != null) p.Children.Add(new Ico(icon, 16));
        if (text != null) p.Children.Add(M(T(text, 13, null), icon != null ? 7 : 0, 0, 0, 0));
        foreach (UIElement k in p.Children) { TextBlock tb = k as TextBlock; if (tb != null) tb.ClearValue(TextBlock.ForegroundProperty); }
        b.Content = p;
        if (text == null) { b.Width = 32; b.Padding = new Thickness(0); }
        if (tip != null) b.ToolTip = tip;
        b.Click += delegate { act(); };
        WindowChrome.SetIsHitTestVisibleInChrome(b, true);
        return b;
    }
    static Border VSep() { Border s = new Border(); s.Width = 1; s.Height = 20; s.Background = Line2; s.Margin = new Thickness(8, 0, 8, 0); return s; }

    // ================================================================ shell
    void BuildShell()
    {
        root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Content = root;

        // ---- title bar
        Border tb = new Border(); tb.Background = BgRail; tb.BorderBrush = Line; tb.BorderThickness = new Thickness(0, 0, 0, 1);
        DockPanel td = new DockPanel(); tb.Child = td;
        StackPanel wbtns = new StackPanel(); wbtns.Orientation = Orientation.Horizontal; DockPanel.SetDock(wbtns, Dock.Right);
        wbtns.Children.Add(WinBtn("minus", delegate { WindowState = WindowState.Minimized; }, false));
        wbtns.Children.Add(WinBtn("square", delegate { WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; }, false));
        wbtns.Children.Add(WinBtn("x", delegate { Close(); }, true));
        td.Children.Add(wbtns);

        // device status (click: device menu)
        Button dev = new Button(); dev.Style = S("Ghost"); dev.Height = 24; dev.Padding = new Thickness(10, 0, 10, 0); dev.Margin = new Thickness(0, 0, 8, 0);
        devDot = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Background = Faint, VerticalAlignment = VerticalAlignment.Center };
        devText = T("Looking for Brick", 12, Soft);
        dev.Content = HStack(devDot, M(devText, 8, 0, 0, 0));
        dev.ToolTip = "Device status and actions";
        dev.Click += delegate { Nav("device"); };
        WindowChrome.SetIsHitTestVisibleInChrome(dev, true);
        DockPanel.SetDock(dev, Dock.Right); td.Children.Add(dev);

        StackPanel left = new StackPanel(); left.Orientation = Orientation.Horizontal; left.Margin = new Thickness(14, 0, 0, 0);
        Ico mark = new Ico("monitor", 17, 2); mark.SetValue(Ico.ForegroundProperty, Matcha);
        left.Children.Add(mark);
        left.Children.Add(M(TH("Brick Studio", 13, Ink), 10, 0, 0, 0));
        left.Children.Add(BuildNav());
        StackPanel crumb = new StackPanel(); crumb.Orientation = Orientation.Horizontal; studioCrumb = crumb;
        left.Children.Add(crumb);
        crumb.Children.Add(M(T("/", 13, Faint), 14, 0, 4, 0));
        titleBox = new TextBox(); titleBox.Style = S("TitleField"); titleBox.FontWeight = FontWeights.Medium; titleBox.MinWidth = 60; titleBox.MaxWidth = 320; titleBox.MaxLength = 40;
        titleBox.ToolTip = "Rename this scene";
        titleBox.KeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Enter) { stage.Focus(); e.Handled = true; } else if (e.Key == Key.Escape) { titleBox.Text = doc.Name; stage.Focus(); e.Handled = true; } };
        titleBox.LostKeyboardFocus += delegate { RenameScene(titleBox.Text); };
        WindowChrome.SetIsHitTestVisibleInChrome(titleBox, true);
        crumb.Children.Add(titleBox);
        savedLabel = T("Saved", 12, Titan); crumb.Children.Add(M(savedLabel, 8, 0, 0, 0));
        td.Children.Add(left);
        Grid.SetRow(tb, 0); root.Children.Add(tb);

        // ---- toolbar
        Border bar = new Border(); bar.Background = Bg1; bar.BorderBrush = Line; bar.BorderThickness = new Thickness(0, 0, 0, 1); bar.Padding = new Thickness(12, 0, 12, 0);
        DockPanel bd = new DockPanel(); bar.Child = bd;
        StackPanel right = new StackPanel(); right.Orientation = Orientation.Horizontal; DockPanel.SetDock(right, Dock.Right);
        Border seg = new Border(); seg.Background = FieldBg; seg.CornerRadius = new CornerRadius(7); seg.Padding = new Thickness(3); seg.Height = 32;
        segSample = SegItem("Sample data", "tel", delegate { liveMode = false; telLine = null; Dirty(); });
        segLive = SegItem("Live telemetry", "tel", delegate { liveMode = true; telLine = null; Dirty(); });
        segSample.ToolTip = "Preview with fixed sample numbers"; segLive.ToolTip = "Preview with this PC's real sensors (needs Brick Studio running in the tray)";
        seg.Child = HStack(segSample, segLive);
        right.Children.Add(seg);
        liveSyncSwitch = new CheckBox(); liveSyncSwitch.Style = S("Switch"); liveSyncSwitch.Content = "Live sync"; liveSyncSwitch.Margin = new Thickness(16, 0, 16, 0); liveSyncSwitch.VerticalAlignment = VerticalAlignment.Center;
        liveSyncSwitch.ToolTip = "Push every change to the Brick automatically";
        liveSyncSwitch.Checked += delegate { liveSync = true; syncPending = true; }; liveSyncSwitch.Unchecked += delegate { liveSync = false; };
        right.Children.Add(liveSyncSwitch);
        Button apply = new Button(); apply.Style = S("Primary");
        apply.Content = HStack(new Ico("send", 15, 2), M(new TextBlock { Text = "Apply to Brick", VerticalAlignment = VerticalAlignment.Center }, 8, 0, 0, 0));
        apply.ToolTip = "Save and push this scene to the Brick (Ctrl+Enter)"; apply.Click += delegate { ApplyToBrick(); };
        right.Children.Add(apply);
        bd.Children.Add(right);

        StackPanel tl = new StackPanel(); tl.Orientation = Orientation.Horizontal;
        tl.Children.Add(Btn("file-plus", "New", "New theme from a template (Ctrl+N)", delegate { Nav("templates"); }));
        tl.Children.Add(Btn("folder-open", "Open", "Your saved themes (Ctrl+O)", delegate { Nav("templates"); }));
        tl.Children.Add(Btn("save", "Save", "Save (Ctrl+S)", delegate { SaveScene(true); }));
        tl.Children.Add(VSep());
        undoBtn = Btn("undo-2", null, "Undo (Ctrl+Z)", delegate { Undo(); }); redoBtn = Btn("redo-2", null, "Redo (Ctrl+Y)", delegate { Redo(); });
        tl.Children.Add(undoBtn); tl.Children.Add(redoBtn);
        tl.Children.Add(VSep());
        Border zb = new Border(); zb.Background = Bg2; zb.CornerRadius = new CornerRadius(6); zb.Height = 32;
        zoomText = TM("Fit", 12, Ink); zoomText.Width = 46; zoomText.TextAlignment = TextAlignment.Center;
        zb.Child = HStack(Btn("minus", null, "Zoom out (Ctrl+-)", delegate { stage.ZoomBy(1 / 1.25, Centre()); }), zoomText, Btn("plus", null, "Zoom in (Ctrl++)", delegate { stage.ZoomBy(1.25, Centre()); }));
        tl.Children.Add(zb);
        tl.Children.Add(M(Btn("maximize", "Fit", "Fit the canvas to the window (Ctrl+0)", delegate { stage.SetZoom(0); }), 4, 0, 0, 0));
        zoomText.ToolTip = "Canvas zoom - Ctrl+1 shows actual device pixels";
        tl.Children.Add(VSep());
        snapBtn = new ToggleButton(); snapBtn.Style = S("IconToggle"); snapBtn.Content = new Ico("grid-3x3", 16); snapBtn.IsChecked = true;
        snapBtn.ToolTip = "Snap to the 8 px grid (hold Alt to move freely)";
        snapBtn.Checked += delegate { stage.SnapOn = true; }; snapBtn.Unchecked += delegate { stage.SnapOn = false; };
        tl.Children.Add(snapBtn);
        bd.Children.Add(tl);          // playback lives in the timeline; Space still toggles it
        Grid.SetRow(bar, 1); root.Children.Add(bar);
        pageHost = new Border(); pageHost.Background = Bg1; pageHost.Visibility = Visibility.Collapsed;
        Grid.SetRow(pageHost, 1); Grid.SetRowSpan(pageHost, 2); Panel.SetZIndex(pageHost, 50); root.Children.Add(pageHost);

        // ---- body
        Grid body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(288), MinWidth = 232, MaxWidth = 460 });      // layers
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 360 });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300), MinWidth = 264, MaxWidth = 460 });      // inspector
        Grid.SetRow(body, 2); root.Children.Add(body);

        // library
        Border lib = new Border(); lib.Background = Bg1; lib.BorderBrush = Line; lib.BorderThickness = new Thickness(0, 0, 1, 0);
        libHost = new ContentControl(); libHost.Focusable = false; lib.Child = libHost;
        Grid.SetColumn(lib, 0); body.Children.Add(lib);
        GridSplitter s1 = new GridSplitter(); s1.Style = S("Split"); s1.Width = 5; s1.HorizontalAlignment = HorizontalAlignment.Right; s1.Margin = new Thickness(0, 0, -2, 0); s1.ResizeBehavior = GridResizeBehavior.CurrentAndNext;
        Grid.SetColumn(s1, 0); Panel.SetZIndex(s1, 5); body.Children.Add(s1);

        // centre
        Grid centre = new Grid();
        centre.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 200 });
        centre.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = 44, MaxHeight = 280 });
        Grid stageG = new Grid(); stageG.ClipToBounds = true;
        stageG.Children.Add(stage);
        TextBlock dims = TM("1024 × 768 · Brick Pro", 11, Titan); dims.HorizontalAlignment = HorizontalAlignment.Left; dims.VerticalAlignment = VerticalAlignment.Top; dims.Margin = new Thickness(16, 12, 0, 0); dims.IsHitTestVisible = false;
        stageG.Children.Add(dims);
        telPill = new Border(); telPill.Background = Hex("232823"); telPill.CornerRadius = new CornerRadius(11); telPill.Height = 22; telPill.Padding = new Thickness(9, 0, 10, 0);
        telPill.HorizontalAlignment = HorizontalAlignment.Right; telPill.VerticalAlignment = VerticalAlignment.Top; telPill.Margin = new Thickness(0, 10, 16, 0); telPill.IsHitTestVisible = false;
        telDot = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Background = Matcha, VerticalAlignment = VerticalAlignment.Center };
        telText = T("", 11, Matcha); telText.FontWeight = FontWeights.Medium;
        telPill.Child = HStack(telDot, M(telText, 7, 0, 0, 0));
        stageG.Children.Add(telPill);
        // first-run guide: connect -> install the app -> then edit and apply
        setupBar = new Border(); setupBar.Background = Hex("262A26"); setupBar.BorderBrush = Hex("3F453F"); setupBar.BorderThickness = new Thickness(1); setupBar.CornerRadius = new CornerRadius(8); setupBar.Padding = new Thickness(14, 6, 6, 6); setupBar.Height = 40;
        setupBar.HorizontalAlignment = HorizontalAlignment.Center; setupBar.VerticalAlignment = VerticalAlignment.Top; setupBar.Margin = new Thickness(0, 44, 0, 0); setupBar.Visibility = Visibility.Collapsed;
        setupText = T("", 13, Ink);
        setupBtn = new Button(); setupBtn.Style = S("Primary"); setupBtn.Height = 28; setupBtn.Margin = new Thickness(14, 0, 0, 0); setupBtn.Content = new TextBlock { Text = "Install app", VerticalAlignment = VerticalAlignment.Center };
        setupBtn.Click += delegate { InstallApp(); };
        setupBar.Child = HStack(setupText, setupBtn, new Border { Width = 8 });
        Panel.SetZIndex(setupBar, 4); stageG.Children.Add(setupBar);
        hintText = T("", 12, Faint); hintText.HorizontalAlignment = HorizontalAlignment.Center; hintText.VerticalAlignment = VerticalAlignment.Bottom; hintText.Margin = new Thickness(0, 0, 0, 12); hintText.IsHitTestVisible = false;
        stageG.Children.Add(hintText);
        toast = new Border(); toast.Background = Hex("0F110F"); toast.BorderBrush = Line2; toast.BorderThickness = new Thickness(1); toast.CornerRadius = new CornerRadius(8); toast.Padding = new Thickness(14, 8, 14, 8);
        toast.HorizontalAlignment = HorizontalAlignment.Center; toast.VerticalAlignment = VerticalAlignment.Bottom; toast.Margin = new Thickness(0, 0, 0, 36); toast.Opacity = 0; toast.IsHitTestVisible = false;
        toastText = T("", 13, Ink); toast.Child = toastText;
        Grid.SetRow(toast, 1); Grid.SetRowSpan(toast, 2); Panel.SetZIndex(toast, 70); root.Children.Add(toast);
        busy = new Border(); busy.Background = new SolidColorBrush(Color.FromArgb(200, 0x15, 0x17, 0x15)); busy.Visibility = Visibility.Collapsed;
        busyText = T("", 14, Ink); busyText.HorizontalAlignment = HorizontalAlignment.Center; busy.Child = busyText;
        Grid.SetRow(busy, 1); Grid.SetRowSpan(busy, 2); Panel.SetZIndex(busy, 60); root.Children.Add(busy);
        Grid.SetRow(stageG, 0); centre.Children.Add(stageG);

        // timeline
        Border tlb = new Border(); tlb.Background = Bg1; tlb.BorderBrush = Line; tlb.BorderThickness = new Thickness(0, 1, 0, 0); tlb.Padding = new Thickness(16, 10, 16, 12);
        DockPanel tld = new DockPanel(); tlb.Child = tld;
        DockPanel trow = new DockPanel(); DockPanel.SetDock(trow, Dock.Top); trow.Height = 28; trow.Margin = new Thickness(0, 0, 0, 10);
        syncText = T("Not applied to the Brick yet", 12, Titan); DockPanel.SetDock(syncText, Dock.Right); trow.Children.Add(syncText);
        playBtn2 = Btn("pause", null, "Play / pause (Space)", delegate { SetPlaying(!playing); }); playBtn2.Width = 28; playBtn2.Height = 28; playBtn2.Background = Bg2;
        timeText = TM("00:00.00", 12, Ink); frameText = T("", 12, Titan); fpsText = T("", 12, Titan);
        trow.Children.Add(HStack(playBtn2, M(timeText, 12, 0, 0, 0), M(frameText, 14, 0, 0, 0), M(fpsText, 14, 0, 0, 0)));
        ScrollViewer ssv = new ScrollViewer(); ssv.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto; ssv.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled; ssv.Margin = new Thickness(0, 0, 0, 10);
        screenStrip = new StackPanel(); screenStrip.Orientation = Orientation.Horizontal; ssv.Content = screenStrip;
        DockPanel.SetDock(ssv, Dock.Top); tld.Children.Add(ssv);
        trow.Margin = new Thickness(0);
        tld.Children.Add(trow);
        timeline.Height = 20; timeline.Margin = new Thickness(0, 10, 0, 0);
        tld.Children.Add(timeline);
        Grid.SetRow(tlb, 1); centre.Children.Add(tlb);
        GridSplitter s3 = new GridSplitter(); s3.Style = S("Split"); s3.Height = 5; s3.HorizontalAlignment = HorizontalAlignment.Stretch; s3.VerticalAlignment = VerticalAlignment.Top; s3.Margin = new Thickness(0, -2, 0, 0); s3.ResizeDirection = GridResizeDirection.Rows; s3.ResizeBehavior = GridResizeBehavior.PreviousAndCurrent;
        Grid.SetRow(s3, 1); Panel.SetZIndex(s3, 5); centre.Children.Add(s3);
        Grid.SetColumn(centre, 1); body.Children.Add(centre);

        // inspector
        Border insp = new Border(); insp.Background = Bg1; insp.BorderBrush = Line; insp.BorderThickness = new Thickness(1, 0, 0, 0);
        inspHost = new ContentControl(); inspHost.Focusable = false; insp.Child = inspHost;
        Grid.SetColumn(insp, 2); body.Children.Add(insp);
        GridSplitter s2 = new GridSplitter(); s2.Style = S("Split"); s2.Width = 5; s2.HorizontalAlignment = HorizontalAlignment.Left; s2.Margin = new Thickness(-2, 0, 0, 0); s2.ResizeBehavior = GridResizeBehavior.PreviousAndCurrent;
        Grid.SetColumn(s2, 3); Panel.SetZIndex(s2, 5); body.Children.Add(s2);
    }

    Button WinBtn(string icon, Action a, bool close)
    {
        Button b = new Button(); b.Style = S("WinBtn"); b.Content = new Ico(icon, icon == "square" ? 12 : 15, 1.6);
        if (close) b.Background = Hex("C42B1C");
        b.Click += delegate { a(); };
        WindowChrome.SetIsHitTestVisibleInChrome(b, true);
        return b;
    }
    RadioButton SegItem(string text, string group, Action act)
    {
        RadioButton r = new RadioButton(); r.Style = S("Seg"); r.GroupName = group + GetHashCode();
        r.Content = new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        r.Click += delegate { act(); };
        return r;
    }
    public MenuItem MI(string text, string gesture, Action act)
    {
        MenuItem m = new MenuItem(); m.Header = text; if (gesture != null) m.InputGestureText = gesture;
        m.Click += delegate { act(); };
        return m;
    }
    bool hasMotion, installing; Border setupBar; TextBlock setupText; Button setupBtn;
    void InstallApp()
    {
        installing = true; setupBar.Visibility = Visibility.Collapsed;
        RunDevice(delegate
        {
            try { string r = AdbTool.InstallPak(); if (r != AdbTool.InstalledText) return "Install failed: " + r; AdbTool.OpenOnBrick(); return "App installed on the Brick"; }
            finally { installing = false; lastDevicePoll = 0; }
        });
    }
    Point Centre() { return new Point(stage.ActualWidth / 2, stage.ActualHeight / 2); }
    void UpdateZoomText() { zoomText.Text = Math.Round(stage.Scale * 100) + "%"; }

    // (re)builds the Layers panel on the left - the only panel Studio has
    public void ShowLayers(bool animate)
    {
        layerList = null;
        FrameworkElement panel = LayersPanel();
        libHost.Content = panel;
        if (!animate) return;
        TranslateTransform pt = new TranslateTransform(-8, 0); panel.RenderTransform = pt;
        pt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-8, 0, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
    }

    public void Toast(string msg)
    {
        toastText.Text = msg;
        DoubleAnimationUsingKeyFrames a = new DoubleAnimationUsingKeyFrames();
        a.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(140))));
        a.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2600))));
        a.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(3000))));
        toast.BeginAnimation(OpacityProperty, a);
    }
    void Busy(string msg) { busyText.Text = msg ?? ""; busy.Visibility = msg == null ? Visibility.Collapsed : Visibility.Visible; }
    public static void Pump(int ms)
    {
        DispatcherFrame f = new DispatcherFrame();
        DispatcherTimer t = new DispatcherTimer(DispatcherPriority.Background); t.Interval = TimeSpan.FromMilliseconds(ms);
        t.Tick += delegate { t.Stop(); f.Continue = false; };
        t.Start(); Dispatcher.PushFrame(f);
    }

    // ================================================================ scenes
    void MarkUnsaved(bool u) { unsaved = u; savedLabel.Text = u ? "Edited" : "Saved"; savedLabel.Foreground = u ? Warn : Titan; }
    void AfterDocChange()
    {
        stage.Doc = doc;
        animFrames = 0; animMs = 0;
        foreach (SceneLayer l in doc.Layers) if (l.Type == "anim" && l.Visible) { SceneOps.AnimInfo(Path.Combine(sceneDir, l.Asset), out animFrames, out animMs); break; }
        hasMotion = doc.Layers.Exists(delegate(SceneLayer q) { return q.Visible && q.Type == "image" && q.Fx != null && q.Fx != "none"; });
        timeline.Frames = animFrames; timeline.Visibility = animFrames > 1 ? Visibility.Visible : Visibility.Collapsed;
        RefreshScreenStrip();
        frameText.Text = animFrames > 0 ? "" : "No animated layer in this scene";
        fpsText.Text = animFrames > 0 && animMs > 0 ? (animFrames * 1000.0 / animMs).ToString("0.#", CultureInfo.InvariantCulture) + " fps · " + animFrames + " frames" : "";
        playBtn2.IsEnabled = animFrames > 1;
        RenderOptions.SetBitmapScalingMode(stage, playing && animFrames > 1 ? BitmapScalingMode.Linear : BitmapScalingMode.HighQuality);
        undoBtn.IsEnabled = undo.Count > 0; redoBtn.IsEnabled = redo.Count > 0;
        hintText.Text = doc.Layers.Count == 0 && !doc.Dashboard ? "Blank scene · press New to pick a template, add a wallpaper or drag a widget onto the canvas" : "";
        RefreshLayers();
        Dirty();
    }

    string UniqueName(string baseName)
    {
        string n = baseName; int i = 2;
        while (Directory.Exists(Path.Combine(SceneOps.SceneRoot, n))) n = baseName + " " + i++;
        return n;
    }

    public void NewScene(string name)
    {
        if (sceneDir != null) SaveScene(false);
        if (name == null) name = UniqueName("Scene " + (Directory.Exists(SceneOps.SceneRoot) ? Directory.GetDirectories(SceneOps.SceneRoot).Length + 1 : 1));
        name = SceneOps.Safe(name);
        doc = new SceneDoc(); doc.Name = name;
        sceneDir = Path.Combine(SceneOps.SceneRoot, name);
        Directory.CreateDirectory(sceneDir);
        undo.Clear(); redo.Clear(); committed = doc.ToJson();
        stage.Select(null, false); titleBox.Text = name;
        SceneOps.Save(sceneDir, doc); SceneOps.WriteLast(name); MarkUnsaved(false);
        AfterDocChange(); RebuildInspector();
        Toast("Blank scene created");
    }

    public void OpenScene(string name)
    {
        string dir = Path.Combine(SceneOps.SceneRoot, name);
        SceneDoc d;
        try { d = SceneDoc.FromJson(File.ReadAllText(Path.Combine(dir, "scene.json"))); }
        catch (Exception e) { Toast("Could not open " + name + ": " + e.Message); return; }
        if (sceneDir != null && sceneDir != dir) SaveScene(false);
        doc = d; doc.Name = name; sceneDir = dir;
        undo.Clear(); redo.Clear(); committed = doc.ToJson();
        stage.Select(null, false); titleBox.Text = name;
        SceneOps.WriteLast(name); MarkUnsaved(false);
        screenThumbs.Clear(); AfterDocChange(); RebuildInspector();
        if (doc.Screens.Count > 1) BuildScreenThumbs();      // the strip shows every screen, not only the one on the canvas
    }

    public void SaveScene(bool notify)
    {
        if (sceneDir == null) return;
        SceneOps.Save(sceneDir, doc);
        try
        {
            BitmapSource f = stage.Frame;
            if (f != null)
            {
                TransformedBitmap tbm = new TransformedBitmap(f, new ScaleTransform(0.3125, 0.3125));
                PngBitmapEncoder enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(tbm));
                using (FileStream fs = File.Create(Path.Combine(sceneDir, "thumb.png"))) enc.Save(fs);
            }
        }
        catch { }
        SceneOps.WriteLast(doc.Name); MarkUnsaved(false);
        if (notify) Toast("Saved " + doc.Name);
    }

    void RenameScene(string to)
    {
        to = SceneOps.Safe(to);
        if (to == doc.Name || sceneDir == null) { titleBox.Text = doc.Name; return; }
        string dst = Path.Combine(SceneOps.SceneRoot, to);
        if (Directory.Exists(dst)) { Toast("A scene named " + to + " already exists"); titleBox.Text = doc.Name; return; }
        try
        {
            SaveScene(false);
            lock (gate) { pending = null; }
            WaitIdle();
            Directory.Move(sceneDir, dst);
            sceneDir = dst; doc.Name = to; titleBox.Text = to; committed = doc.ToJson();
            SceneOps.Save(sceneDir, doc); SceneOps.WriteLast(to);
            Dirty();
            Toast("Renamed to " + to);
        }
        catch (Exception e) { titleBox.Text = doc.Name; Toast("Could not rename: " + e.Message); }
    }

    void DuplicateScene(string name)
    {
        try
        {
            if (name == doc.Name) SaveScene(false);
            string to = UniqueName(name + " copy"), src = Path.Combine(SceneOps.SceneRoot, name), dst = Path.Combine(SceneOps.SceneRoot, to);
            Directory.CreateDirectory(dst);
            foreach (string f in Directory.GetFiles(src)) { string fn = Path.GetFileName(f); if (!fn.StartsWith("preview.")) File.Copy(f, Path.Combine(dst, fn), true); }
            OpenScene(to); SaveScene(false); ShowLayers(false);
            Toast("Duplicated as " + to);
        }
        catch (Exception e) { Toast("Could not duplicate: " + e.Message); }
    }

    // never deletes: the folder is moved to scenes\.trash so it can be restored by hand
    void TrashScene(string name)
    {
        try
        {
            if (name == doc.Name)
            {
                string other = null;
                foreach (string d in Directory.GetDirectories(SceneOps.SceneRoot)) { string n = Path.GetFileName(d); if (n != name && n != ".trash" && File.Exists(Path.Combine(d, "scene.json"))) { other = n; break; } }
                lock (gate) { pending = null; }
                WaitIdle(); sceneDir = null;
                if (other != null) OpenScene(other); else NewScene(UniqueName("Scene 1"));
            }
            string trash = Path.Combine(SceneOps.SceneRoot, ".trash"); Directory.CreateDirectory(trash);
            Directory.Move(Path.Combine(SceneOps.SceneRoot, name), Path.Combine(trash, name + " " + DateTime.Now.ToString("yyyyMMdd-HHmmss")));
            ShowLayers(false);
            Toast(name + " moved to the scenes\\.trash folder");
        }
        catch (Exception e) { Toast("Could not remove: " + e.Message); }
    }

    // ================================================================ undo / redo
    // every screen has its own backdrop; with "Same wallpaper on every screen" switched on the other screens
    // follow the one being edited
    void SyncBackdrops()
    {
        if (!doc.SharedBackdrop) { lastBackdrop = null; return; }
        SceneLayer b = doc.Layers.Find(delegate(SceneLayer q) { return q.Type == "wallpaper" || q.Type == "anim"; });
        foreach (SceneScreen s in doc.Screens)
        {
            if (s.Layers == doc.Layers) continue;
            SceneLayer o = s.Layers.Find(delegate(SceneLayer q) { return q.Type == "wallpaper" || q.Type == "anim"; });
            if (b == null) { if (o != null && lastBackdrop != null && o.Source == lastBackdrop) s.Layers.Remove(o); continue; }
            if (o == null) { o = Clone(b); s.Layers.Insert(0, o); }
            o.Type = b.Type; o.Source = b.Source; o.Asset = b.Asset; o.Name = b.Name; o.Fit = b.Fit; o.Zoom = b.Zoom; o.PanX = b.PanX; o.PanY = b.PanY; o.Scrim = b.Scrim; o.Opacity = b.Opacity; o.Visible = b.Visible; o.Locked = b.Locked;
            o.X = b.X; o.Y = b.Y; o.W = b.W; o.H = b.H;
        }
        lastBackdrop = b == null ? null : b.Source;
    }
    string lastBackdrop;

    public void Commit()
    {
        SyncBackdrops();
        string now = doc.ToJson();
        if (now == committed) return;
        undo.Push(committed); redo.Clear(); committed = now;
        MarkUnsaved(true);
        if (liveSync) syncPending = true;
        AfterDocChange();
    }
    void Restore(string json)
    {
        string selId = stage.Sel == null ? null : stage.Sel.Id, name = doc.Name;
        doc = SceneDoc.FromJson(json); doc.Name = name; committed = json;
        stage.Doc = doc;
        stage.Select(doc.Layers.Find(delegate(SceneLayer l) { return l.Id == selId; }), false);
        MarkUnsaved(true); if (liveSync) syncPending = true;
        AfterDocChange(); RebuildInspector();
    }
    public void Undo() { if (undo.Count == 0) return; redo.Push(doc.ToJson()); Restore(undo.Pop()); Toast("Undo"); }
    public void Redo() { if (redo.Count == 0) return; undo.Push(doc.ToJson()); Restore(redo.Pop()); Toast("Redo"); }

    // ================================================================ layers
    void OnSelection() { RefreshLayers(); RebuildInspector(); }
    public void SelectLayer(SceneLayer l) { stage.Select(l, false); OnSelection(); }
    public void MoveLayer(int dir)
    {
        SceneLayer s = stage.Sel; if (s == null) return;
        int i = doc.Layers.IndexOf(s), j = i + dir;
        if (j < 0 || j >= doc.Layers.Count) return;
        doc.Layers.RemoveAt(i); doc.Layers.Insert(j, s);
        Commit();
    }
    void MoveLayerTo(SceneLayer s, int index)
    {
        int i = doc.Layers.IndexOf(s); if (i < 0) return;
        doc.Layers.RemoveAt(i);
        if (index > doc.Layers.Count) index = doc.Layers.Count; if (index < 0) index = 0;
        doc.Layers.Insert(index, s);
        Commit();
    }
    void Duplicate()
    {
        SceneLayer s = stage.Sel; if (s == null || s.Type == "wallpaper" || s.Type == "anim") return;
        JavaScriptSerializer js = new JavaScriptSerializer();
        SceneLayer c = js.Deserialize<SceneLayer>(js.Serialize(s));
        c.Id = Guid.NewGuid().ToString("N").Substring(0, 8); c.X += 24; c.Y += 24; c.Name = s.Name + " copy";
        doc.Layers.Insert(doc.Layers.IndexOf(s) + 1, c);
        stage.Select(c, false); Commit(); RebuildInspector();
    }
    void DeleteSel()
    {
        SceneLayer s = stage.Sel; if (s == null) return;
        doc.Layers.Remove(s); stage.Select(null, false);
        Commit(); RebuildInspector();
    }
    void AlignSel(int how)       // 0 centre horizontally, 1 centre vertically
    {
        SceneLayer s = stage.Sel; if (s == null || !StageView.Selectable(s)) return;
        if (how == 0) s.X = (SceneOps.CW - s.W) / 2; else s.Y = (SceneOps.CH - s.H) / 2;
        Commit(); RefreshTransformFields();
    }

    void ShowLayerMenu(UIElement target)
    {
        SceneLayer s = stage.Sel; if (s == null) return;
        ContextMenu m = new ContextMenu();
        if (StageView.Selectable(s))
        {
            m.Items.Add(MI("Copy", "Ctrl+C", delegate { CopySel(); }));
            if (clipLayer != null) m.Items.Add(MI("Paste", "Ctrl+V", delegate { PasteLayer(); }));
            m.Items.Add(MI("Duplicate", "Ctrl+D", delegate { Duplicate(); }));
            m.Items.Add(MI("Bring forward", "]", delegate { MoveLayer(1); }));
            m.Items.Add(MI("Send backward", "[", delegate { MoveLayer(-1); }));
            m.Items.Add(new Separator());
            m.Items.Add(MI("Centre horizontally", null, delegate { AlignSel(0); }));
            m.Items.Add(MI("Centre vertically", null, delegate { AlignSel(1); }));
            m.Items.Add(new Separator());
        }
        m.Items.Add(MI(s.Locked ? "Unlock" : "Lock", "Ctrl+L", delegate { s.Locked = !s.Locked; Commit(); RebuildInspector(); }));
        m.Items.Add(MI(s.Visible ? "Hide" : "Show", "Ctrl+H", delegate { s.Visible = !s.Visible; Commit(); }));
        m.Items.Add(MI("Delete", "Del", delegate { DeleteSel(); }));
        m.PlacementTarget = target; m.Placement = PlacementMode.MousePoint; m.IsOpen = true;
    }

    // ================================================================ widgets and assets
    public class Preset { public string Id, Group, Title, Kind, Sensor, Label, Unit; public int Fs, W, H, Dec; public double Max = 100; }
    public static readonly Preset[] Presets = {
        new Preset { Id = "v-cput", Group = "Big numbers", Title = "CPU temperature", Kind = "value", Sensor = "cput", Label = "CPU TEMP", Unit = "°C", Fs = 3, W = 300, H = 170 },
        new Preset { Id = "v-cpu", Group = "Big numbers", Title = "CPU load", Kind = "value", Sensor = "cpu", Label = "CPU", Unit = "%", Fs = 3, W = 300, H = 170 },
        new Preset { Id = "v-gpu", Group = "Big numbers", Title = "GPU load", Kind = "value", Sensor = "gpu", Label = "GPU", Unit = "%", Fs = 3, W = 300, H = 170 },
        new Preset { Id = "v-gput", Group = "Big numbers", Title = "GPU temperature", Kind = "value", Sensor = "gput", Label = "GPU TEMP", Unit = "°C", Fs = 3, W = 300, H = 170 },
        new Preset { Id = "v-gpuw", Group = "Big numbers", Title = "GPU power", Kind = "value", Sensor = "gpuw", Label = "GPU POWER", Unit = "W", Fs = 2, W = 300, H = 140 },
        new Preset { Id = "v-cpuw", Group = "Big numbers", Title = "CPU power", Kind = "value", Sensor = "cpuw", Label = "CPU POWER", Unit = "W", Fs = 2, W = 300, H = 140 },
        new Preset { Id = "v-sysw", Group = "Big numbers", Title = "Whole-PC power (estimate)", Kind = "value", Sensor = "sysw", Label = "PC POWER EST", Unit = "W", Fs = 2, W = 300, H = 140 },
        new Preset { Id = "v-pump", Group = "Big numbers", Title = "Pump speed", Kind = "value", Sensor = "pump", Label = "PUMP", Unit = "rpm", Fs = 2, W = 300, H = 140 },
        new Preset { Id = "v-wtemp", Group = "Big numbers", Title = "Coolant", Kind = "value", Sensor = "wtemp", Label = "COOLANT", Unit = "°C", Fs = 2, W = 300, H = 140, Dec = 1 },
        new Preset { Id = "v-cpuf", Group = "Big numbers", Title = "CPU clock", Kind = "value", Sensor = "cpuf", Label = "CLOCK", Unit = "GHz", Fs = 2, W = 300, H = 140, Dec = 2 },
        new Preset { Id = "g-cpu", Group = "Gauges", Title = "CPU gauge", Kind = "gauge", Sensor = "cpu", Label = "CPU", Unit = "%", Fs = 2, W = 240, H = 250 },
        new Preset { Id = "g-gpu", Group = "Gauges", Title = "GPU gauge", Kind = "gauge", Sensor = "gpu", Label = "GPU", Unit = "%", Fs = 2, W = 240, H = 250 },
        new Preset { Id = "g-cput", Group = "Gauges", Title = "CPU temp gauge", Kind = "gauge", Sensor = "cput", Label = "CPU TEMP", Unit = "°C", Fs = 2, W = 240, H = 250 },
        new Preset { Id = "g-ram", Group = "Gauges", Title = "Memory gauge", Kind = "gauge", Sensor = "ram", Label = "RAM", Unit = "%", Fs = 2, W = 240, H = 250 },
        new Preset { Id = "b-ram", Group = "Bars", Title = "Memory bar", Kind = "bar", Sensor = "ram", Label = "RAM", Unit = "%", Fs = 0, W = 420, H = 96 },
        new Preset { Id = "b-vram", Group = "Bars", Title = "VRAM bar", Kind = "bar", Sensor = "vram", Label = "VRAM", Unit = "%", Fs = 0, W = 420, H = 96 },
        new Preset { Id = "b-cpu", Group = "Bars", Title = "CPU bar", Kind = "bar", Sensor = "cpu", Label = "CPU", Unit = "%", Fs = 0, W = 420, H = 96 },
        new Preset { Id = "b-gpu", Group = "Bars", Title = "GPU bar", Kind = "bar", Sensor = "gpu", Label = "GPU", Unit = "%", Fs = 0, W = 420, H = 96 },
        new Preset { Id = "s-cpu", Group = "Graphs", Title = "CPU history", Kind = "spark", Sensor = "cpu", Label = "CPU", Unit = "%", Fs = 0, W = 440, H = 180 },
        new Preset { Id = "s-gpu", Group = "Graphs", Title = "GPU history", Kind = "spark", Sensor = "gpu", Label = "GPU", Unit = "%", Fs = 0, W = 440, H = 180 },
        new Preset { Id = "s-ram", Group = "Graphs", Title = "Memory history", Kind = "spark", Sensor = "ram", Label = "RAM", Unit = "%", Fs = 0, W = 440, H = 180 },
        new Preset { Id = "k-cpu", Group = "PLAN K blocks", Title = "CPU block", Kind = "sec", Sensor = "cpu", Label = "", Unit = "", Fs = 2, W = 432, H = 396 },
        new Preset { Id = "k-gpu", Group = "PLAN K blocks", Title = "GPU block", Kind = "sec", Sensor = "gpu", Label = "", Unit = "", Fs = 2, W = 432, H = 396 },
        new Preset { Id = "k-ram", Group = "PLAN K blocks", Title = "RAM block", Kind = "sec", Sensor = "ram", Label = "", Unit = "", Fs = 2, W = 432, H = 104 },
        new Preset { Id = "k-net", Group = "PLAN K blocks", Title = "Network block", Kind = "sec", Sensor = "net", Label = "", Unit = "", Fs = 2, W = 432, H = 48 },
        new Preset { Id = "k-drives", Group = "PLAN K blocks", Title = "Drives block", Kind = "sec", Sensor = "drives", Label = "", Unit = "", Fs = 2, W = 432, H = 250 },
        new Preset { Id = "k-pump", Group = "PLAN K blocks", Title = "Pump block", Kind = "sec", Sensor = "pump", Label = "", Unit = "", Fs = 2, W = 432, H = 296 },
        new Preset { Id = "k-coolant", Group = "PLAN K blocks", Title = "Coolant block", Kind = "sec", Sensor = "coolant", Label = "", Unit = "", Fs = 2, W = 432, H = 296 },
        new Preset { Id = "k-fans", Group = "PLAN K blocks", Title = "Fans block", Kind = "sec", Sensor = "fans", Label = "", Unit = "", Fs = 2, W = 432, H = 300 },
        new Preset { Id = "k-claude", Group = "PLAN K blocks", Title = "Claude usage", Kind = "sec", Sensor = "claude", Label = "", Unit = "", Fs = 2, W = 432, H = 270 },
        new Preset { Id = "k-power", Group = "PLAN K blocks", Title = "Power", Kind = "sec", Sensor = "power", Label = "", Unit = "", Fs = 2, W = 432, H = 296 },
        new Preset { Id = "k-custom", Group = "PLAN K blocks", Title = "Custom block (your own numbers)", Kind = "sec", Sensor = "custom", Label = "", Unit = "", Fs = 2, W = 432, H = 296 },
        new Preset { Id = "k-media", Group = "PLAN K blocks", Title = "Now playing", Kind = "sec", Sensor = "media", Label = "", Unit = "", Fs = 2, W = 944, H = 420 },
        new Preset { Id = "k-rule", Group = "PLAN K blocks", Title = "Divider", Kind = "sec", Sensor = "rule", Label = "", Unit = "", Fs = 2, W = 944, H = 12 },
        new Preset { Id = "t-clock", Group = "Text and time", Title = "Clock", Kind = "clock", Sensor = "", Label = "", Unit = "", Fs = 2, W = 300, H = 100 },
        new Preset { Id = "t-text", Group = "Text and time", Title = "Free text", Kind = "text", Sensor = "", Label = "", Unit = "", Fs = 2, W = 420, H = 100 },
    };
    static SceneLayer FromPreset(Preset p)
    {
        SceneLayer l = new SceneLayer();
        l.Type = "widget"; l.Kind = p.Kind; l.Sensor = p.Sensor; l.Label = p.Label; l.Unit = p.Unit; l.FontSize = p.Fs; l.W = p.W; l.H = p.H; l.Decimals = p.Dec; l.Max = p.Max;
        l.Name = p.Title;
        if (p.Kind == "text") l.Text = "YOUR TEXT";
        if (p.Kind == "clock" || p.Kind == "text" || p.Kind == "sec") l.Surface = "none";
        if (p.Kind == "sec") l.Label = "";
        if (p.Sensor == "cput" || p.Sensor == "gput") l.Max = 100;
        return l;
    }
    public SceneLayer AddPreset(string id, Point? at)
    {
        Preset p = Array.Find(Presets, delegate(Preset q) { return q.Id == id; });
        if (p == null) return null;
        SceneLayer l = FromPreset(p);
        if (at.HasValue) { l.X = (int)Math.Round((at.Value.X - l.W / 2.0) / 8) * 8; l.Y = (int)Math.Round((at.Value.Y - l.H / 2.0) / 8) * 8; }
        else { int n = doc.Layers.Count; l.X = 64 + (n % 6) * 32; l.Y = 64 + (n % 6) * 32; }
        l.X = Math.Max(0, Math.Min(SceneOps.CW - l.W, l.X)); l.Y = Math.Max(0, Math.Min(SceneOps.CH - l.H, l.Y));
        doc.Layers.Add(l);
        stage.Select(l, false); Commit(); RebuildInspector();
        return l;
    }

    static string LibraryCopy(string path, string kind)
    {
        string dir = Path.Combine(SceneOps.LibraryRoot, kind); Directory.CreateDirectory(dir);
        if (Path.GetFullPath(path).StartsWith(Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase)) return path;
        string dst = Path.Combine(dir, Path.GetFileName(path));
        if (!File.Exists(dst) || new FileInfo(dst).Length != new FileInfo(path).Length) File.Copy(path, dst, true);
        return dst;
    }

    // sets the scene backdrop from a picture, an animated GIF or a video loop
    public SceneLayer ImportBackdrop(string path)
    {
        try
        {
            path = LibraryCopy(PngIfNeeded(path), "wallpapers");
            bool video = AssetConv.IsVideo(path), anim = AssetConv.IsAnimated(path);
            SceneLayer l = new SceneLayer();
            l.Source = path; l.Name = Path.GetFileNameWithoutExtension(path); if (l.Name.Length > 28) l.Name = l.Name.Substring(0, 28);
            l.Type = anim ? "anim" : "wallpaper"; l.X = 0; l.Y = 0; l.W = SceneOps.CW; l.H = SceneOps.CH; l.Locked = true;
            l.Asset = "s_" + AssetConv.StableId(path, anim ? "pbv2" : "pbi") + (anim ? ".pbv" : ".pbimg");
            string dst = Path.Combine(sceneDir, l.Asset);
            if (!File.Exists(dst))
            {
                Busy("Preparing " + l.Name + " for the Brick...");
                Pump(30);
                if (video) AssetConv.VideoWallpaper(path, dst, 12, 8.0, delegate(int i, int n) { Busy("Converting video - frame " + i + " of " + n); });
                else if (anim) AssetConv.AnimatedWallpaper(path, dst, delegate(int i, int n) { if (i % 4 == 0) { Busy("Optimising animation - frame " + i + " of " + n); Pump(1); } });
                else AssetConv.Wallpaper(path, dst);
            }
            doc.Layers.RemoveAll(delegate(SceneLayer q) { return q.Type == "wallpaper" || q.Type == "anim"; });   // one backdrop per screen
            doc.Layers.Insert(0, l);
            previewTime = 0; SetPlaying(true);
            stage.Select(l, false); Commit(); RebuildInspector();
            return l;
        }
        catch (Exception e) { LastError = "import: " + e.Message; Toast("Could not import: " + e.Message); return null; }
        finally { Busy(null); }
    }

    public SceneLayer ImportImage(string path)
    {
        try
        {
            path = LibraryCopy(TrimIfNeeded(PngIfNeeded(path)), "logos");
            SceneLayer l = new SceneLayer();
            l.Source = path; l.Name = Path.GetFileNameWithoutExtension(path); if (l.Name.Length > 28) l.Name = l.Name.Substring(0, 28);
            l.Type = "image";
            int w, h; string tmp = Path.Combine(sceneDir, "s_probe.tmp");
            AssetConv.Picture(path, tmp, 0, 0, out w, out h);
            File.Delete(tmp);
            if (w > 360 || h > 300) { double sc = Math.Min(360.0 / w, 300.0 / h); w = (int)(w * sc); h = (int)(h * sc); }
            l.W = w; l.H = h; l.X = (SceneOps.CW - w) / 2; l.Y = (SceneOps.CH - h) / 2;
            RasterImage(l);
            doc.Layers.Add(l);
            stage.Select(l, false); Commit(); RebuildInspector();
            return l;
        }
        catch (Exception e) { Toast("Could not import: " + e.Message); return null; }
    }
    void RasterImage(SceneLayer l)
    {
        int w, h;
        bool tint = l.Tint != null && l.Tint.Length == 6;
        string mode = l.Scale == "crop" || l.Scale == "stretch" ? l.Scale : "fit";
        string asset = "s_" + AssetConv.StableId(l.Source, l.W + "x" + l.H + (mode == "fit" ? "" : mode) + (tint ? "t" + l.Tint : "") + (l.KeyBg ? "k" : "")) + ".pba";
        AssetConv.Picture(l.Source, Path.Combine(sceneDir, asset), l.W, l.H, mode, out w, out h);
        if (l.KeyBg) AssetConv.KeyBackground(Path.Combine(sceneDir, asset));
        if (tint) AssetConv.Tint(Path.Combine(sceneDir, asset), l.Tint);
        l.Asset = asset; l.W = w; l.H = h;
    }
    // a still wallpaper re-made with its current fill / zoom / pan
    void RasterBackdrop(SceneLayer l)
    {
        if (l == null || l.Type != "wallpaper" || !File.Exists(l.Source)) return;
        try
        {
            string asset = "s_" + AssetConv.StableId(l.Source, "pbi" + l.Fit + l.Zoom + "_" + l.PanX + "_" + l.PanY) + ".pbimg";
            string dst = Path.Combine(sceneDir, asset);
            if (!File.Exists(dst)) AssetConv.Wallpaper(l.Source, dst, l.Fit == "fit", l.Zoom, l.PanX, l.PanY);
            l.Asset = asset; Dirty();
        }
        catch (Exception e) { Toast("Could not adjust the picture: " + e.Message); }
    }
    public void TestRasterBackdrop(SceneLayer l) { RasterBackdrop(l); }
    public void TestRaster(SceneLayer l) { RasterImage(l); }
    public string DeviceLabel { get { return devText.Text; } }
    public static readonly string[] ThemeAccent = { "C3D2A5", "4CC2FF", "00E5FF", "FFB000", "39FF7A", "FF4D5E", "0A84FF", "FFFFFF", "4AFF6A" };
    // after dragging an image's handles: re-rasterise it from its source at the new size
    void ResizeImageIfNeeded()
    {
        SceneLayer s = stage.Sel;
        if (s == null || s.Type != "image" || !File.Exists(s.Source)) return;
        try { RasterImage(s); } catch { }
    }

    // ================================================================ preview loop
    public void Dirty() { dirty = true; }
    void SetPlaying(bool p)
    {
        playing = p;
        // while frames stream in, bilinear scaling keeps the UI at full rate; a still frame gets the sharper filter
        RenderOptions.SetBitmapScalingMode(stage, p && animFrames > 1 ? BitmapScalingMode.Linear : BitmapScalingMode.HighQuality);
        stage.InvalidateVisual();
        playBtn2.Content = new Ico(p ? "pause" : "play", 14);
    }

    void Tick()
    {
        double now = clock.Elapsed.TotalSeconds, dt = now - lastTick; lastTick = now;
        // timed logo effects and the theme dashboard animate even without an animated backdrop
        if ((playing && animFrames > 1) || (animFrames <= 1 && hasMotion)) { previewTime += dt; dirty = true; }
        else if (trPhase != 0) { previewTime += dt; dirty = true; }
        if (trPhase != 0)
        {
            dirty = true;
            if (now >= trUntil)
            {
                double len = Math.Max(200, Math.Min(1200, doc.TransitionMs)) / 1000.0 + 0.08;
                if (trPhase == 1) { trPhase = 2; trUntil = now + 0.5; }
                else if (trPhase == 2) { trPhase = 3; trGo = -1; trUntil = now + len; }
                else trPhase = 0;
            }
        }
        if (now - lastTelCheck > 0.4)
        {
            lastTelCheck = now;
            string line = liveMode ? SceneOps.LiveLine() : SceneOps.SampleLine;
            if (line != telLine) { telLine = line; dirty = true; easeUntil = now + 0.9; }
            bool live = liveMode && line != null;
            string label = live ? "LIVE from this PC" : (liveMode ? "NO TELEMETRY · widgets show --" : "SAMPLE DATA · not your PC");
            Brush c = live ? Matcha : (liveMode ? Titan : Warn);
            if (telText.Text != label) { telText.Text = label; telText.Foreground = c; telDot.Background = c; }
            UpdateSensorReadout();
        }
        if (now < easeUntil) dirty = true;
        if (dirty && !inFlight && sceneDir != null && !closing)
        {
            dirty = false; inFlight = true;
            Job j = new Job(); j.Dir = sceneDir; SceneScreen cs = doc.Screens[doc.Cur]; bool wasOn = cs.Enabled; cs.Enabled = true; j.Text = doc.Compile(); j.Screen = Math.Max(0, doc.ShownIndex()); cs.Enabled = wasOn; j.Tel = telLine; j.T = previewTime; j.Dt = Math.Max(0.016, Math.Min(0.25, now - lastRenderT)); lastRenderT = now;
            j.Go = trGo; trGo = 0; j.Free = trPhase != 0;
            lock (gate) { pending = j; }
            wake.Set();
        }
        if (animMs > 0)
        {
            double ms = (previewTime * 1000.0) % animMs;
            timeline.Position = ms / animMs;
            timeText.Text = Clock(ms) + " / " + Clock(animMs);
            frameText.Text = "Frame " + (Math.Min(animFrames - 1, (int)(ms / animMs * animFrames)) + 1) + " of " + animFrames;
        }
        else if (timeText.Text != "00:00.00") { timeText.Text = "00:00.00"; timeline.Position = 0; }
        if (syncPending && liveSync && now - lastSync > 1.2) { syncPending = false; lastSync = now; ApplyToBrick(); }
        if (now - lastDevicePoll > 4) { lastDevicePoll = now; PollDevice(); }
        if (now - lastInbox > 0.6) { lastInbox = now; TakeDropped(); }
    }
    static string Clock(double ms) { int cs = (int)(ms / 10); return (cs / 6000).ToString("00") + ":" + (cs / 100 % 60).ToString("00") + "." + (cs % 100).ToString("00"); }

    void RenderLoop()
    {
        PreviewHost host = new PreviewHost();
        while (!closing)
        {
            Job j;
            lock (gate) { j = pending; pending = null; }
            if (j == null) { wake.WaitOne(60); continue; }
            Mark = "rendering";
            host.Screen = j.Screen; host.Go = j.Go; host.Free = j.Free; bool free = j.Free;
            bool ok = host.Render(j.Dir, j.Text, j.Tel, j.T, j.Dt);
            string err = host.Error;
            Mark = "rendered ok=" + ok + " err=" + err; Renders++;
            if (closing) break;
            try
            {
                Dispatcher.Invoke((Action)delegate
                {
                    if (ok) { stage.SetFrame(host.Frame); if (!free) NoteScreenFrame(); }     // a change in progress is not this screen's thumbnail
                    if (err != renderError) { renderError = err; if (err != null) Toast("Preview: " + err); }
                    inFlight = false;
                });
            }
            catch { break; }
        }
        host.Dispose();
    }
    // lets the renderer finish the frame it is working on (before a scene folder is moved)
    void WaitIdle() { DateTime end = DateTime.Now.AddSeconds(3); while (inFlight && DateTime.Now < end) Pump(20); }
    public void WaitRender()
    {
        Dirty();
        DateTime end = DateTime.Now.AddSeconds(10);
        Pump(60);
        while (DateTime.Now < end && (dirty || inFlight)) Pump(20);
        Pump(60);
    }

    // ================================================================ device
    void PollDevice()
    {
        ThreadPool.QueueUserWorkItem(delegate
        {
            string dev = null; bool app = false;
            try
            {
                dev = AdbTool.FindBrick();
                if (dev != null) { string o; app = AdbTool.Run("-s " + dev + " shell \"test -f " + Paths.PakDir + "/pcmon.elf && echo yes\"", out o, 15000) == 0 && o.Trim() == "yes"; }
            }
            catch { }
            try
            {
                Dispatcher.BeginInvoke((Action)delegate
                {
                    devDot.Background = dev != null && app ? Matcha : (dev != null ? Warn : Faint);
                    devText.Text = dev == null ? "Brick not connected" : (app ? "Brick ready" : "Brick connected · app not installed");
                    setupText.Text = dev == null ? "Step 1 · Connect the TrimUI Brick with the USB cable" : "Step 2 · the display app is not on this Brick yet";
                    setupBtn.Visibility = dev != null && !app ? Visibility.Visible : Visibility.Collapsed;
                    setupBar.Visibility = dev != null && app || installing ? Visibility.Collapsed : Visibility.Visible;
                });
            }
            catch { }
        });
    }
    void RunDevice(Func<string> work)
    {
        syncText.Text = "Talking to the Brick..."; syncText.Foreground = Soft;
        ThreadPool.QueueUserWorkItem(delegate
        {
            string msg;
            try { msg = work(); } catch (Exception e) { msg = "Error: " + e.Message; }
            try { Dispatcher.BeginInvoke((Action)delegate { syncText.Text = msg + " · " + DateTime.Now.ToString("HH:mm"); syncText.Foreground = Titan; Toast(msg); }); } catch { }
        });
    }
    // plays the change to the next screen and back in the editor, with the real renderer
    public void PreviewTransition()
    {
        int shown = 0; foreach (SceneScreen s in doc.Screens) if (s.Enabled || s == doc.Screens[doc.Cur]) shown++;
        if (shown < 2) { Toast("Add a second screen to see the change"); return; }
        trPhase = 1; trGo = 1; trUntil = clock.Elapsed.TotalSeconds + Math.Max(200, Math.Min(1200, doc.TransitionMs)) / 1000.0 + 0.08;
        Dirty();
    }
    public bool TransitionPlaying { get { return trPhase != 0; } }

    public void ApplyToBrick()
    {
        SaveScene(false);
        string dir = sceneDir; SceneDoc snap = SceneDoc.FromJson(doc.ToJson()); snap.Name = doc.Name;
        RunDevice(delegate { bool ok; return SceneOps.Deploy(dir, snap, out ok); });
    }

    // ================================================================ keyboard
    void OnKey(object sender, KeyEventArgs e)
    {
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0, shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        bool typing = Keyboard.FocusedElement is TextBox;
        if (dest != "studio") { if (e.Key == Key.Escape) { Nav("studio"); e.Handled = true; } return; }
        if (ctrl && e.Key == Key.S) { SaveScene(true); e.Handled = true; return; }
        if (ctrl && e.Key == Key.Enter) { ApplyToBrick(); e.Handled = true; return; }

        if (typing) return;
        SceneLayer l = stage.Sel;
        if (ctrl && e.Key == Key.Z) Undo();
        else if (ctrl && e.Key == Key.Y) Redo();
        else if (ctrl && e.Key == Key.N) Nav("templates");
        else if (ctrl && e.Key == Key.C) CopySel();
        else if (ctrl && e.Key == Key.V) PasteAny();
        else if (ctrl && e.Key == Key.O) Nav("templates");
        else if (ctrl && e.Key == Key.D) Duplicate();
        else if (ctrl && e.Key == Key.L && l != null) { l.Locked = !l.Locked; Commit(); RebuildInspector(); }
        else if (ctrl && e.Key == Key.H && l != null) { l.Visible = !l.Visible; Commit(); }
        else if (ctrl && (e.Key == Key.D0 || e.Key == Key.NumPad0)) stage.SetZoom(0);
        else if (ctrl && (e.Key == Key.D1 || e.Key == Key.NumPad1)) stage.SetZoom(1);
        else if (ctrl && (e.Key == Key.OemPlus || e.Key == Key.Add)) stage.ZoomBy(1.25, Centre());
        else if (ctrl && (e.Key == Key.OemMinus || e.Key == Key.Subtract)) stage.ZoomBy(1 / 1.25, Centre());
        else if (e.Key == Key.Delete) DeleteSel();
        else if (e.Key == Key.OemCloseBrackets) MoveLayer(1);
        else if (e.Key == Key.OemOpenBrackets) MoveLayer(-1);
        else if (e.Key == Key.Escape) SelectLayer(null);
        else if (e.Key == Key.Space && !Mouse.LeftButton.Equals(MouseButtonState.Pressed) && e.IsRepeat == false && !stage.IsMouseOver) SetPlaying(!playing);
        else if (l != null && !l.Locked && StageView.Selectable(l) && (e.Key == Key.Left || e.Key == Key.Right || e.Key == Key.Up || e.Key == Key.Down))
        {
            int step = shift ? 8 : 1;
            if (e.Key == Key.Left) l.X -= step; else if (e.Key == Key.Right) l.X += step; else if (e.Key == Key.Up) l.Y -= step; else l.Y += step;
            Commit(); RefreshTransformFields();
        }
        else return;
        e.Handled = true;
    }

    // ================================================================ entry points
    public static int RunStandalone()
    {
        Application app = new Application(); app.ShutdownMode = ShutdownMode.OnMainWindowClose;
        return app.Run(new StudioWindow());
    }
    static StudioWindow open;
    public static void CloseFromTray() { if (open != null) try { open.Close(); } catch { } }
    // A fault while drawing the window must not end the whole program: the tray keeps sending numbers to the Brick
    // and running the fan curves. The window is closed, the fault is written to studio-error.log, and the user is told.
    static bool guarded, faulted; bool noSaveOnClose;
    static void GuardWindow()
    {
        if (guarded) return; guarded = true;
        Dispatcher.CurrentDispatcher.UnhandledException += delegate(object s, DispatcherUnhandledExceptionEventArgs e)
        {
            e.Handled = true;
            if (faulted) return; faulted = true;
            string log = Path.Combine(Paths.ConfigDir, "studio-error.log");
            try { File.AppendAllText(log, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + e.Exception + "\r\n\r\n", System.Text.Encoding.UTF8); } catch { }
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)delegate
            {
                StudioWindow w = open;
                try { if (w != null) { w.noSaveOnClose = true; w.Close(); } } catch { }     // the scene is not saved in a state that failed
                open = null; faulted = false;
                System.Windows.Forms.MessageBox.Show("The Brick Studio window ran into a problem and was closed. Monitoring and fan control keep running.\n\nThe last change was not saved. Open the window again from the tray icon.\n\nDetails: " + log, "Brick Studio", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Warning);
            });
        };
    }

    public static void ShowFromTray()
    {
        if (open != null) { if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal; open.Activate(); return; }
        GuardWindow();
        open = new StudioWindow();
        // a first-time user lands on Device (connect, install); after a theme has been applied, on Studio
        if (!File.Exists(AppliedFile)) open.Nav("device");
        open.Closed += delegate { open = null; };

        System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(open);
        open.Show();
    }

    // picture of the real window contents (what WPF composed), for the acceptance record
    public void Shot(string file)
    {
        Pump(80);
        int w = (int)ActualWidth, h = (int)ActualHeight;
        RenderTargetBitmap rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(root);
        PngBitmapEncoder enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
        using (FileStream fs = File.Create(file)) enc.Save(fs);
    }
    public int Ticks, Renders; public string LastError; public volatile string Mark = "idle";
    public string Diag { get { return "t=" + clock.Elapsed.TotalSeconds.ToString("F1") + " ticks=" + Ticks + " renders=" + Renders + " mark=" + Mark + " inFlight=" + inFlight + " dirty=" + dirty + " renderError=" + renderError + " lastError=" + LastError; } }
    public SceneDoc Doc { get { return doc; } }
    public StageView Stage { get { return stage; } }
    public string SceneDir { get { return sceneDir; } }
    public string TelemetryLabel { get { return telText.Text; } }
}
