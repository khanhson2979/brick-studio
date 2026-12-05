// Brick Studio - left sidebar panels and the right inspector.
using System;
using System.Collections;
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
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

partial class StudioWindow
{
    // ================================================================ panel frame
    FrameworkElement PanelFrame(string title, UIElement headerRight, UIElement top, UIElement body, string footer)
    {
        DockPanel d = new DockPanel();
        DockPanel head = new DockPanel(); head.Margin = new Thickness(16, 14, 12, 10); head.Height = 28; DockPanel.SetDock(head, Dock.Top);
        if (headerRight != null) { DockPanel.SetDock(headerRight, Dock.Right); head.Children.Add(headerRight); }
        head.Children.Add(TH(title, 15, Ink));
        d.Children.Add(head);
        if (top != null) { DockPanel.SetDock(top, Dock.Top); d.Children.Add(top); }
        if (footer != null)
        {
            Border f = new Border(); f.BorderBrush = Line; f.BorderThickness = new Thickness(0, 1, 0, 0); f.Padding = new Thickness(16, 10, 16, 12); DockPanel.SetDock(f, Dock.Bottom);
            TextBlock t = T(footer, 12, Titan); t.TextWrapping = TextWrapping.Wrap; t.LineHeight = 17; f.Child = t;
            d.Children.Add(f);
        }
        d.Children.Add(body);
        return d;
    }
    static ScrollViewer Scroll(UIElement content)
    {
        ScrollViewer s = new ScrollViewer(); s.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; s.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled; s.Focusable = false;
        s.Content = content; return s;
    }
    Button IconBtn(string icon, string tip, Action act)
    {
        Button b = Btn(icon, null, tip, act); b.Width = 28; b.Height = 28; return b;
    }

    // ================================================================ layers
    ListBox layerList; bool fillingLayers; Point dragStart; object dragItem;
    static string LayerIcon(SceneLayer l)
    {
        if (l.Type == "wallpaper") return "image";
        if (l.Type == "anim") return "film";
        if (l.Type == "image") return "hexagon";
        switch (l.Kind) { case "bar": return "sliders-horizontal"; case "spark": return "activity"; case "gauge": return "gauge"; case "text": return "type"; case "clock": return "clock"; default: return "hash"; }
    }
    static string LayerKind(SceneLayer l)
    {
        if (l.Type == "wallpaper") return "Wallpaper";
        if (l.Type == "anim") return "Animated backdrop";
        if (l.Type == "image") return "Image";
        switch (l.Kind) { case "sec": return "PLAN K block"; case "bar": return "Bar widget"; case "spark": return "Graph widget"; case "gauge": return "Gauge widget"; case "text": return "Text"; case "clock": return "Clock"; default: return "Value widget"; }
    }

    FrameworkElement LayersPanel()
    {
        layerList = new ListBox(); layerList.Style = S("Rows"); layerList.Margin = new Thickness(8, 0, 8, 8);
        layerList.SelectionChanged += delegate
        {
            if (fillingLayers) return;
            ListBoxItem it = layerList.SelectedItem as ListBoxItem;
            stage.Select(it == null ? null : (SceneLayer)it.Tag, false); RebuildInspector();
        };
        Button addBtn = IconBtn("plus", "Add a picture, a block or text", delegate { });
        addBtn.Click += delegate
        {
            ContextMenu m = new ContextMenu();
            m.Items.Add(MI("Picture or GIF...", null, delegate
            {
                Microsoft.Win32.OpenFileDialog dlg = new Microsoft.Win32.OpenFileDialog();
                dlg.Filter = "Pictures, GIFs and videos|*.png;*.jpg;*.jpeg;*.jfif;*.bmp;*.gif;*.tif;*.tiff;*.ico;*.webp;*.avif;*.heic;*.jxr;*.mp4;*.m4v;*.mov;*.wmv;*.avi;*.webm;*.mkv|All files|*.*";
                if (dlg.ShowDialog(this) == true) AskDropped(dlg.FileName);
            }));
            m.Items.Add(MI("Paste a picture or a picture link", "Ctrl+V", delegate { PasteAny(); }));

            m.Items.Add(new Separator());
            string group = null;
            foreach (Preset p0 in Presets)
            {
                Preset pr = p0;
                bool block = pr.Group == "PLAN K blocks";
                if (!block && pr.Id != "t-clock" && pr.Kind != "text") continue;       // blocks, a clock and plain text are all a template needs
                if (group != null && group != pr.Group) m.Items.Add(new Separator());
                group = pr.Group;
                m.Items.Add(MI(pr.Title, null, delegate { AddPreset(pr.Id, null); }));
            }
            m.PlacementTarget = addBtn; m.Placement = PlacementMode.Bottom; m.IsOpen = true;
        };
        StackPanel tools = HStack(
            addBtn,
            IconBtn("arrow-up", "Bring forward ( ] )", delegate { MoveLayer(1); }),
            IconBtn("arrow-down", "Send backward ( [ )", delegate { MoveLayer(-1); }),
            IconBtn("copy", "Duplicate (Ctrl+D)", delegate { Duplicate(); }),
            IconBtn("trash-2", "Delete (Del)", delegate { DeleteSel(); }));
        FrameworkElement p = PanelFrame("Layers", tools, null, layerList, "Top of the list is in front. Drag a row to reorder. Drop a picture or GIF anywhere on the window to add it.");
        RefreshLayers();
        return p;
    }

    void RefreshLayers()
    {
        if (layerList == null) return;
        fillingLayers = true;
        layerList.Items.Clear();
        bool dashShown = !doc.Dashboard;
        for (int i = doc.Layers.Count - 1; i >= -1; i--)
        {
            // the theme dashboard sits above the backdrop and below everything else
            if (!dashShown && (i < 0 || doc.Layers[i].Type == "wallpaper" || doc.Layers[i].Type == "anim"))
            {
                dashShown = true;
                ListBoxItem di = new ListBoxItem(); di.Tag = null; di.ToolTip = "The built-in theme. Select it to change the theme, rename titles or set how see-through its cards are.";
                DockPanel dr = new DockPanel(); dr.Background = Brushes.Transparent;
                Button de = IconBtn("eye", "Hide the dashboard", delegate { doc.Dashboard = false; Commit(); RebuildInspector(); });
                de.Width = de.Height = 26; DockPanel.SetDock(de, Dock.Right); dr.Children.Add(de);
                Ico dic = new Ico("layout-dashboard", 15); DockPanel.SetDock(dic, Dock.Left); dr.Children.Add(dic);
                TextBlock dn = new TextBlock(); dn.Text = "Dashboard · " + (doc.Theme >= 0 ? SceneDoc.ThemeNames[doc.Theme] : "Brick's theme"); dn.FontSize = 13; dn.Margin = new Thickness(10, 0, 6, 0); dn.VerticalAlignment = VerticalAlignment.Center;
                dr.Children.Add(dn); di.Content = dr;
                layerList.Items.Add(di);
                if (stage.Sel == null) layerList.SelectedItem = di;
            }
            if (i < 0) break;
            SceneLayer l = doc.Layers[i];
            ListBoxItem it = new ListBoxItem(); it.Tag = l; it.AllowDrop = true;
            DockPanel row = new DockPanel(); row.Background = Brushes.Transparent;
            Button eye = IconBtn(l.Visible ? "eye" : "eye-off", l.Visible ? "Hide" : "Show", delegate { l.Visible = !l.Visible; Commit(); });
            Button lk = IconBtn(l.Locked ? "lock" : "lock-open", l.Locked ? "Unlock" : "Lock", delegate { l.Locked = !l.Locked; Commit(); if (stage.Sel == l) RebuildInspector(); });
            eye.Width = lk.Width = 26; eye.Height = lk.Height = 26;
            if (!l.Visible) eye.Foreground = Faint; if (!l.Locked) lk.Foreground = Faint;
            DockPanel.SetDock(eye, Dock.Right); DockPanel.SetDock(lk, Dock.Right);
            row.Children.Add(eye); row.Children.Add(lk);
            Ico ic = new Ico(LayerIcon(l), 15); DockPanel.SetDock(ic, Dock.Left); row.Children.Add(ic);
            TextBlock name = new TextBlock(); name.Text = l.Name; name.FontSize = 13; name.Margin = new Thickness(10, 0, 6, 0); name.VerticalAlignment = VerticalAlignment.Center; name.TextTrimming = TextTrimming.CharacterEllipsis;
            if (!l.Visible) name.Opacity = 0.45;
            row.Children.Add(name);
            it.Content = row;
            it.MouseDoubleClick += delegate(object s, MouseButtonEventArgs e)
            {
                TextBox tb = new TextBox(); tb.Style = S("Field"); tb.Height = 26; tb.Text = l.Name; tb.Margin = new Thickness(6, 0, 6, 0); tb.MaxLength = 28;
                row.Children.Remove(name); row.Children.Add(tb);
                bool done = false;
                Action finish = delegate { if (done) return; done = true; string v = tb.Text.Trim(); if (v.Length > 0) l.Name = v; Commit(); RefreshLayers(); if (stage.Sel == l) RebuildInspector(); };
                tb.KeyDown += delegate(object s2, KeyEventArgs e2) { if (e2.Key == Key.Enter || e2.Key == Key.Escape) { finish(); e2.Handled = true; } };
                tb.LostKeyboardFocus += delegate { finish(); };
                tb.Focus(); tb.SelectAll(); e.Handled = true;
            };
            it.PreviewMouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { dragStart = e.GetPosition(null); dragItem = it; };
            it.PreviewMouseMove += delegate(object s, MouseEventArgs e)
            {
                if (e.LeftButton != MouseButtonState.Pressed || dragItem != it || Keyboard.FocusedElement is TextBox) return;
                Point p = e.GetPosition(null);
                if (Math.Abs(p.X - dragStart.X) + Math.Abs(p.Y - dragStart.Y) < 8) return;
                dragItem = null;
                DragDrop.DoDragDrop(it, new DataObject("pcmon-layer", l.Id), DragDropEffects.Move);
            };
            it.DragOver += delegate(object s, DragEventArgs e) { e.Effects = e.Data.GetDataPresent("pcmon-layer") ? DragDropEffects.Move : DragDropEffects.None; e.Handled = true; };
            it.Drop += delegate(object s, DragEventArgs e)
            {
                if (!e.Data.GetDataPresent("pcmon-layer")) return;
                string did = (string)e.Data.GetData("pcmon-layer");
                SceneLayer src = doc.Layers.Find(delegate(SceneLayer q) { return q.Id == did; });
                if (src != null && src != l) { stage.Select(src, false); MoveLayerTo(src, doc.Layers.IndexOf(l)); RebuildInspector(); }
                e.Handled = true;
            };
            it.MouseRightButtonUp += delegate { layerList.SelectedItem = it; ShowLayerMenu(it); };
            layerList.Items.Add(it);
            if (l == stage.Sel) layerList.SelectedItem = it;
        }
        if (doc.Layers.Count == 0 && !doc.Dashboard)
        {
            ListBoxItem e0 = new ListBoxItem(); e0.IsEnabled = false; e0.Content = T("No layers yet", 12, Titan); layerList.Items.Add(e0);
        }
        fillingLayers = false;
    }

    // ================================================================ sensors and thumbnails

    static string SensorName(string id)
    {
        switch (id)
        {
            case "cpu": return "CPU load"; case "cput": return "CPU temperature"; case "cpuf": return "CPU clock";
            case "gpu": return "GPU load"; case "gput": return "GPU temperature"; case "gpuw": return "GPU power"; case "cpuw": return "CPU power"; case "sysw": return "Whole-PC power (estimate)";
            case "vram": return "VRAM used %"; case "vramu": return "VRAM used GB"; case "ram": return "Memory used %"; case "ramu": return "Memory used GB";
            case "pump": return "Pump speed"; case "wtemp": return "Coolant temperature"; case "flow": return "Coolant flow"; case "gpufan": return "GPU fan";
            case "dn": return "Download MB/s"; case "up": return "Upload MB/s"; default: return "No sensor";
        }
    }
    static readonly string[] SensorIds = { "cpu", "cput", "cpuf", "gpu", "gput", "gpuw", "cpuw", "sysw", "vram", "vramu", "ram", "ramu", "pump", "wtemp", "flow", "gpufan", "dn", "up" };

    // thumbnails are real output of the production renderer, made once per session in the background
    void BuildThumbs()
    {
        ThreadPool.QueueUserWorkItem(delegate
        {
            PreviewHost h = new PreviewHost();
            try
            {
                string dir = SceneOps.ThumbRoot; Directory.CreateDirectory(dir);
                Random rnd = new Random(7);
                for (int i = 0; i < 40; i++)        // give the graphs some history to draw
                {
                    string line = "pcmon1 host=SAMPLE time=12:00:00 cpu=" + (25 + rnd.Next(40)) + " cput=58 cpuf=4.50 gpu=" + (40 + rnd.Next(45)) + " gput=61 gpuw=220 ramu=" + (10 + rnd.Next(6)) + " ramt=32 vramu=6 vramt=12 pump=3000 wtemp=30";
                    h.Render(dir, "pcscene1 bg=1B1E1B\n", line, 0, 1000);
                }
                BuildTemplateThumbs(h, dir);
            }
            catch { }
            finally { h.Dispose(); }
        });
    }

    void LoadThumb(Image img, string file)
    {
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                string src = file;
                if (!File.Exists(src)) return;
                BitmapImage bi = new BitmapImage(); bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.DecodePixelWidth = 280; bi.UriSource = new Uri(src); bi.EndInit(); bi.Freeze();
                Dispatcher.BeginInvoke((Action)delegate { img.Source = bi; img.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))); });
            }
            catch { }
        });
    }




    // ================================================================ inspector
    TextBox fx, fy, fw, fh; TextBlock sensorValue; string sensorValueId;

    void RefreshTransformFields()
    {
        SceneLayer s = stage.Sel; if (s == null || fx == null) return;
        if (!fx.IsKeyboardFocused) fx.Text = s.X.ToString(); if (!fy.IsKeyboardFocused) fy.Text = s.Y.ToString();
        if (fw != null && !fw.IsKeyboardFocused) fw.Text = s.W.ToString(); if (fh != null && !fh.IsKeyboardFocused) fh.Text = s.H.ToString();
    }

    Expander Group(string title, bool open, params UIElement[] rows)
    {
        Expander e = new Expander(); e.Style = S("Group"); e.IsExpanded = open;
        TextBlock h = Caps(title); h.Foreground = Soft; e.Header = h;
        StackPanel p = new StackPanel();
        for (int i = 0; i < rows.Length; i++) { FrameworkElement fe = rows[i] as FrameworkElement; if (fe != null && i > 0) fe.Margin = new Thickness(fe.Margin.Left, fe.Margin.Top + 10, fe.Margin.Right, fe.Margin.Bottom); p.Children.Add(rows[i]); }
        e.Content = p;
        return e;
    }
    static Grid Two(UIElement a, UIElement b)
    {
        Grid g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(a, 0); g.Children.Add(a);
        if (b != null) { Grid.SetColumn(b, 2); g.Children.Add(b); }
        return g;
    }
    FrameworkElement Labeled(string label, FrameworkElement control)
    {
        DockPanel d = new DockPanel();
        TextBlock l = T(label, 12, Titan); l.Width = 68; DockPanel.SetDock(l, Dock.Left); d.Children.Add(l);
        d.Children.Add(control);
        return d;
    }

    FrameworkElement NumField(string label, Func<int> get, Action<int> set, int min, int max, out TextBox box)
    {
        Grid g = new Grid();
        TextBox tb = new TextBox(); tb.Style = S("Field"); tb.FontFamily = Mono; tb.FontSize = 12; tb.Padding = new Thickness(28, 0, 6, 0); tb.Text = get().ToString();
        TextBlock l = T(label, 11, Titan); l.Margin = new Thickness(10, 0, 0, 0); l.HorizontalAlignment = HorizontalAlignment.Left; l.IsHitTestVisible = false;
        Action<int> apply = delegate(int delta)
        {
            int v; if (!int.TryParse(tb.Text.Trim(), out v)) v = get();
            v = Math.Max(min, Math.Min(max, v + delta));
            tb.Text = v.ToString();
            if (v != get()) { set(v); if (stage.Sel != null && stage.Sel.Type == "image") ResizeImageIfNeeded(); Commit(); RefreshTransformFields(); }
        };
        tb.LostKeyboardFocus += delegate { apply(0); };
        tb.PreviewKeyDown += delegate(object s, KeyEventArgs e)
        {
            int step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 8 : 1;
            if (e.Key == Key.Enter) { apply(0); tb.SelectAll(); e.Handled = true; }
            else if (e.Key == Key.Up) { apply(step); e.Handled = true; }
            else if (e.Key == Key.Down) { apply(-step); e.Handled = true; }
            else if (e.Key == Key.Escape) { tb.Text = get().ToString(); stage.Focus(); e.Handled = true; }
        };
        tb.MouseWheel += delegate(object s, MouseWheelEventArgs e) { if (tb.IsKeyboardFocused) { apply(e.Delta > 0 ? 1 : -1); e.Handled = true; } };
        g.Children.Add(tb); g.Children.Add(l);
        box = tb;
        return g;
    }
    FrameworkElement TextField(string label, Func<string> get, Action<string> set, int maxLen)
    {
        TextBox tb = new TextBox(); tb.Style = S("Field"); tb.Text = get(); tb.MaxLength = maxLen;
        Action apply = delegate { if (tb.Text != get()) { set(tb.Text); Commit(); RefreshLayers(); } };
        tb.LostKeyboardFocus += delegate { apply(); };
        tb.TextChanged += delegate { if (tb.IsKeyboardFocused) { set(tb.Text); Dirty(); } };
        tb.PreviewKeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Enter) { apply(); tb.SelectAll(); e.Handled = true; } };
        return label == null ? (FrameworkElement)tb : Labeled(label, tb);
    }
    FrameworkElement SliderRow(string label, double min, double max, double val, Action<double> set, Func<double, string> fmt, out Slider slider)
    {
        DockPanel d = new DockPanel();
        TextBlock l = T(label, 12, Titan); l.Width = 68; DockPanel.SetDock(l, Dock.Left); d.Children.Add(l);
        TextBlock v = TM(fmt(val), 12, Ink); v.Width = 42; v.TextAlignment = TextAlignment.Right; DockPanel.SetDock(v, Dock.Right); d.Children.Add(v);
        Slider s = new Slider(); s.Style = S("Thin"); s.Minimum = min; s.Maximum = max; s.Value = val; s.SmallChange = 1; s.LargeChange = Math.Max(1, (max - min) / 10); s.IsSnapToTickEnabled = true; s.TickFrequency = 1; s.Margin = new Thickness(0, 0, 8, 0);
        s.ValueChanged += delegate { v.Text = fmt(s.Value); set(s.Value); Dirty(); };
        s.LostMouseCapture += delegate { Commit(); };
        s.KeyUp += delegate { Commit(); };
        d.Children.Add(s);
        slider = s;
        return d;
    }
    FrameworkElement SliderRow(string label, double min, double max, double val, Action<double> set, Func<double, string> fmt) { Slider s; return SliderRow(label, min, max, val, set, fmt, out s); }

    FrameworkElement SegRow(string[] labels, string[] icons, int sel, Action<int> set)
    {
        Border b = new Border(); b.Background = FieldBg; b.CornerRadius = new CornerRadius(7); b.Padding = new Thickness(3); b.Height = 30;
        UniformGrid g = new UniformGrid(); g.Rows = 1; string grp = "seg" + Guid.NewGuid().ToString("N");
        for (int i = 0; i < labels.Length; i++)
        {
            int idx = i;
            RadioButton r = new RadioButton(); r.Style = S("Seg"); r.GroupName = grp; r.Padding = new Thickness(2, 0, 2, 0); r.IsChecked = i == sel; r.ToolTip = labels[i];
            if (icons != null) r.Content = new Ico(icons[i], 15); else r.Content = new TextBlock { Text = labels[i], FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            r.Click += delegate { set(idx); };
            g.Children.Add(r);
        }
        b.Child = g; return b;
    }
    FrameworkElement SwitchRow(string label, bool on, Action<bool> set)
    {
        CheckBox sw = new CheckBox(); sw.Style = S("Switch"); sw.Content = label; sw.IsChecked = on;
        sw.Checked += delegate { set(true); }; sw.Unchecked += delegate { set(false); };
        return sw;
    }

    static readonly string[] Palette = { "E8E6DD", "C3D2A5", "858B87", "202320", "000000", "FFFFFF", "D98C5F", "E5C07B", "7FB7C9", "6FA8DC", "B48EAD", "E06C75", "98C379", "56B6C2", "F2A65A", "FF5C57", "0A0E0C", "14181C", "1B1F1A", "2E332E", "4A504B", "9BA19D", "D2DFB8", "F4F1E8" };
    static bool ValidHex(string s) { if (s == null || s.Length != 6) return false; foreach (char c in s) if (!Uri.IsHexDigit(c)) return false; return true; }
    Button Swatch(string hex, double size, Action act)
    {
        Button b = new Button(); b.Width = size; b.Height = size; b.Cursor = Cursors.Hand; b.ToolTip = "#" + hex; b.FocusVisualStyle = null;
        Border bd = new Border(); bd.CornerRadius = new CornerRadius(5); bd.Background = Hex(hex); bd.BorderBrush = Hex("4A504B"); bd.BorderThickness = new Thickness(1);
        ControlTemplate ct = new ControlTemplate(typeof(Button)); FrameworkElementFactory f = new FrameworkElementFactory(typeof(ContentPresenter)); ct.VisualTree = f; b.Template = ct;
        b.Content = bd; b.Click += delegate { act(); };
        return b;
    }
    FrameworkElement ColorRow(string label, Func<string> get, Action<string> set)
    {
        DockPanel d = new DockPanel();
        TextBlock l = T(label, 12, Titan); l.Width = 68; DockPanel.SetDock(l, Dock.Left); d.Children.Add(l);
        TextBox tb = new TextBox(); tb.Style = S("Field"); tb.FontFamily = Mono; tb.FontSize = 12; tb.Width = 78; tb.MaxLength = 6; tb.Text = get(); tb.CharacterCasing = CharacterCasing.Upper;
        Button sw = null;
        Action<string> apply = delegate(string hex)
        {
            hex = hex.Trim().TrimStart('#').ToUpperInvariant();
            if (!ValidHex(hex)) { tb.Text = get(); return; }
            tb.Text = hex; ((Border)sw.Content).Background = Hex(hex);
            if (hex != get()) { set(hex); Commit(); }
        };
        Popup pop = new Popup(); pop.StaysOpen = false; pop.AllowsTransparency = true; pop.Placement = PlacementMode.Bottom; pop.VerticalOffset = 6; pop.PopupAnimation = PopupAnimation.Fade;
        Border pb = new Border(); pb.Background = Hex("262A26"); pb.BorderBrush = Hex("3F453F"); pb.BorderThickness = new Thickness(1); pb.CornerRadius = new CornerRadius(8); pb.Padding = new Thickness(8); pb.Margin = new Thickness(0, 0, 8, 8);
        UniformGrid ug = new UniformGrid(); ug.Columns = 8;
        foreach (string c0 in Palette) { string c = c0; ug.Children.Add(M(Swatch(c, 22, delegate { apply(c); pop.IsOpen = false; }), 2, 2, 2, 2)); }
        pb.Child = ug; pop.Child = pb;
        sw = Swatch(ValidHex(get()) ? get() : "000000", 24, delegate { pop.IsOpen = true; });
        sw.ToolTip = "Pick a colour"; pop.PlacementTarget = sw;
        tb.LostKeyboardFocus += delegate { apply(tb.Text); };
        tb.PreviewKeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Enter) { apply(tb.Text); tb.SelectAll(); e.Handled = true; } };
        StackPanel sp = HStack(sw, M(tb, 8, 0, 0, 0), pop);
        // quick picks: the four PLAN K colours
        foreach (string q0 in new string[] { "E8E6DD", "C3D2A5", "858B87" }) { string q = q0; sp.Children.Add(M(Swatch(q, 16, delegate { apply(q); }), q == "E8E6DD" ? 10 : 5, 0, 0, 0)); }
        d.Children.Add(sp);
        return d;
    }
    ComboBox Combo(string[] items, int sel, Action<int> set)
    {
        ComboBox c = new ComboBox(); c.Style = S("Combo");
        foreach (string s in items) c.Items.Add(s);
        c.SelectedIndex = sel;
        c.SelectionChanged += delegate { if (c.SelectedIndex >= 0) set(c.SelectedIndex); };
        return c;
    }

    public void RebuildInspector()
    {
        fx = fy = fw = fh = null; sensorValue = null; sensorValueId = null;
        SceneLayer l = stage.Sel;
        DockPanel d = new DockPanel();
        StackPanel body = new StackPanel();

        // header
        Border head = new Border(); head.BorderBrush = Line; head.BorderThickness = new Thickness(0, 0, 0, 1); head.Padding = new Thickness(16, 12, 10, 12); DockPanel.SetDock(head, Dock.Top);
        DockPanel hd = new DockPanel(); head.Child = hd;
        Border tile = new Border(); tile.Width = 32; tile.Height = 32; tile.CornerRadius = new CornerRadius(7); tile.Background = Bg2; DockPanel.SetDock(tile, Dock.Left);
        Ico ti = new Ico(l == null ? "clapperboard" : LayerIcon(l), 16); ti.HorizontalAlignment = HorizontalAlignment.Center; ti.SetValue(Ico.ForegroundProperty, Matcha); tile.Child = ti;
        hd.Children.Add(tile);
        StackPanel names = new StackPanel(); names.Margin = new Thickness(10, 0, 0, 0); names.VerticalAlignment = VerticalAlignment.Center;
        if (l == null)
        {
            names.Children.Add(TH("Scene", 14, Ink)); names.Children.Add(M(T("Nothing selected", 11, Titan), 0, 2, 0, 0));
            hd.Children.Add(names);
        }
        else
        {
            StackPanel acts = HStack(
                IconBtn(l.Locked ? "lock" : "lock-open", l.Locked ? "Unlock (Ctrl+L)" : "Lock (Ctrl+L)", delegate { l.Locked = !l.Locked; Commit(); RebuildInspector(); }),
                IconBtn(l.Visible ? "eye" : "eye-off", l.Visible ? "Hide (Ctrl+H)" : "Show (Ctrl+H)", delegate { l.Visible = !l.Visible; Commit(); RebuildInspector(); }),
                IconBtn("trash-2", "Delete (Del)", delegate { DeleteSel(); }));
            DockPanel.SetDock(acts, Dock.Right); hd.Children.Add(acts);
            TextBlock nm = TH(l.Name, 14, Ink); nm.TextTrimming = TextTrimming.CharacterEllipsis; names.Children.Add(nm);
            names.Children.Add(M(T(LayerKind(l), 11, Titan), 0, 2, 0, 0));
            hd.Children.Add(names);
        }
        d.Children.Add(head);

        if (l == null)
        {
            body.Children.Add(Group("Canvas", true,
                Labeled("Size", TM("1024 × 768", 12, Ink)),
                ColorRow("Colour", delegate { return doc.Background; }, delegate(string c) { doc.Background = c; }),
                Labeled("Layers", TM(doc.Layers.Count.ToString(), 12, Ink))));
            ThemeGroups(body);
            body.Children.Add(Group("Screen effects", false,
                SwitchRow("Vignette (darker edges)", doc.Vignette, delegate(bool v) { doc.Vignette = v; Commit(); }),
                SwitchRow("Scan lines", doc.Scanlines, delegate(bool v) { doc.Scanlines = v; Commit(); })));
            List<UIElement> dr = new List<UIElement>();
            dr.Add(SwitchRow("Built-in theme dashboard", doc.Dashboard, delegate(bool v) { doc.Dashboard = v; Commit(); RebuildInspector(); }));
            if (doc.Dashboard)
            {
                string[] tn = new string[SceneDoc.ThemeNames.Length + 1]; tn[0] = "Keep the Brick's theme"; Array.Copy(SceneDoc.ThemeNames, 0, tn, 1, SceneDoc.ThemeNames.Length);
                dr.Add(Labeled("Theme", Combo(tn, doc.Theme + 1, delegate(int i) { doc.Theme = i - 1; Commit(); })));
                dr.Add(SliderRow("Cards", 0, 255, doc.DashAlpha, delegate(double v) { doc.DashAlpha = (int)v; }, delegate(double v) { return Math.Round(v / 2.55) + "%"; }));
                dr.Add(SliderRow("Text shadow", 0, 3, doc.TextShadow, delegate(double v) { doc.TextShadow = (int)v; }, delegate(double v) { return v < 0.5 ? "Off" : v.ToString("0") + " px"; }));
                Button sp = Btn("layers", "Convert to separate widgets", "Replaces the built-in dashboard with separate widgets in the theme's colours that you can move, resize, restyle or delete", delegate { SplitDashboard(); });
                sp.Height = 28; sp.HorizontalAlignment = HorizontalAlignment.Left; sp.Margin = new Thickness(-10, 0, 0, 0); dr.Add(sp);
            }
            if (doc.Dashboard)
            {
                Button cv = new Button(); cv.Style = S("Primary"); cv.Content = "Make blocks editable"; cv.HorizontalAlignment = HorizontalAlignment.Left; cv.Click += delegate { ConvertToBlocks(); };
                TextBlock cn = T("This is a one-piece dashboard: its parts cannot be switched off or moved. Convert it to the PLAN K layout made of blocks (3 screens) to hide what your PC does not have and reorder the rest. Titles, wallpaper and logos are kept.", 12, Dim);
                cn.TextWrapping = TextWrapping.Wrap; cn.LineHeight = 17; cn.Margin = new Thickness(0, 0, 0, 10);
                body.Children.Add(Group("Choose what is shown", true, cn, cv));
                body.Children.Add(Group("Classic dashboard", true, dr.ToArray()));
            }
            if (doc.Dashboard)
            {
                List<UIElement> lr = new List<UIElement>();
                foreach (string k0 in SceneDoc.LabelKeys)
                {
                    string k = k0;
                    lr.Add(TextField(k == "HOST" ? "PC name" : k, delegate { string v; return doc.Labels.TryGetValue(k, out v) ? v : ""; }, delegate(string v) { v = v.Trim().ToUpperInvariant(); if (v.Length == 0) doc.Labels.Remove(k); else doc.Labels[k] = v; }, 12));
                }
                TextBlock ln = T("Leave a field empty to keep the built-in title. Up to 12 characters.", 11, Titan); ln.TextWrapping = TextWrapping.Wrap; ln.LineHeight = 16; lr.Add(ln);
                body.Children.Add(Group("Rename titles", true, lr.ToArray()));
            }
            StackPanel keys = new StackPanel();
            string[,] ks = { { "Move 1 px / 8 px", "Arrows / Shift" }, { "Free move (no snap)", "Hold Alt" }, { "Zoom", "Ctrl + wheel" }, { "Pan", "Space + drag" }, { "Duplicate", "Ctrl + D" }, { "Order", "[  ]" }, { "Apply to Brick", "Ctrl + Enter" } };
            for (int i = 0; i < ks.GetLength(0); i++)
            {
                DockPanel r = new DockPanel(); r.Margin = new Thickness(0, i == 0 ? 0 : 7, 0, 0);
                TextBlock k = TM(ks[i, 1], 11, Soft); DockPanel.SetDock(k, Dock.Right); r.Children.Add(k);
                r.Children.Add(T(ks[i, 0], 12, Titan)); keys.Children.Add(r);
            }
            body.Children.Add(Group("Shortcuts", true, keys));
        }
        else if (l.Type == "widget") WidgetInspector(body, l);
        else if (l.Type == "image")
        {
            body.Children.Add(TransformGroup(l, true));
            if (File.Exists(l.Source))
            {
                // what happens when the box does not have the picture's proportions: never squeezed unless asked for
                string[] scs = { "fit", "crop", "stretch" };
                int sci = Math.Max(0, Array.IndexOf(scs, l.Scale));
                string[] scn = {
                    "The picture keeps its proportions: W and H change together, nothing is cut off.",
                    "The picture fills the box you set and is never squeezed; what does not fit is cut off at the edges.",
                    "The picture is squeezed to the box, so it can look too wide or too tall." };
                Button cover = Btn("maximize", "Cover the whole screen", "Make this picture fill the screen without squeezing it (the edges that do not fit are cut off)", delegate
                {
                    l.Scale = "crop"; l.X = 0; l.Y = 0; l.W = SceneOps.CW; l.H = SceneOps.CH;
                    try { RasterImage(l); } catch { }
                    Commit(); RebuildInspector();
                });
                cover.Height = 28; cover.HorizontalAlignment = HorizontalAlignment.Left; cover.Margin = new Thickness(-10, 0, 0, 0);
                body.Children.Add(Group("Shape", true,
                    SegRow(new string[] { "Whole", "Fill box", "Stretch" }, null, sci, delegate(int i) { l.Scale = scs[i]; try { RasterImage(l); } catch { } Commit(); RebuildInspector(); }),
                    M(Wrap(T(scn[sci], 12, Titan)), 0, 6, 0, 0),
                    cover));
            }
            body.Children.Add(Group("Appearance", true, SliderRow("Opacity", 0, 255, l.Opacity, delegate(double v) { l.Opacity = (int)v; }, delegate(double v) { return Math.Round(v / 2.55) + "%"; })));
            if (File.Exists(l.Source))
            {
                bool tinted = l.Tint != null && l.Tint.Length == 6;
                List<UIElement> cr = new List<UIElement>();
                cr.Add(SwitchRow("Hide the background colour", l.KeyBg, delegate(bool v) { l.KeyBg = v; try { RasterImage(l); } catch { } Commit(); }));
                cr.Add(SwitchRow("One colour (keeps the shape)", tinted, delegate(bool v) { l.Tint = v ? ThemeAccent[doc.Theme >= 0 ? doc.Theme : 0] : ""; try { RasterImage(l); } catch { } Commit(); RebuildInspector(); }));
                if (tinted)
                {
                    cr.Add(ColorRow("Colour", delegate { return l.Tint; }, delegate(string c) { l.Tint = c; try { RasterImage(l); } catch { } }));
                    Button mt = Btn("sparkles", "Match the theme", "Use the accent colour of the scene's theme", delegate { l.Tint = ThemeAccent[doc.Theme >= 0 ? doc.Theme : 0]; try { RasterImage(l); } catch { } Commit(); RebuildInspector(); });
                    mt.Height = 28; mt.HorizontalAlignment = HorizontalAlignment.Left; mt.Margin = new Thickness(-10, 0, 0, 0); cr.Add(mt);
                }
                body.Children.Add(Group("Colour", true, cr.ToArray()));
            }
            string[] fxs = { "none", "glitch", "compute", "pulse", "blink", "float" };
            List<UIElement> fr = new List<UIElement>();
            fr.Add(Labeled("Effect", Combo(new string[] { "None", "Glitch", "Data readout", "Pulse", "Blink", "Float" }, Math.Max(0, Array.IndexOf(fxs, l.Fx)), delegate(int i) { l.Fx = fxs[i]; Commit(); RebuildInspector(); })));
            if (l.Fx != "none")
            {
                fr.Add(SliderRow("Every", 5, 300, l.FxEvery / 100.0, delegate(double v) { l.FxEvery = (int)v * 100; if (l.FxLasts > l.FxEvery) l.FxLasts = l.FxEvery; }, delegate(double v) { return (v / 10).ToString("0.0", CultureInfo.InvariantCulture) + " s"; }));
                fr.Add(SliderRow("Lasts", 1, 300, l.FxLasts / 100.0, delegate(double v) { l.FxLasts = Math.Min((int)v * 100, l.FxEvery); }, delegate(double v) { return (v / 10).ToString("0.0", CultureInfo.InvariantCulture) + " s"; }));
                TextBlock fn = T("The effect plays for \"Lasts\" at the start of each \"Every\" interval. Set both equal to run it all the time.", 11, Titan); fn.TextWrapping = TextWrapping.Wrap; fn.LineHeight = 16; fr.Add(fn);
            }
            body.Children.Add(Group("Effect", true, fr.ToArray()));
            string[] lv = { "Off", "Soft", "Medium", "Strong" };
            body.Children.Add(Group("Stand out", true,
                SliderRow("Shadow", 0, 3, l.Shadow, delegate(double v) { l.Shadow = (int)Math.Round(v); Commit(); }, delegate(double v) { return lv[(int)Math.Round(v)]; }),
                SliderRow("Glow", 0, 3, l.Glow, delegate(double v) { l.Glow = (int)Math.Round(v); Commit(); }, delegate(double v) { return lv[(int)Math.Round(v)]; }),
                M(Wrap(T("Drawn under the logo by the Brick itself, so it lifts off any wallpaper.", 12, Titan)), 0, 6, 0, 0)));
            TextBlock src = T(l.Source, 11, Titan); src.TextWrapping = TextWrapping.Wrap;
            body.Children.Add(Group("Advanced", false, Labeled("Source", src), Labeled("Layer id", TM(l.Id, 12, Soft))));
        }
        else
        {
            int fr, ms; bool an = l.Type == "anim" && SceneOps.AnimInfo(Path.Combine(sceneDir, l.Asset), out fr, out ms);
            fr = animFrames; ms = animMs;
            if (l.Type == "wallpaper" && File.Exists(l.Source))
            {
                Action redo = delegate { RasterBackdrop(l); Commit(); };
                Slider z, px, py;
                FrameworkElement zr = SliderRow("Zoom", 100, 400, l.Zoom, delegate(double v) { l.Zoom = (int)v; }, delegate(double v) { return v.ToString("0") + "%"; }, out z);
                FrameworkElement xr = SliderRow("Left-right", -100, 100, l.PanX, delegate(double v) { l.PanX = (int)v; }, delegate(double v) { return v.ToString("0"); }, out px);
                FrameworkElement yr = SliderRow("Up-down", -100, 100, l.PanY, delegate(double v) { l.PanY = (int)v; }, delegate(double v) { return v.ToString("0"); }, out py);
                foreach (Slider s0 in new Slider[] { z, px, py }) { s0.LostMouseCapture += delegate { redo(); }; s0.KeyUp += delegate { redo(); }; }
                Button reset = Btn("maximize", "Fill the screen", "No bars: the picture covers the whole screen, centred", delegate { l.Fit = "fill"; l.Zoom = 100; l.PanX = 0; l.PanY = 0; redo(); RebuildInspector(); });
                reset.Height = 28; reset.HorizontalAlignment = HorizontalAlignment.Left; reset.Margin = new Thickness(-10, 0, 0, 0);
                body.Children.Add(Group("Picture", true,
                    SegRow(new string[] { "Fill screen", "Whole picture" }, null, l.Fit == "fit" ? 1 : 0, delegate(int i) { l.Fit = i == 1 ? "fit" : "fill"; redo(); }),
                    zr, xr, yr, reset));
            }
            body.Children.Add(Group("Appearance", true, SliderRow("Dim", 0, 200, l.Scrim, delegate(double v) { l.Scrim = (int)v; }, delegate(double v) { return Math.Round(v / 2.55) + "%"; })));
            if (doc.Screens.Count > 1)
                body.Children.Add(Group("Screens", true,
                    SwitchRow("Same wallpaper on every screen", doc.SharedBackdrop, delegate(bool v)
                    {
                        doc.SharedBackdrop = v; Commit();
                        Toast(v ? "Every screen now shows this wallpaper" : "Each screen keeps its own wallpaper - change or remove it screen by screen");
                    }),
                    M(Wrap(T("Off: this wallpaper belongs to this screen only, and the other screens can have another picture or none. On: the other screens take over this one.", 12, Titan)), 0, 6, 0, 0)));
            if (an)
                body.Children.Add(Group("Animation", true,
                    Labeled("Frames", TM(fr.ToString(), 12, Ink)),
                    Labeled("Length", TM((ms / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " s", 12, Ink)),
                    Labeled("Rate", TM(ms > 0 ? (fr * 1000.0 / ms).ToString("0.#", CultureInfo.InvariantCulture) + " fps" : "-", 12, Ink)),
                    Labeled("On Brick", TM((new FileInfo(Path.Combine(sceneDir, l.Asset)).Length / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB", 12, Ink))));
            TextBlock src = T(l.Source, 11, Titan); src.TextWrapping = TextWrapping.Wrap;
            body.Children.Add(Group("Advanced", false, Labeled("Source", src), Labeled("Layer id", TM(l.Id, 12, Soft))));
        }
        d.Children.Add(Scroll(body));
        inspHost.Content = d;
        d.BeginAnimation(OpacityProperty, new DoubleAnimation(0.4, 1, TimeSpan.FromMilliseconds(140)));
    }

    Expander TransformGroup(SceneLayer l, bool size)
    {
        FrameworkElement x = NumField("X", delegate { return l.X; }, delegate(int v) { l.X = v; }, -2000, 2000, out fx);
        FrameworkElement y = NumField("Y", delegate { return l.Y; }, delegate(int v) { l.Y = v; }, -2000, 2000, out fy);
        FrameworkElement w = NumField("W", delegate { return l.W; }, delegate(int v) { l.W = v; }, 40, 1024, out fw);
        FrameworkElement h = NumField("H", delegate { return l.H; }, delegate(int v) { l.H = v; }, 30, 768, out fh);
        Button ch = Btn("align-center", "Centre H", "Centre on the canvas, left to right", delegate { AlignSel(0); });
        Button cv = Btn("align-center", "Centre V", "Centre on the canvas, top to bottom", delegate { AlignSel(1); });
        ((Ico)((StackPanel)cv.Content).Children[0]).LayoutTransform = new RotateTransform(90);
        ch.Height = 28; cv.Height = 28;
        UniformGrid ag = new UniformGrid(); ag.Rows = 1; ag.Margin = new Thickness(-10, 0, -10, -4);
        ag.Children.Add(ch); ag.Children.Add(cv);
        FrameworkElement corner = Labeled("Corner", SegRow(new string[] { "Top left", "Top right", "Bottom left", "Bottom right" }, new string[] { "arrow-up-left", "arrow-up-right", "arrow-down-left", "arrow-down-right" }, -1, delegate(int i)
        {
            const int m = 16;
            l.X = i % 2 == 0 ? m : SceneOps.CW - l.W - m; l.Y = i < 2 ? m : SceneOps.CH - l.H - m;
            Commit(); RefreshTransformFields();
        }));
        return Group("Transform", true, Two(x, y), Two(w, h), ag, corner);
    }

    void WidgetInspector(StackPanel body, SceneLayer l)
    {
        if (l.Kind == "sec") { SecInspector(body, l); return; }
        body.Children.Add(TransformGroup(l, true));
        bool hasSensor = l.Kind != "text" && l.Kind != "clock";

        // sensor binding
        if (hasSensor)
        {
            string[] names = new string[SensorIds.Length]; for (int i = 0; i < names.Length; i++) names[i] = SensorName(SensorIds[i]);
            ComboBox sc = Combo(names, Math.Max(0, Array.IndexOf(SensorIds, l.Sensor)), delegate(int i) { l.Sensor = SensorIds[i]; sensorValueId = l.Sensor; Commit(); });
            sensorValue = TM("--", 12, Matcha); sensorValue.Width = 64; sensorValue.TextAlignment = TextAlignment.Right; sensorValueId = l.Sensor;
            DockPanel sr = new DockPanel(); DockPanel.SetDock(sensorValue, Dock.Right); sr.Children.Add(sensorValue); sr.Children.Add(sc);
            List<UIElement> rows = new List<UIElement>();
            rows.Add(sr);
            Grid lu = new Grid(); lu.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); lu.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) }); lu.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
            FrameworkElement lf = TextField(null, delegate { return l.Label; }, delegate(string v) { l.Label = v; }, 24); lf.ToolTip = "Label shown on the widget";
            FrameworkElement uf = TextField(null, delegate { return l.Unit; }, delegate(string v) { l.Unit = v; }, 6); uf.ToolTip = "Unit shown after the number";
            Grid.SetColumn(uf, 2); lu.Children.Add(lf); lu.Children.Add(uf);
            rows.Add(Labeled("Label · unit", lu));
            rows.Add(Labeled("Decimals", SegRow(new string[] { "0", "1", "2" }, null, l.Decimals, delegate(int v) { l.Decimals = v; Commit(); })));
            if (l.Kind == "bar" || l.Kind == "gauge")
            {
                TextBox t1, t2;
                rows.Add(Two(NumField("Min", delegate { return (int)l.Min; }, delegate(int v) { l.Min = v; }, -100000, 100000, out t1), NumField("Max", delegate { return (int)l.Max; }, delegate(int v) { l.Max = v; }, -100000, 100000, out t2)));
            }
            body.Children.Add(Group("Sensor", true, rows.ToArray()));
        }
        else if (l.Kind == "text")
            body.Children.Add(Group("Text", true, TextField(null, delegate { return l.Text; }, delegate(string v) { l.Text = v; }, 40)));

        // typography (added after the surface groups; text-only widgets open it by default)
        UIElement typo;
        if (l.Kind != "spark" && l.Kind != "bar")
            typo = Group("Typography", !hasSensor,
                Labeled("Size", SegRow(new string[] { "S", "M", "L", "XL" }, null, l.FontSize, delegate(int v) { l.FontSize = v; Commit(); })),
                l.Kind == "gauge" ? (UIElement)new Border() : Labeled("Align", SegRow(new string[] { "Left", "Centre", "Right" }, new string[] { "align-left", "align-center", "align-right" }, l.Align, delegate(int v) { l.Align = v; Commit(); })),
                ColorRow("Text", delegate { return l.Fg; }, delegate(string c) { l.Fg = c; }),
                ColorRow("Accent", delegate { return l.Accent; }, delegate(string c) { l.Accent = c; }));
        else
            typo = Group("Typography", false,
                ColorRow("Text", delegate { return l.Fg; }, delegate(string c) { l.Fg = c; }),
                ColorRow("Accent", delegate { return l.Accent; }, delegate(string c) { l.Accent = c; }));

        // appearance
        string[] surf = { "none", "glass", "frost", "solid", "outline" };
        bool filled = l.Surface == "glass" || l.Surface == "frost" || l.Surface == "solid";
        List<UIElement> ap = new List<UIElement>();
        ap.Add(SegRow(new string[] { "None", "Glass", "Frost", "Solid", "Line" }, null, Math.Max(0, Array.IndexOf(surf, l.Surface)), delegate(int v) { l.Surface = surf[v]; Commit(); RebuildInspector(); }));
        if (filled) ap.Add(ColorRow("Fill", delegate { return l.BgColor; }, delegate(string c) { l.BgColor = c; }));
        if (l.Surface == "glass" || l.Surface == "frost") ap.Add(SliderRow("Opacity", 0, 255, l.BgAlpha, delegate(double v) { l.BgAlpha = (int)v; }, delegate(double v) { return Math.Round(v / 2.55) + "%"; }));
        if (l.Surface != "none") ap.Add(SliderRow("Radius", 0, 60, l.Radius, delegate(double v) { l.Radius = (int)v; }, delegate(double v) { return v.ToString("0"); }));
        body.Children.Add(Group("Appearance", true, ap.ToArray()));

        if (l.Surface == "glass" || l.Surface == "frost")
        {
            TextBlock note = T("Real backdrop blur, computed on the Brick for the panel area only.", 11, Titan); note.TextWrapping = TextWrapping.Wrap; note.LineHeight = 16;
            body.Children.Add(Group("Glass and blur", true,
                SliderRow("Blur", 0, 3, l.Blur, delegate(double v) { l.Blur = (int)v; }, delegate(double v) { return v < 0.5 ? "Off" : v.ToString("0"); }), note));
        }

        body.Children.Add(typo);

        List<UIElement> bs = new List<UIElement>();
        bs.Add(SliderRow("Border", 0, 6, l.BorderW, delegate(double v) { l.BorderW = (int)v; }, delegate(double v) { return v < 0.5 ? "Off" : v.ToString("0") + " px"; }));
        bs.Add(ColorRow("Colour", delegate { return l.BorderColor; }, delegate(string c) { l.BorderColor = c; }));
        bs.Add(SliderRow("Text shadow", 0, 3, l.TextShadow, delegate(double v) { l.TextShadow = (int)v; }, delegate(double v) { return v < 0.5 ? "Off" : v.ToString("0") + " px"; }));
        if (filled) bs.Add(SliderRow("Shadow", 0, 3, l.Shadow, delegate(double v) { l.Shadow = (int)v; }, delegate(double v) { return v < 0.5 ? "Off" : v.ToString("0"); }));
        body.Children.Add(Group("Border and shadow", l.BorderW > 0 || l.Shadow > 0 || l.TextShadow > 0, bs.ToArray()));

        if (hasSensor)
            body.Children.Add(Group("Animation", false, SwitchRow("Roll numbers to new values", l.Ease, delegate(bool v) { l.Ease = v; Commit(); })));

        string[] kinds = { "value", "gauge", "bar", "spark", "clock", "text" };
        body.Children.Add(Group("Advanced", false,
            Labeled("Type", Combo(new string[] { "Big number", "Gauge", "Bar", "Graph", "Clock", "Text" }, Math.Max(0, Array.IndexOf(kinds, l.Kind)), delegate(int i)
            {
                if (kinds[i] == l.Kind) return;
                l.Kind = kinds[i]; if (l.Kind == "text" && l.Text.Length == 0) l.Text = "YOUR TEXT";
                if (l.Kind == "gauge" && l.H < 200) l.H = 240;
                Commit(); Dispatcher.BeginInvoke((Action)delegate { RebuildInspector(); });
            })),
            TextField("Name", delegate { return l.Name; }, delegate(string v) { if (v.Trim().Length > 0) l.Name = v.Trim(); }, 28),
            Labeled("Layer id", TM(l.Id, 12, Soft))));
    }

    // live readout next to the sensor picker (called from the telemetry check)
    void UpdateSensorReadout()
    {
        if (sensorValue == null) return;
        string v = SensorText(telLine, sensorValueId);
        if (sensorValue.Text != v) sensorValue.Text = v;
    }
    static string Tok(string line, string key)
    {
        if (line == null) return null;
        foreach (string t in line.Split(' ')) if (t.StartsWith(key + "=")) return t.Substring(key.Length + 1);
        return null;
    }
    static string SensorText(string line, string id)
    {
        if (line == null || id == null) return "--";
        CultureInfo inv = CultureInfo.InvariantCulture; double a, b;
        if (id == "ram" || id == "vram")
        {
            if (double.TryParse(Tok(line, id + "u"), NumberStyles.Float, inv, out a) && double.TryParse(Tok(line, id + "t"), NumberStyles.Float, inv, out b) && b > 0) return (a / b * 100).ToString("0", inv);
            return "--";
        }
        if (id == "dn" || id == "up") return double.TryParse(Tok(line, id), NumberStyles.Float, inv, out a) ? (a / 1048576.0).ToString("0.0", inv) : "--";
        string s = Tok(line, id);
        return s == null ? "--" : s;
    }
}
