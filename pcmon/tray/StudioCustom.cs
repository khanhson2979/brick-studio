// The Custom block page: where the numbers for the "Custom block" on the Brick come from.
//
// The user types an address that answers with JSON and says which values to show; CustomBlock.cs does the asking.
// What is typed here is saved to custom-block.json in the settings folder on this PC only. It is reached from
// Settings and from the block's own panel in Studio.
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

partial class StudioWindow
{
    static readonly int[] CustomEvery = { 60, 300, 900, 3600 };
    static readonly string[] CustomEveryNames = { "Every minute", "Every 5 minutes", "Every 15 minutes", "Every hour" };

    TextBox CustomBox(string text, int maxLen)
    {
        TextBox tb = new TextBox(); tb.Style = S("Field"); tb.Height = 30; tb.Text = text ?? ""; tb.MaxLength = maxLen; tb.VerticalContentAlignment = VerticalAlignment.Center;
        return tb;
    }
    // a caption above a control, with an optional line of explanation under it
    FrameworkElement CustomField(string caption, FrameworkElement control, string hint)
    {
        StackPanel s = new StackPanel();
        s.Children.Add(M(T(caption, 12, Titan), 0, 0, 0, 5));
        s.Children.Add(control);
        if (hint != null) s.Children.Add(M(Wrap(T(hint, 11.5, Dim)), 0, 5, 0, 0));
        return s;
    }
    static Border CustomPad(UIElement child, bool last)
    {
        Border b = new Border(); b.Padding = new Thickness(18, 14, 18, 14); b.BorderBrush = Line2; b.BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1); b.Child = child;
        return b;
    }
    static Grid CustomCols(double[] stars, params UIElement[] kids)
    {
        Grid g = new Grid();
        for (int i = 0; i < kids.Length; i++)
        {
            if (i > 0) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(stars[i], GridUnitType.Star) });
            Grid.SetColumn(kids[i], i * 2); g.Children.Add(kids[i]);
        }
        return g;
    }

    UIElement CustomPage()
    {
        ScrollViewer sv; StackPanel col = PageBody("Custom block", "One block on the Brick filled with your own numbers: a big number and a few rows, read from an address that answers with JSON - a home server, a meter, a weather station. Brick Studio only reads: one GET at the pace you choose. What you type here stays in the settings folder on this PC.", out sv);
        col.MaxWidth = 760;
        CustomBlock.Start();                                    // also when the window runs on its own, so Save can be tried out
        CustomBlock.Edit e = CustomBlock.LoadEdit();

        // ---- what the block is getting right now
        TextBlock status = Wrap(T("", 12.5, Ink)), preview = Wrap(TM("", 12, Soft));
        Action refresh = delegate
        {
            status.Text = CustomBlock.Status();
            string p = CustomBlock.Preview();
            preview.Text = p; preview.Visibility = p.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        };
        refresh();
        StackPanel now = new StackPanel(); now.Margin = new Thickness(18, 14, 18, 14); now.Children.Add(status); now.Children.Add(M(preview, 0, 6, 0, 0));
        col.Children.Add(M(Caps("Now"), 2, 8, 0, 8)); col.Children.Add(CardBox(now));
        DispatcherTimer tick = new DispatcherTimer(); tick.Interval = TimeSpan.FromSeconds(2);
        tick.Tick += delegate { if (dest != "custom") { tick.Stop(); return; } refresh(); };
        tick.Start();

        // ---- source
        CheckBox onSw = Switch(e.Enabled, delegate(bool v) { });
        TextBox url = CustomBox(e.Url, 400); url.FontFamily = Mono; url.FontSize = 12;
        int evI = 1; for (int i = 0; i < CustomEvery.Length; i++) if (Math.Abs(CustomEvery[i] - e.Every) < Math.Abs(CustomEvery[evI] - e.Every)) evI = i;
        int every = CustomEvery[evI];
        ComboBox evBox = Combo(CustomEveryNames, evI, delegate(int i) { every = CustomEvery[i]; }); evBox.Width = 170; evBox.HorizontalAlignment = HorizontalAlignment.Left;
        StackPanel src = new StackPanel();
        src.Children.Add(Row("Show my numbers", "Off: nothing is asked and the block on the Brick says it is not set up.", onSw, false));
        src.Children.Add(CustomPad(CustomField("Address", url, "The full address that answers with JSON, for example http://192.168.1.10:8800/api/meter. Any address this PC can open, on your home network or further away."), false));
        src.Children.Add(CustomPad(CustomField("How often to ask", evBox, null), true));
        col.Children.Add(M(Caps("Source"), 2, 8, 0, 8)); col.Children.Add(CardBox(src));

        // ---- heading and big number
        TextBox title = CustomBox(e.Title, 19), sub = CustomBox(e.Subtitle, 27);
        title.CharacterCasing = CharacterCasing.Upper;
        TextBox vpath = CustomBox(e.ValuePath, 120), unit = CustomBox(e.Unit, 7); vpath.FontFamily = Mono; vpath.FontSize = 12;
        int dec = e.Decimals;
        ComboBox decBox = Combo(new string[] { "0", "0.0", "0.00" }, e.Decimals, delegate(int i) { dec = i; });
        CheckBox frontSw = Switch(e.UnitBefore, delegate(bool v) { });
        StackPanel big = new StackPanel();
        big.Children.Add(CustomPad(CustomCols(new double[] { 1, 1 }, CustomField("Title", title, null), CustomField("Small text beside the title", sub, null)), false));
        big.Children.Add(CustomPad(CustomCols(new double[] { 3, 1, 1 }, CustomField("Big number: where it is in the answer", vpath, null), CustomField("Decimals", decBox, null), CustomField("Unit", unit, null)), false));
        big.Children.Add(Row("Unit in front of the number", "On: $12.34.  Off: 12.34 $.", frontSw, true));
        col.Children.Add(M(Caps("Title and big number"), 2, 8, 0, 8)); col.Children.Add(CardBox(big));

        // ---- rows
        TextBox[] rl = new TextBox[5], rp = new TextBox[5], rf = new TextBox[5];
        StackPanel rows = new StackPanel(); rows.Margin = new Thickness(18, 14, 18, 14);
        rows.Children.Add(CustomCols(new double[] { 2, 3, 1.3 }, T("Label", 12, Titan), T("Where it is in the answer", 12, Titan), T("Number format", 12, Titan)));
        for (int i = 0; i < 5; i++)
        {
            rl[i] = CustomBox(e.RowLabel[i], 19); rl[i].CharacterCasing = CharacterCasing.Upper;
            rp[i] = CustomBox(e.RowPath[i], 120); rp[i].FontFamily = Mono; rp[i].FontSize = 12;
            rf[i] = CustomBox(e.RowFormat[i], 16); rf[i].FontFamily = Mono; rf[i].FontSize = 12;
            rows.Children.Add(M(CustomCols(new double[] { 2, 3, 1.3 }, rl[i], rp[i], rf[i]), 0, 8, 0, 0));
        }
        rows.Children.Add(M(Wrap(T("Three rows fit the standard block; rows 4 and 5 show when the block is made taller in Studio. Leave a row empty to skip it.", 11.5, Dim)), 0, 10, 0, 0));
        col.Children.Add(M(Caps("Rows"), 2, 8, 0, 8)); col.Children.Add(CardBox(rows));

        // ---- how to point at a value
        StackPanel help = new StackPanel(); help.Margin = new Thickness(18, 14, 18, 14);
        help.Children.Add(Wrap(T("Where a value is: follow the names in the answer, joined with dots.", 12, Ink)));
        help.Children.Add(M(Wrap(TM("today.kwh        the \"kwh\" inside \"today\"\nitems[0].price   the first entry of a list ([-1] is the last)\nmonths[current].kwh   the first entry whose \"current\" is true\nrooms[name=Kitchen].temp   the entry whose \"name\" is Kitchen", 11.5, Soft)), 0, 8, 0, 0));
        help.Children.Add(M(Wrap(T("Number format: 0.00 gives 12.30, $0.00 gives $12.30, #,0 gives 1,235, 0.0 kWh gives 4.2 kWh. Empty = up to two decimals.", 12, Dim)), 0, 10, 0, 0));
        col.Children.Add(M(Caps("How to point at a value"), 2, 8, 0, 8)); col.Children.Add(CardBox(help));

        // ---- save
        Button save = new Button(); save.Style = S("Primary"); save.Content = new TextBlock { Text = "Save and try", VerticalAlignment = VerticalAlignment.Center }; save.Height = 32; save.Padding = new Thickness(16, 0, 16, 0);
        save.Click += delegate
        {
            CustomBlock.Edit n = new CustomBlock.Edit();
            n.Enabled = onSw.IsChecked == true; n.Url = url.Text; n.Every = every; n.Title = title.Text.Trim().Length > 0 ? title.Text : "CUSTOM"; n.Subtitle = sub.Text;
            n.ValuePath = vpath.Text; n.Decimals = dec; n.Unit = unit.Text; n.UnitBefore = frontSw.IsChecked == true;
            for (int i = 0; i < 5; i++) { n.RowLabel[i] = rl[i].Text; n.RowPath[i] = rp[i].Text; n.RowFormat[i] = rf[i].Text; }
            string err = CustomBlock.SaveEdit(n);
            if (err != null) { Toast(err); return; }
            status.Text = n.Enabled ? "Saved. Asking the address now..." : "Saved. Switched off."; preview.Visibility = Visibility.Collapsed;
            Toast(n.Enabled ? "Saved - the first answer shows under Now in a few seconds" : "Saved - the custom block is off");
        };
        StackPanel btns = HStack(save, M(Quiet("Back to Settings", delegate { Nav("settings"); }), 10, 0, 0, 0));
        btns.Margin = new Thickness(0, 4, 0, 0);
        col.Children.Add(btns);
        col.Children.Add(M(Wrap(T("To put the block on a screen: Studio, the + above the layer list, PLAN K blocks, Custom block. Then Apply to Brick.", 12, Dim)), 0, 14, 0, 0));
        return sv;
    }
}
