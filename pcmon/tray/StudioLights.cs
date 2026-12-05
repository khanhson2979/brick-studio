// The Lights page: colour, effect and brightness of the Brick's LEDs while the display is open.
//
// Everything here is sent to the Brick with the telemetry (led=, ledfx=, ledms=, ledb=); the display app writes
// the LED driver's own runtime files and puts the Brick's own LED look back when it closes. Nothing is stored
// on the Brick, and this PC's lighting (RGB memory, motherboard) is never touched.
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

partial class StudioWindow
{
    static readonly string[] LedHex = { "C3D2A5", "FFFFFF", "FF0000", "FF6A00", "FFD000", "00FF00", "00E5FF", "0050FF", "8A00FF", "FF00AA" };
    static readonly string[] LedNames = { "Matcha", "White", "Red", "Orange", "Yellow", "Green", "Cyan", "Blue", "Purple", "Pink" };
    static readonly int[] LedFxIds = { 4, 2, 3, 1, 5, 6, 7 };                 // the LED driver's effect numbers
    static readonly string[] LedFxNames = { "Steady", "Breathe", "Sniff", "Fade", "Blink 1", "Blink 2", "Blink 3" };
    static readonly int[] LedSpeedMs = { 3000, 1500, 700 };
    static readonly string[] LedSpeedNames = { "Slow", "Normal", "Fast" };

    static Color LedColor(string hex) { return Color.FromRgb(Convert.ToByte(hex.Substring(0, 2), 16), Convert.ToByte(hex.Substring(2, 2), 16), Convert.ToByte(hex.Substring(4, 2), 16)); }

    UIElement LightsPage()
    {
        ScrollViewer sv; StackPanel col = PageBody("Lights", "The Brick's LEDs while the display is open. The Brick's own LED settings come back when the display closes.", out sv);
        col.MaxWidth = 760;
        Config c = AppHost.Cfg != null ? AppHost.Cfg() : Config.Load();
        bool on = c.Led.Length == 6;
        int fxIdx = Math.Max(0, Array.IndexOf(LedFxIds, c.LedFx));
        int spIdx = c.LedMs >= 2200 ? 0 : (c.LedMs >= 1000 ? 1 : 2);
        Action<Action<Config>> set = delegate(Action<Config> edit) { ChangeConfig(edit); if (dest == "lights") Nav("lights"); };

        // the Brick's battery is read with the device check; a stale reading is refreshed in the background
        if ((DateTime.UtcNow - probeAt).TotalSeconds > 20) StartProbe();
        if (probe.BatteryLow)
        {
            DockPanel wd = new DockPanel(); wd.Margin = new Thickness(18, 14, 18, 14);
            Border dot = new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(5), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 14, 0), Background = Warn };
            DockPanel.SetDock(dot, Dock.Left); wd.Children.Add(dot);
            StackPanel ws = new StackPanel(); ws.Children.Add(T("Brick battery " + probe.BatteryText(), 13, Ink)); ws.Children.Add(M(Wrap(T(LowBatteryText, 12, Dim)), 0, 3, 0, 0)); wd.Children.Add(ws);
            Border wc = CardBox(wd); wc.BorderBrush = Warn; col.Children.Add(wc);
        }

        // ---- what is being sent: one bar in the chosen colour at the chosen brightness
        Border bar = new Border(); bar.Height = 54; bar.CornerRadius = new CornerRadius(9); bar.Margin = new Thickness(18, 18, 18, 6);
        bar.BorderBrush = Line2; bar.BorderThickness = new Thickness(1); bar.Background = FieldBg;
        Border glow = new Border(); glow.CornerRadius = new CornerRadius(8);
        TextBlock state = T("", 12, Dim); state.Margin = new Thickness(18, 4, 18, 16);
        Action<int> paint = delegate(int bright)
        {
            if (!on) { glow.Background = null; glow.Effect = null; state.Text = "Left to the Brick - the display does not touch the LEDs. Pick a colour to take them over."; return; }
            Color k = LedColor(c.Led);
            glow.Background = new SolidColorBrush(k); glow.Opacity = bright / 100.0;
            DropShadowEffect fx = new DropShadowEffect(); fx.Color = k; fx.BlurRadius = 26; fx.ShadowDepth = 0; fx.Opacity = 0.8; glow.Effect = fx;
            state.Text = "#" + c.Led + "  ·  " + LedFxNames[fxIdx] + (c.LedFx != 4 ? " (" + LedSpeedNames[spIdx].ToLowerInvariant() + ")" : "") + "  ·  " + bright + " %" + (bright == 0 ? "  ·  LEDs off" : "") + (probe.Battery >= 0 ? "      Brick battery " + probe.Battery + " %" : "");
        };
        bar.Child = glow; paint(c.LedBright);
        StackPanel prev = new StackPanel(); prev.Children.Add(bar); prev.Children.Add(state);
        col.Children.Add(M(Caps("Now"), 2, 8, 0, 8)); col.Children.Add(CardBox(prev));

        // ---- colour
        WrapPanel chips = new WrapPanel(); chips.Margin = new Thickness(18, 16, 18, 6);
        Func<UIElement, bool, string, UIElement> ring = delegate(UIElement inner, bool sel, string tip)
        {
            Border r = new Border(); r.CornerRadius = new CornerRadius(9); r.Padding = new Thickness(3); r.Margin = new Thickness(0, 0, 5, 8);
            r.BorderThickness = new Thickness(2); r.BorderBrush = sel ? Ink : Brushes.Transparent; r.Child = inner; r.ToolTip = tip;
            return r;
        };
        Button none = Quiet("Brick default", delegate { if (on) set(delegate(Config q) { q.Led = ""; }); }); none.Height = 30;
        chips.Children.Add(ring(none, !on, "Leave the LEDs to the Brick"));
        bool preset = false;
        for (int i = 0; i < LedHex.Length; i++)
        {
            string hex = LedHex[i]; bool sel = on && c.Led == hex; preset |= sel;
            chips.Children.Add(ring(Swatch(hex, 30, delegate { set(delegate(Config q) { q.Led = hex; }); }), sel, LedNames[i] + "  #" + hex));
        }
        Button pick = Quiet(on && !preset ? "Custom  #" + c.Led : "Custom...", delegate
        {
            using (System.Windows.Forms.ColorDialog dlg = new System.Windows.Forms.ColorDialog())
            {
                dlg.FullOpen = true; dlg.AnyColor = true;
                if (on) { Color k = LedColor(c.Led); dlg.Color = System.Drawing.Color.FromArgb(k.R, k.G, k.B); }
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK) { string v = dlg.Color.R.ToString("X2") + dlg.Color.G.ToString("X2") + dlg.Color.B.ToString("X2"); set(delegate(Config q) { q.Led = v; }); }
            }
        }); pick.Height = 30;
        chips.Children.Add(ring(pick, on && !preset, "Pick any colour"));

        TextBox box = new TextBox(); box.Style = S("Field"); box.Height = 30; box.Width = 150; box.MaxLength = 24; box.Text = on ? "#" + c.Led : "";
        box.FontFamily = new FontFamily("Consolas"); box.VerticalContentAlignment = VerticalAlignment.Center;
        bool busy = false;
        // a complete colour code is applied the moment it is pasted or typed; Enter / leaving the box also reports a bad one
        box.TextChanged += delegate { if (busy) return; string v = ParseColour(box.Text, false); if (v != null && v != c.Led) { busy = true; set(delegate(Config q) { q.Led = v; }); } };
        Action commit = delegate
        {
            if (busy) return;
            string raw = box.Text.Trim(); if (raw.Length == 0) return;
            string v = ParseColour(raw, true);
            if (v == null) { Toast("Not a colour - use #FF0000, FF0000 or rgb(255, 0, 0)"); busy = true; box.Text = on ? "#" + c.Led : ""; busy = false; return; }
            if (v != c.Led) { busy = true; set(delegate(Config q) { q.Led = v; }); }
        };
        box.LostFocus += delegate { commit(); };
        box.KeyDown += delegate(object s, System.Windows.Input.KeyEventArgs e) { if (e.Key == System.Windows.Input.Key.Enter) commit(); };
        StackPanel colour = new StackPanel(); colour.Children.Add(chips);
        colour.Children.Add(Row("Colour code", "Paste or type #FF0000, FF0000, 0xFF0000 or rgb(255, 0, 0); it is applied as soon as it is complete. To match your PC lighting, paste the colour it uses - this program cannot read the PC's lighting.", box, true));
        col.Children.Add(M(Caps("Colour"), 2, 8, 0, 8)); col.Children.Add(CardBox(colour));

        // ---- effect
        Func<string[], int, string, Action<int>, UIElement> seg = delegate(string[] names, int cur, string group, Action<int> choose)
        {
            Border sb = new Border(); sb.Background = FieldBg; sb.CornerRadius = new CornerRadius(7); sb.Padding = new Thickness(3); sb.Height = 32; sb.HorizontalAlignment = HorizontalAlignment.Left;
            StackPanel sp = new StackPanel(); sp.Orientation = Orientation.Horizontal;
            for (int i = 0; i < names.Length; i++) { int k = i; RadioButton r = SegItem(names[i], group, delegate { choose(k); }); r.IsChecked = i == cur; sp.Children.Add(r); }
            sb.Child = sp; return sb;
        };
        UIElement fxSeg = seg(LedFxNames, fxIdx, "ledfx", delegate(int i) { set(delegate(Config q) { q.LedFx = LedFxIds[i]; }); });
        UIElement spSeg = seg(LedSpeedNames, spIdx, "ledsp", delegate(int i) { set(delegate(Config q) { q.LedMs = LedSpeedMs[i]; }); });
        StackPanel effect = new StackPanel(); effect.IsEnabled = on; effect.Opacity = on ? 1 : 0.45;
        StackPanel fxCol = new StackPanel(); fxCol.Margin = new Thickness(18, 14, 18, 14);
        fxCol.Children.Add(T("Effect", 13, Ink)); fxCol.Children.Add(M(Wrap(T("Steady, or one of the effects built into the Brick's LED driver.", 12, Dim)), 0, 3, 0, 10)); fxCol.Children.Add(fxSeg);
        Border fxLine = new Border(); fxLine.BorderBrush = Line2; fxLine.BorderThickness = new Thickness(0, 0, 0, 1); fxLine.Child = fxCol; effect.Children.Add(fxLine);
        FrameworkElement spRow = Row("Speed", c.LedFx == 4 ? "Steady has no speed." : "How long one cycle of the effect takes: " + (LedSpeedMs[spIdx] / 1000.0).ToString("0.0") + " s.", spSeg, true);
        spRow.IsEnabled = c.LedFx != 4; spRow.Opacity = c.LedFx != 4 ? 1 : 0.45; effect.Children.Add(spRow);
        col.Children.Add(M(Caps("Effect"), 2, 8, 0, 8)); col.Children.Add(CardBox(effect));

        // ---- brightness
        Slider sl = new Slider(); sl.Style = S("Thin"); sl.Minimum = 0; sl.Maximum = 100; sl.Value = c.LedBright; sl.SmallChange = 5; sl.LargeChange = 10; sl.IsSnapToTickEnabled = true; sl.TickFrequency = 5; sl.VerticalAlignment = VerticalAlignment.Center;
        TextBlock pct = TH(c.LedBright + " %", 15, Ink); pct.Width = 56; pct.TextAlignment = TextAlignment.Right;
        sl.ValueChanged += delegate { pct.Text = (int)sl.Value + " %"; paint((int)sl.Value); };
        // sent when the slider is let go, so dragging does not restart the connection for every step
        Action send = delegate { int v = (int)sl.Value; if (v != c.LedBright) set(delegate(Config q) { q.LedBright = v; }); };
        sl.LostMouseCapture += delegate { send(); }; sl.KeyUp += delegate { send(); };
        DockPanel line = new DockPanel(); line.Margin = new Thickness(18, 16, 18, 8);
        DockPanel.SetDock(pct, Dock.Right); line.Children.Add(pct); line.Children.Add(sl);
        StackPanel quick = new StackPanel(); quick.Orientation = Orientation.Horizontal; quick.Margin = new Thickness(18, 0, 18, 16);
        foreach (int q0 in new int[] { 0, 25, 50, 75, 100 }) { int v = q0; Button qb = Quiet(v == 0 ? "Off" : v + " %", delegate { if (v != c.LedBright) set(delegate(Config q) { q.LedBright = v; }); }); qb.Margin = new Thickness(0, 0, 8, 0); quick.Children.Add(qb); }
        StackPanel brCard = new StackPanel(); brCard.IsEnabled = on; brCard.Opacity = on ? 1 : 0.45; brCard.Children.Add(line); brCard.Children.Add(quick);
        col.Children.Add(M(Caps("Brightness"), 2, 8, 0, 8)); col.Children.Add(CardBox(brCard));

        TextBlock foot = Wrap(T("Changes reach the Brick within a couple of seconds while it is connected and the display is open. Charge limit: not available - the Brick's firmware offers none.", 12, Titan));
        foot.Margin = new Thickness(2, 4, 0, 0); col.Children.Add(foot);
        return sv;
    }
}
