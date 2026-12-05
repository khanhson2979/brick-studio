// Brick Studio: a theme is a set of screens. This file holds the factory PLAN K theme (three screens
// made of editable layers), the screen strip, and the inspectors for a PLAN K block and for the theme.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

partial class StudioWindow
{
    // ---------------------------------------------------------------- factory PLAN K theme
    static SceneLayer Sec(string id, string name, int x, int y, int w, int h)
    {
        SceneLayer l = new SceneLayer();
        l.Type = "widget"; l.Kind = "sec"; l.Sensor = id; l.Name = name; l.Surface = "none"; l.Label = "";
        l.X = x; l.Y = y; l.W = w; l.H = h; l.BgColor = "0A0E0C"; l.BgAlpha = 150; l.Radius = 18;
        return l;
    }
    static void Frame(SceneScreen s)
    {
        s.Layers.Add(Sec("header", "Header", 40, 0, 944, 56));
        s.Layers.Add(Sec("rule", "Divider", 40, 54, 944, 12));
    }
    // geometry is the built-in PLAN K layout (device/pcmon.c draw_plank): 40 px margins, two 432 px columns, 80 px gutter
    public static SceneDoc PlanKDoc(int theme)
    {
        SceneDoc d = new SceneDoc(); d.Screens.Clear();
        d.Theme = theme; d.ThemeBg = true; d.Background = ThemePal[theme][0]; d.Template = "plank"; d.Rotate = 0; d.Resume = 30;
        SceneScreen a = new SceneScreen { Name = "System" }; Frame(a);
        a.Layers.Add(Sec("cpu", "CPU", 40, 66, 432, 396)); a.Layers.Add(Sec("gpu", "GPU", 552, 66, 432, 396));
        a.Layers.Add(Sec("rule", "Divider", 40, 464, 944, 12));
        a.Layers.Add(Sec("ram", "RAM", 40, 476, 432, 104)); a.Layers.Add(Sec("drives", "Drives", 552, 476, 432, 250));
        a.Layers.Add(Sec("net", "Network", 40, 592, 432, 48)); a.Layers.Add(Sec("footer", "Footer", 40, 736, 944, 32));
        SceneScreen b = new SceneScreen { Name = "Cooling and AI" }; Frame(b);
        b.Layers.Add(Sec("pump", "Pump", 40, 66, 432, 296)); b.Layers.Add(Sec("coolant", "Coolant", 552, 66, 432, 296));
        b.Layers.Add(Sec("rule", "Divider", 40, 368, 944, 12));
        b.Layers.Add(Sec("fans", "Fans", 40, 380, 432, 340)); b.Layers.Add(Sec("claude", "Claude usage", 552, 380, 432, 270));
        b.Layers.Add(Sec("footer", "Footer", 40, 736, 944, 32));
        SceneScreen c = new SceneScreen { Name = "Media" }; Frame(c);
        c.Layers.Add(Sec("media", "Now playing", 40, 66, 944, 560));
        c.Layers.Add(Sec("footer", "Footer", 40, 736, 944, 32));
        d.Screens.Add(a); d.Screens.Add(b); d.Screens.Add(c); d.SelectScreen(0);
        return d;
    }

    public void TestScreenOp(string op, int i)
    {
        if (op == "add") AddScreen(); else if (op == "dup") DuplicateScreen(i); else if (op == "del") DeleteScreen(i);
        else if (op == "left") MoveScreen(i, -1); else if (op == "right") MoveScreen(i, 1); else if (op == "restore") RestoreFactory(false); else if (op == "restore-all") RestoreFactory(true);
    }
    public void SaveFrame(string file)
    {
        if (stage.Frame == null) return;
        PngBitmapEncoder enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(stage.Frame));
        using (FileStream fs = File.Create(file)) enc.Save(fs);
    }

    // ---------------------------------------------------------------- screens
    StackPanel screenStrip; readonly Dictionary<SceneScreen, BitmapSource> screenThumbs = new Dictionary<SceneScreen, BitmapSource>();
    readonly Dictionary<SceneScreen, Image> screenImages = new Dictionary<SceneScreen, Image>();
    double lastThumbAt;

    public void SelectScreen(int i)
    {
        if (i < 0 || i >= doc.Screens.Count || i == doc.Cur) return;
        doc.SelectScreen(i); stage.Select(null, false);
        committed = doc.ToJson();                       // switching the edited screen is not an edit
        AfterDocChange(); RebuildInspector();
    }
    void AddScreen()
    {
        if (doc.Screens.Count >= 8) { Toast("A theme holds up to 8 screens"); return; }
        SceneScreen s = new SceneScreen { Name = "Screen " + (doc.Screens.Count + 1) };
        if (doc.Layers.Exists(delegate(SceneLayer q) { return q.Kind == "sec"; })) { Frame(s); s.Layers.Add(Sec("footer", "Footer", 40, 736, 944, 32)); }

        doc.Screens.Insert(doc.Cur + 1, s); doc.SelectScreen(doc.Cur + 1); stage.Select(null, false);
        Commit(); RebuildInspector(); ShowLayers(true); Toast("New screen added");
    }
    static SceneLayer Clone(SceneLayer l) { JavaScriptSerializer js = new JavaScriptSerializer(); SceneLayer c = js.Deserialize<SceneLayer>(js.Serialize(l)); c.Id = Guid.NewGuid().ToString("N").Substring(0, 8); return c; }
    void DuplicateScreen(int i)
    {
        if (doc.Screens.Count >= 8) { Toast("A theme holds up to 8 screens"); return; }
        SceneScreen src = doc.Screens[i], s = new SceneScreen { Name = src.Name + " copy", Duration = src.Duration, Enabled = src.Enabled };
        foreach (SceneLayer l in src.Layers) s.Layers.Add(Clone(l));
        doc.Screens.Insert(i + 1, s); doc.SelectScreen(i + 1); stage.Select(null, false); Commit(); RebuildInspector();
    }
    void DeleteScreen(int i)
    {
        if (doc.Screens.Count <= 1) { Toast("A theme needs at least one screen"); return; }
        doc.Screens.RemoveAt(i); doc.SelectScreen(Math.Min(doc.Cur, doc.Screens.Count - 1)); stage.Select(null, false); Commit(); RebuildInspector();
        Toast("Screen removed - Ctrl+Z brings it back");
    }
    void MoveScreen(int i, int dir)
    {
        int j = i + dir; if (j < 0 || j >= doc.Screens.Count) return;
        SceneScreen s = doc.Screens[i]; doc.Screens.RemoveAt(i); doc.Screens.Insert(j, s);
        doc.SelectScreen(doc.Screens.IndexOf(doc.Screens[doc.Cur == i ? j : (doc.Cur == j ? i : doc.Cur)]));
        Commit();
    }

    void RefreshScreenStrip()
    {
        if (screenStrip == null) return;
        screenStrip.Children.Clear(); screenImages.Clear();
        for (int i0 = 0; i0 < doc.Screens.Count; i0++)
        {
            int i = i0; SceneScreen sc = doc.Screens[i];
            Button b = new Button(); b.Style = S("Card"); b.Width = 112; b.Height = 86; b.Margin = new Thickness(0, 0, 8, 0); b.Padding = new Thickness(0);
            b.ToolTip = sc.Name + (sc.Enabled ? "\nDouble-click: show this screen on the Brick" : " (switched off - the Brick skips it)");
            if (i == doc.Cur) b.BorderBrush = Matcha;
            DockPanel d = new DockPanel(); d.Margin = new Thickness(1);
            TextBlock n = T((i + 1).ToString("00") + "  " + sc.Name, 11, i == doc.Cur ? Ink : Soft); n.TextTrimming = TextTrimming.CharacterEllipsis; n.Margin = new Thickness(7, 3, 6, 4); DockPanel.SetDock(n, Dock.Bottom);
            d.Children.Add(n);
            Grid tile = new Grid(); tile.ClipToBounds = true; tile.Background = Hex("121512");
            Image img = new Image(); img.Stretch = Stretch.UniformToFill; RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            BitmapSource bs; if (screenThumbs.TryGetValue(sc, out bs)) img.Source = bs;
            if (!sc.Enabled) img.Opacity = 0.35;
            screenImages[sc] = img; tile.Children.Add(img); d.Children.Add(tile); b.Content = d;
            b.Click += delegate { SelectScreen(i); };
            // the first click of a double-click has already selected the screen (and rebuilt this strip)
            b.PreviewMouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { if (e.ClickCount == 2) { e.Handled = true; ShowOnBrick(i); } };
            ContextMenu m = new ContextMenu();
            m.Items.Add(MI("Show on the Brick now", "Double-click", delegate { ShowOnBrick(i); }));
            m.Items.Add(new Separator());
            m.Items.Add(MI("Rename", null, delegate { RenameScreenPrompt(i, b); }));
            m.Items.Add(MI("Duplicate", null, delegate { DuplicateScreen(i); }));
            m.Items.Add(MI(sc.Enabled ? "Switch off (skip on the Brick)" : "Switch on", null, delegate { sc.Enabled = !sc.Enabled; Commit(); }));
            m.Items.Add(new Separator());
            m.Items.Add(MI("Move left", null, delegate { MoveScreen(i, -1); }));
            m.Items.Add(MI("Move right", null, delegate { MoveScreen(i, 1); }));
            m.Items.Add(new Separator());
            m.Items.Add(MI("Remove", null, delegate { DeleteScreen(i); }));
            b.ContextMenu = m;
            screenStrip.Children.Add(b);
        }
        Button add = Btn("plus", null, "Add a screen", delegate { AddScreen(); });
        add.Width = 40; add.Height = 86; add.Background = Bg2;
        screenStrip.Children.Add(add);
    }

    // The Brick changes to this screen now, as if L or R had been pressed there (rotation rests for "Resume").
    public string ShowOnBrick(int i)
    {
        if (i < 0 || i >= doc.Screens.Count) return null;
        if (doc.Cur != i) SelectScreen(i);
        string why = null;
        string applied = AppliedName();
        if (!AppHost.Hosted) why = "Showing a screen on the Brick works when Brick Studio runs from its tray icon";
        else if (applied != doc.Name) why = applied.Length > 0 ? "The Brick is showing \"" + applied + "\" - press Apply to Brick to send this theme first" : "Press Apply to Brick first - this theme is not on the Brick yet";
        else if (!doc.Screens[i].Enabled) why = "This screen is switched off, so the Brick skips it";
        else if (doc.ShownIndex() < 0) why = "This screen is not shown on the Brick";
        if (why != null) { Toast(why); return why; }
        BrickCommand.GoToScreen(doc.ShownIndex());
        Toast("Brick: " + doc.Screens[i].Name);
        return null;
    }

    // self-test: bring the end of the panel on the right into view
    public void TestScrollInspectorToEnd() { ScrollViewer sv = FindScroll(inspHost); if (sv != null) { sv.UpdateLayout(); sv.ScrollToEnd(); } }
    static ScrollViewer FindScroll(DependencyObject o)
    {
        if (o == null) return null;
        ScrollViewer s = o as ScrollViewer; if (s != null) return s;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) { s = FindScroll(VisualTreeHelper.GetChild(o, i)); if (s != null) return s; }
        return null;
    }

    void RenameScreenPrompt(int i, FrameworkElement anchor)
    {
        Popup pop = new Popup(); pop.StaysOpen = false; pop.AllowsTransparency = true; pop.Placement = PlacementMode.Top; pop.PlacementTarget = anchor; pop.VerticalOffset = -6;
        Border pb = new Border(); pb.Background = Hex("262A26"); pb.BorderBrush = Hex("3F453F"); pb.BorderThickness = new Thickness(1); pb.CornerRadius = new CornerRadius(8); pb.Padding = new Thickness(8);
        TextBox tb = new TextBox(); tb.Style = S("Field"); tb.Width = 200; tb.MaxLength = 22; tb.Text = doc.Screens[i].Name;
        Action done = delegate { string v = tb.Text.Trim(); if (v.Length > 0 && v != doc.Screens[i].Name) { doc.Screens[i].Name = v; Commit(); } pop.IsOpen = false; };
        tb.KeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Enter) { done(); e.Handled = true; } else if (e.Key == Key.Escape) { pop.IsOpen = false; e.Handled = true; } };
        pb.Child = tb; pop.Child = pb; pop.IsOpen = true;
        tb.Focus(); tb.SelectAll();
    }

    // the frame on the canvas is the thumbnail of the screen being edited
    void NoteScreenFrame()
    {
        double now = clock.Elapsed.TotalSeconds;
        if (now - lastThumbAt < 0.8 || stage.Frame == null) return;
        lastThumbAt = now;
        try
        {
            WriteableBitmap wb = new WriteableBitmap(new TransformedBitmap(stage.Frame, new ScaleTransform(0.125, 0.125))); wb.Freeze();
            SceneScreen sc = doc.Screens[doc.Cur]; screenThumbs[sc] = wb;
            Image img; if (screenImages.TryGetValue(sc, out img)) img.Source = wb;
        }
        catch { }
    }

    // thumbnails of the screens that are not on the canvas, rendered once in the background
    void BuildScreenThumbs()
    {
        string dir = sceneDir; SceneDoc snap; string tel = telLine ?? SceneOps.SampleLine;
        try { snap = SceneDoc.FromJson(doc.ToJson()); } catch { return; }
        List<SceneScreen> live = new List<SceneScreen>(doc.Screens);
        ThreadPool.QueueUserWorkItem(delegate
        {
            PreviewHost h = new PreviewHost();
            try
            {
                foreach (SceneScreen s in snap.Screens) s.Enabled = true;
                string text = snap.Compile();
                for (int i = 0; i < snap.Screens.Count && i < live.Count; i++)
                {
                    h.Screen = i; bool ok = false;
                    for (int k = 0; k < 5; k++) ok = h.Render(dir, text, tel, 0, 0.2);
                    if (!ok) continue;
                    const int kk = 8; int w = SceneOps.CW / kk, hh = SceneOps.CH / kk;
                    byte[] small = new byte[w * hh * 4];
                    for (int y = 0; y < hh; y++)
                        for (int x = 0; x < w; x++)
                        {
                            int bsum = 0, g = 0, r = 0;
                            for (int j = 0; j < kk; j += 2) for (int q = 0; q < kk; q += 2) { int o = ((y * kk + j) * SceneOps.CW + x * kk + q) * 4; bsum += h.Frame[o]; g += h.Frame[o + 1]; r += h.Frame[o + 2]; }
                            int p = (y * w + x) * 4; small[p] = (byte)(bsum / 16); small[p + 1] = (byte)(g / 16); small[p + 2] = (byte)(r / 16);
                        }
                    BitmapSource bs = BitmapSource.Create(w, hh, 96, 96, PixelFormats.Bgr32, null, small, w * 4); bs.Freeze();
                    SceneScreen target = live[i];
                    Dispatcher.BeginInvoke((Action)delegate { if (!doc.Screens.Contains(target)) return; screenThumbs[target] = bs; Image img; if (screenImages.TryGetValue(target, out img)) img.Source = bs; });
                }
            }
            catch { }
            finally { h.Dispose(); }
        });
    }

    // ---------------------------------------------------------------- inspectors
    static readonly string[] SecIds = { "header", "footer", "rule", "cpu", "gpu", "ram", "net", "drives", "pump", "coolant", "fans", "claude", "media", "custom", "power" };
    static readonly string[] SecDefault = { "", "", "", "CPU", "GPU", "RAM", "NET", "DRIVES", "PUMP", "COOLANT", "FANS", "CLAUDE", "NOW PLAYING", "CUSTOM", "POWER" };

    void SecInspector(StackPanel body, SceneLayer l)
    {
        body.Children.Add(TransformGroup(l, true));
        int si = Array.IndexOf(SecIds, l.Sensor);
        if (si >= 0 && l.Sensor != "rule" && l.Sensor != "footer")
        {
            string hint = l.Sensor == "header" ? "PC name" : "Title";
            TextBlock note = T(l.Sensor == "header" ? "Leave empty to show this PC's own name." : "Leave empty for " + SecDefault[si] + ".", 11, Titan); note.TextWrapping = TextWrapping.Wrap; note.LineHeight = 16;
            body.Children.Add(Group("Name", true, TextField(hint, delegate { return l.Label; }, delegate(string v) { l.Label = v.Trim().ToUpperInvariant(); }, 16), note));
        }
        if (l.Sensor == "custom")
        {
            TextBlock cn = T("The numbers come from an address you type in. " + CustomBlock.Status(), 11, Titan); cn.TextWrapping = TextWrapping.Wrap; cn.LineHeight = 16;
            body.Children.Add(Group("Numbers", true, Quiet("Set up the source...", delegate { Nav("custom"); }), cn));
        }
        if (l.Sensor == "power")
        {
            TextBlock pn = T("Processor and graphics are measured. The whole-PC figure is an estimate; its two values are in Settings > Power.", 11, Titan); pn.TextWrapping = TextWrapping.Wrap; pn.LineHeight = 16;
            body.Children.Add(Group("Numbers", true, Quiet("Power settings...", delegate { Nav("settings"); }), pn));
        }
        string[] surf = { "none", "glass", "frost", "solid" };
        bool filled = l.Surface != "none";
        List<UIElement> ap = new List<UIElement>();
        ap.Add(SegRow(new string[] { "Flat", "Glass", "Frost", "Solid" }, null, Math.Max(0, Array.IndexOf(surf, l.Surface)), delegate(int v) { l.Surface = surf[v]; Commit(); RebuildInspector(); }));
        if (filled)
        {
            ap.Add(ColorRow("Fill", delegate { return l.BgColor; }, delegate(string c) { l.BgColor = c; }));
            if (l.Surface != "solid") ap.Add(SliderRow("Opacity", 0, 255, l.BgAlpha, delegate(double v) { l.BgAlpha = (int)v; }, delegate(double v) { return Math.Round(v / 2.55) + "%"; }));
            ap.Add(SliderRow("Radius", 0, 60, l.Radius, delegate(double v) { l.Radius = (int)v; }, delegate(double v) { return v.ToString("0"); }));
            if (l.Surface != "solid") ap.Add(SliderRow("Blur", 0, 3, l.Blur, delegate(double v) { l.Blur = (int)v; }, delegate(double v) { return v < 0.5 ? "Off" : v.ToString("0"); }));
        }
        ap.Add(SliderRow("Text shadow", 0, 3, l.TextShadow, delegate(double v) { l.TextShadow = (int)v; }, delegate(double v) { return v < 0.5 ? "Off" : v.ToString("0") + " px"; }));
        TextBlock an = T("Flat is the PLAN K look. A panel behind the block helps when a wallpaper is busy.", 11, Titan); an.TextWrapping = TextWrapping.Wrap; an.LineHeight = 16; ap.Add(an);
        body.Children.Add(Group("Background", true, ap.ToArray()));
        body.Children.Add(Group("Advanced", false, Labeled("Block", TM(l.Sensor, 12, Soft)), Labeled("Layer id", TM(l.Id, 12, Soft))));
    }

    // ---------------------------------------------------------------- blocks: tick to show, drag to reorder, laid out for you
    static bool IsBlock(SceneLayer l) { return l.Kind == "sec" && l.Sensor != "header" && l.Sensor != "footer" && l.Sensor != "rule"; }
    static int BlockHeight(string id)
    {
        switch (id) { case "cpu": case "gpu": return 396; case "ram": return 104; case "net": return 48; case "drives": return 250; case "pump": case "coolant": case "custom": case "power": return 296; case "fans": return 340; case "claude": return 270; case "media": return 420; default: return 200; }
    }
    static string BlockName(SceneLayer l)
    {
        if (l.Label != null && l.Label.Length > 0) return l.Label;
        int i = Array.IndexOf(SecIds, l.Sensor); return i >= 0 ? SecDefault[i] : l.Sensor.ToUpperInvariant();
    }
    // Places the ticked blocks of this screen in two columns, in list order: each goes to the column with more room.
    // Returns false when they do not all fit above the footer.
    public bool ArrangeBlocks() { return ArrangeBlocks(doc.Layers); }
    public bool ArrangeBlocks(List<SceneLayer> layers)
    {
        const int top = 66, bottom = 726, gap = 12;
        int[] colY = { top, top }; int placed = 0; bool fits = true; int ruleY = -1;
        foreach (SceneLayer l in layers)
        {
            if (!IsBlock(l) || !l.Visible) continue;
            int h = BlockHeight(l.Sensor);
            if (l.Sensor == "media")
            {
                int y = Math.Max(colY[0], colY[1]);
                l.X = 40; l.Y = y; l.W = 944; l.H = Math.Max(240, Math.Min(560, bottom - y));
                colY[0] = colY[1] = y + l.H + gap; if (y + 240 > bottom) fits = false; placed += 2; continue;
            }
            int c = colY[0] <= colY[1] ? 0 : 1;
            l.X = c == 0 ? 40 : 552; l.Y = colY[c]; l.W = 432; l.H = h;
            colY[c] += h + gap; if (colY[c] - gap > bottom + 4) fits = false;
            placed++;
            // the first row of two equal blocks gets the section rule under it, as in the factory layout
            if (placed == 2 && colY[0] == colY[1] && ruleY < 0) { ruleY = colY[0] - gap + 2; colY[0] += 2; colY[1] += 2; }
        }
        bool first = true;
        foreach (SceneLayer l in layers)
        {
            if (l.Kind != "sec" || l.Sensor != "rule" || l.Y < 60) continue;       // the rule under the header stays
            if (first && ruleY > 0) { l.Visible = true; l.X = 40; l.Y = ruleY; l.W = 944; l.H = 12; first = false; }
            else l.Visible = false;
        }
        return fits;
    }
    void BlocksChanged()
    {
        bool fits = doc.Screens[doc.Cur].Free || ArrangeBlocks();
        Commit(); RebuildInspector();
        if (!fits) Toast("Too many blocks for one screen - switch one off, or move it to another screen");
    }
    // A block leaves this screen and joins another one; both are laid out again unless they are in free placement.
    public void MoveBlockToScreen(SceneLayer l, int target)
    {
        if (l == null || target < 0 || target >= doc.Screens.Count || target == doc.Cur || !doc.Layers.Contains(l)) return;
        SceneScreen to = doc.Screens[target];
        doc.Layers.Remove(l);
        int fi = to.Layers.FindIndex(delegate(SceneLayer q) { return q.Kind == "sec" && q.Sensor == "footer"; });
        if (fi < 0) to.Layers.Add(l); else to.Layers.Insert(fi, l);
        l.Visible = true;
        bool fits = true;
        if (to.Free) { l.X = 40; l.Y = 66; l.W = l.Sensor == "media" ? 944 : 432; l.H = BlockHeight(l.Sensor); } else fits = ArrangeBlocks(to.Layers);
        stage.Select(null, false);
        if (!doc.Screens[doc.Cur].Free) ArrangeBlocks();
        Commit(); RebuildInspector(); screenThumbs.Clear(); BuildScreenThumbs();
        Toast(fits ? BlockName(l) + " moved to \"" + to.Name + "\"" : BlockName(l) + " moved, but \"" + to.Name + "\" is now too full - switch a block off there");
    }
    public void SetFree(bool free)
    {
        doc.Screens[doc.Cur].Free = free;
        if (!free) ArrangeBlocks();
        Commit(); RebuildInspector();
    }
    public void AutoArrangeNow()
    {
        bool fits = ArrangeBlocks();
        Commit(); RebuildInspector();
        Toast(fits ? "Blocks arranged" : "Too many blocks for one screen - switch one off, or move it to another screen");
    }
    void BlocksGroup(StackPanel body)
    {
        List<SceneLayer> blocks = doc.Layers.FindAll(IsBlock);
        if (blocks.Count == 0) return;
        List<UIElement> rows = new List<UIElement>();
        foreach (SceneLayer l0 in blocks)
        {
            SceneLayer l = l0;
            Border row = new Border(); row.Background = Bg2; row.CornerRadius = new CornerRadius(6); row.Padding = new Thickness(8, 5, 8, 5); row.Margin = new Thickness(0, 0, 0, 4);
            row.AllowDrop = true; row.Cursor = Cursors.SizeNS; row.ToolTip = "Drag to change the order";
            DockPanel d = new DockPanel();
            CheckBox sw = new CheckBox(); sw.Style = S("Switch"); sw.IsChecked = l.Visible; sw.Cursor = Cursors.Arrow; DockPanel.SetDock(sw, Dock.Right);
            sw.Checked += delegate { l.Visible = true; BlocksChanged(); }; sw.Unchecked += delegate { l.Visible = false; BlocksChanged(); };
            d.Children.Add(sw);
            Button mv = null;
            if (doc.Screens.Count > 1)
            {
                mv = Btn("move", null, "Move this block to another screen", delegate { });
                mv.Width = 24; mv.Height = 22; mv.Margin = new Thickness(0, 0, 8, 0); mv.Cursor = Cursors.Arrow; DockPanel.SetDock(mv, Dock.Right);
                Button mvb = mv;
                mv.Click += delegate
                {
                    ContextMenu m = new ContextMenu();
                    for (int i = 0; i < doc.Screens.Count; i++)
                    {
                        if (i == doc.Cur) continue;
                        int ti = i;
                        m.Items.Add(MI("Move to " + (i + 1) + "  " + doc.Screens[i].Name, null, delegate { MoveBlockToScreen(l, ti); }));
                    }
                    m.PlacementTarget = mvb; m.Placement = PlacementMode.Bottom; m.IsOpen = true;
                };
                d.Children.Add(mv);
            }
            TextBlock grip = TM("::", 12, Faint); grip.Margin = new Thickness(0, 0, 8, 0); DockPanel.SetDock(grip, Dock.Left); d.Children.Add(grip);
            d.Children.Add(T(BlockName(l), 12.5, l.Visible ? Ink : Titan));
            row.Child = d;
            Point down = new Point(); bool armed = false;
            row.PreviewMouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { armed = !sw.IsMouseOver && (mv == null || !mv.IsMouseOver); down = e.GetPosition(null); };
            row.PreviewMouseMove += delegate(object s, MouseEventArgs e)
            {
                if (!armed || e.LeftButton != MouseButtonState.Pressed) return;
                Point p = e.GetPosition(null);
                if (Math.Abs(p.Y - down.Y) < 5 && Math.Abs(p.X - down.X) < 5) return;
                armed = false;
                DragDrop.DoDragDrop(row, new DataObject("pcmon-block", l.Id), DragDropEffects.Move);
            };
            row.MouseLeftButtonUp += delegate { if (armed) { armed = false; SelectLayer(l); } };
            row.DragOver += delegate(object s, DragEventArgs e) { if (e.Data.GetDataPresent("pcmon-block")) { e.Effects = DragDropEffects.Move; row.BorderBrush = Matcha; row.BorderThickness = new Thickness(0, 2, 0, 0); e.Handled = true; } };
            row.DragLeave += delegate { row.BorderThickness = new Thickness(0); };
            row.Drop += delegate(object s, DragEventArgs e)
            {
                if (!e.Data.GetDataPresent("pcmon-block")) return;
                e.Handled = true; row.BorderThickness = new Thickness(0);
                string id = e.Data.GetData("pcmon-block") as string;
                SceneLayer src = doc.Layers.Find(delegate(SceneLayer q) { return q.Id == id; });
                if (src == null || src == l) return;
                doc.Layers.Remove(src); doc.Layers.Insert(doc.Layers.IndexOf(l), src);
                BlocksChanged();
            };
            rows.Add(row);
        }
        SceneScreen cs = doc.Screens[doc.Cur];
        rows.Add(SwitchRow("Arrange automatically", !cs.Free, delegate(bool v) { SetFree(!v); }));
        StackPanel acts = new StackPanel(); acts.Orientation = Orientation.Horizontal; acts.Margin = new Thickness(-10, 2, 0, 0);
        Button aa = Btn("grid-3x3", "Auto arrange", "Line the blocks up in two even columns now", delegate { AutoArrangeNow(); }); aa.Height = 28; acts.Children.Add(aa);
        if (doc.Template == "plank") { Button rs = Btn("undo-2", "Reset screen", "Put this screen back to the factory layout (Ctrl+Z undoes it)", delegate { RestoreFactory(false); }); rs.Height = 28; acts.Children.Add(rs); }
        rows.Add(acts);
        TextBlock note = T(cs.Free
            ? "Free placement: drag a block on the canvas and it stays there. \"Auto arrange\" lines everything up once."
            : "Switch off what this PC does not have. Drag a row to change the order; the screen is laid out for you. The arrows button sends a block to another screen. Turn \"Arrange automatically\" off to place blocks freely.", 11, Titan); note.TextWrapping = TextWrapping.Wrap; note.LineHeight = 16; note.Margin = new Thickness(0, 4, 0, 0);
        rows.Add(note);
        body.Children.Add(Group("Blocks on this screen", true, rows.ToArray()));
    }
    public void TestBlock(string sensor, bool on) { SceneLayer l = doc.Layers.Find(delegate(SceneLayer q) { return IsBlock(q) && q.Sensor == sensor; }); if (l != null) { l.Visible = on; BlocksChanged(); } }
    public void TestMoveBlock(string sensor, int target) { MoveBlockToScreen(doc.Layers.Find(delegate(SceneLayer q) { return IsBlock(q) && q.Sensor == sensor; }), target); }
    public void TestBlockBefore(string sensor, string before)
    {
        SceneLayer a = doc.Layers.Find(delegate(SceneLayer q) { return IsBlock(q) && q.Sensor == sensor; }), b = doc.Layers.Find(delegate(SceneLayer q) { return IsBlock(q) && q.Sensor == before; });
        if (a == null || b == null) return;
        doc.Layers.Remove(a); doc.Layers.Insert(doc.Layers.IndexOf(b), a); BlocksChanged();
    }

    // A classic one-piece dashboard becomes the PLAN K template made of blocks: titles, wallpaper and logos come along.
    public void ConvertToBlocks()
    {
        SceneDoc old = doc; string name = doc.Name;
        SceneDoc n = PlanKDoc(Math.Max(0, old.Theme)); n.Name = name;
        foreach (SceneScreen s in n.Screens)
            foreach (SceneLayer l in s.Layers)
            {
                int i = Array.IndexOf(SecIds, l.Sensor); string v;
                string key = l.Sensor == "header" ? "HOST" : (i >= 0 ? SecDefault[i] : "");
                if (key.Length > 0 && old.Labels != null && old.Labels.TryGetValue(key, out v) && v != null && v.Trim().Length > 0) l.Label = v.Trim().ToUpperInvariant();
            }
        foreach (SceneLayer l in old.Layers)
        {
            if (l.Type == "wallpaper" || l.Type == "anim") { foreach (SceneScreen s in n.Screens) s.Layers.Insert(0, Clone(l)); }
            else if (l.Type == "image") n.Screens[0].Layers.Add(Clone(l));
        }
        n.Vignette = old.Vignette; n.Scanlines = old.Scanlines;
        undo.Push(old.ToJson()); redo.Clear();
        doc = n; doc.SelectScreen(0); screenThumbs.Clear(); stage.Select(null, false);
        committed = doc.ToJson(); MarkUnsaved(true);
        AfterDocChange(); RebuildInspector(); WaitRender(); SaveScene(false); BuildScreenThumbs();
        Toast("Now every block can be switched off, moved or renamed - Ctrl+Z goes back");
    }

    // theme-wide settings, shown when nothing is selected
    void ThemeGroups(StackPanel body)
    {
        SceneScreen sc = doc.Screens[doc.Cur];
        BlocksGroup(body);
        bool blocks = false; foreach (SceneLayer q in doc.AllLayers()) if (q.Kind == "sec") { blocks = true; break; }
        if (blocks)
        {
            string[] tn = SceneDoc.ThemeNames;
            List<UIElement> tr = new List<UIElement>();
            tr.Add(Labeled("Palette", Combo(tn, Math.Max(0, doc.Theme), delegate(int i) { doc.Theme = i; doc.Background = ThemePal[i][0]; Commit(); })));
            bool custom = doc.Accent != null && doc.Accent.Length == 6;
            tr.Add(SwitchRow("Custom accent colour", custom, delegate(bool v) { doc.Accent = v ? ThemeAccent[Math.Max(0, doc.Theme)] : ""; Commit(); RebuildInspector(); }));
            if (custom) tr.Add(ColorRow("Accent", delegate { return doc.Accent; }, delegate(string c) { doc.Accent = c; }));
            body.Children.Add(Group("Theme", true, tr.ToArray()));
        }
        List<UIElement> sr = new List<UIElement>();
        sr.Add(TextField("Name", delegate { return sc.Name; }, delegate(string v) { if (v.Trim().Length > 0) sc.Name = v.Trim(); }, 22));
        sr.Add(SwitchRow("Show this screen on the Brick", sc.Enabled, delegate(bool v) { sc.Enabled = v; Commit(); }));
        body.Children.Add(Group("Screen " + (doc.Cur + 1) + " of " + doc.Screens.Count, true, sr.ToArray()));
        if (doc.Screens.Count > 1)
        {
            List<UIElement> rr = new List<UIElement>();
            rr.Add(SwitchRow("Rotate screens automatically", doc.Rotate > 0, delegate(bool v) { doc.Rotate = v ? 15 : 0; Commit(); RebuildInspector(); }));
            if (doc.Rotate > 0)
            {
                rr.Add(SliderRow("Every", 5, 120, doc.Rotate, delegate(double v) { doc.Rotate = (int)v; }, delegate(double v) { return v.ToString("0") + " s"; }));
                rr.Add(SliderRow("This one", 0, 120, sc.Duration, delegate(double v) { sc.Duration = (int)v; }, delegate(double v) { return v < 0.5 ? "Same" : v.ToString("0") + " s"; }));
                rr.Add(SliderRow("Resume", 0, 120, doc.Resume, delegate(double v) { doc.Resume = (int)v; }, delegate(double v) { return v.ToString("0") + " s"; }));
                TextBlock rn = T("L and R on the Brick switch screens by hand. Rotation waits for \"Resume\" after a button press.", 11, Titan); rn.TextWrapping = TextWrapping.Wrap; rn.LineHeight = 16; rr.Add(rn);
            }
            body.Children.Add(Group("Rotation", true, rr.ToArray()));

            // how one screen gives way to the next: rotation, L and R on the Brick, a double-click on a screen below
            List<UIElement> tx = new List<UIElement>();
            tx.Add(Labeled("Style", Combo(SceneDoc.TransitionNames, Math.Max(0, Array.IndexOf(SceneDoc.TransitionIds, doc.Transition)), delegate(int k) { doc.Transition = SceneDoc.TransitionIds[k]; Commit(); PreviewTransition(); })));
            tx.Add(SliderRow("Duration", 4, 24, Math.Max(4, Math.Min(24, doc.TransitionMs / 50)), delegate(double v) { doc.TransitionMs = (int)v * 50; }, delegate(double v) { return (v * 0.05).ToString("0.00", CultureInfo.InvariantCulture) + " s"; }));
            Button pv = Btn("play", "Preview", "Play the change to the next screen and back, here on the canvas", delegate { PreviewTransition(); });
            pv.Background = Bg3; pv.Padding = new Thickness(12, 0, 14, 0); pv.Height = 30; pv.HorizontalAlignment = HorizontalAlignment.Left;
            tx.Add(Labeled("", pv));                                     // a real button, under the two controls it plays
            TextBlock tn2 = T("Plays whenever the Brick switches screens: rotation, L / R, or a double-click on a screen in the strip under the canvas. One setting for the whole theme. Off while Reduce motion is on (Settings).", 11, Titan); tn2.TextWrapping = TextWrapping.Wrap; tn2.LineHeight = 16; tx.Add(tn2);
            body.Children.Add(Group("Transition", true, tx.ToArray()));
        }
        if (doc.Template == "plank")
        {
            Button r1 = Btn("undo-2", "Restore this screen", "Put this screen back to the factory PLAN K layout", delegate { RestoreFactory(false); });
            Button r2 = Btn("undo-2", "Restore all screens", "Put every screen back to the factory PLAN K layout (wallpaper and logos are removed)", delegate { RestoreFactory(true); });
            r1.Height = r2.Height = 28; r1.HorizontalAlignment = r2.HorizontalAlignment = HorizontalAlignment.Left; r1.Margin = r2.Margin = new Thickness(-10, 0, 0, 0);
            body.Children.Add(Group("Factory layout", false, r1, r2));
        }
    }

    void RestoreFactory(bool all)
    {
        SceneDoc f = PlanKDoc(Math.Max(0, doc.Theme));
        if (all) { string name = doc.Name; int th = doc.Theme; doc = f; doc.Name = name; doc.Theme = th; stage.Doc = doc; }
        else
        {
            SceneScreen cur = doc.Screens[doc.Cur];
            SceneScreen src = f.Screens.Find(delegate(SceneScreen q) { return q.Name == cur.Name; }) ?? f.Screens[Math.Min(doc.Cur, f.Screens.Count - 1)];
            cur.Layers.Clear(); foreach (SceneLayer l in src.Layers) cur.Layers.Add(l);
            cur.Free = false;
            // a block that was sent to another screen comes home: it must not be shown twice
            foreach (SceneScreen o in doc.Screens)
            {
                if (o == cur) continue;
                int n = o.Layers.RemoveAll(delegate(SceneLayer q) { return IsBlock(q) && src.Layers.Exists(delegate(SceneLayer w) { return IsBlock(w) && w.Sensor == q.Sensor; }); });
                if (n > 0 && !o.Free) ArrangeBlocks(o.Layers);
            }
            screenThumbs.Clear();
        }
        stage.Select(null, false); Commit(); RebuildInspector();
        Toast(all ? "All screens restored - Ctrl+Z undoes this" : "Screen restored - Ctrl+Z undoes this");
    }

    // ---------------------------------------------------------------- dropped picture: the user decides what it is
    void AskDropped(string file)
    {
        bool still = IsAnimatedWebp(file);
        try { file = Normalise(file); } catch (Exception ex) { Toast("Could not use that: " + ex.Message); return; }
        if (still) Toast("Animated WebP: only its first frame can be used. A GIF or MP4 of the same clip plays.");
        bool movie = AssetConv.IsVideo(file) || Path.GetExtension(file).ToLowerInvariant() == ".gif";
        ContextMenu m = new ContextMenu();
        m.Items.Add(MI("Use as the wallpaper", null, delegate { UseDroppedAs(file, false); }));
        if (!movie) m.Items.Add(MI("Add as a logo or picture layer", null, delegate { UseDroppedAs(file, true); }));
        m.Items.Add(new Separator());
        m.Items.Add(MI("Cancel", null, delegate { }));
        // under the pointer when the picture was dropped here; in the middle of the canvas when it came from elsewhere
        m.PlacementTarget = stage; m.Placement = stage.IsMouseOver ? PlacementMode.MousePoint : PlacementMode.Center; m.IsOpen = true;
    }
    string BackdropToast()
    {
        if (doc.Screens.Count > 1 && !doc.SharedBackdrop) return "Set as the wallpaper of this screen only - \"Same wallpaper on every screen\" is on the right";
        return "Set as the wallpaper - drag the canvas to move it, use Zoom on the right";
    }
    public SceneLayer UseDroppedAs(string file, bool asLogo)
    {
        SceneLayer l = asLogo ? ImportImage(file) : ImportBackdrop(file);
        if (l != null) { ShowLayers(true); Toast(asLogo ? "Added as a layer - drag it where you want it" : BackdropToast()); }
        return l;
    }
}
