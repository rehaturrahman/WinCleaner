namespace WinCleaner;

static class Theme
{
    public static readonly Color Back = Color.FromArgb(14, 14, 14);
    public static readonly Color Panel = Color.FromArgb(28, 28, 28);
    public static readonly Color Orange = Color.FromArgb(255, 138, 0);
    public static readonly Color Text = Color.FromArgb(240, 240, 240);

    public static Button Button(string text, Action click, bool primary = false)
    {
        var b = new Button
        {
            Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlatStyle = FlatStyle.Flat,
            Padding = new Padding(10, 4, 10, 4), Margin = new Padding(4), UseMnemonic = false,
            BackColor = primary ? Orange : Panel, ForeColor = primary ? Color.Black : Text
        };
        b.FlatAppearance.BorderColor = Orange;
        b.Click += (_, _) => click();
        return b;
    }

    public static Label Label(string text, bool heading = false) => new()
    {
        Text = text, AutoSize = true, Dock = DockStyle.Fill, UseMnemonic = false, Margin = new Padding(4),
        ForeColor = heading ? Orange : Text,
        Font = heading ? new Font("Segoe UI", 14, FontStyle.Bold) : new Font("Segoe UI", 9)
    };

    public static ListView List(bool checks, params string[] columns)
    {
        var l = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, CheckBoxes = checks, FullRowSelect = true,
            BackColor = Panel, ForeColor = Text, BorderStyle = BorderStyle.None, ShowItemToolTips = true
        };
        foreach (var c in columns) l.Columns.Add(c);
        // First column takes the most room; widths follow the window, so any scaling level fits.
        void Fit()
        {
            int w = l.ClientSize.Width, n = l.Columns.Count;
            if (w <= 0) return;
            for (int i = 0; i < n; i++) l.Columns[i].Width = n == 1 ? w : i == 0 ? w / 2 : w / 2 / (n - 1);
        }
        l.Resize += (_, _) => Fit();
        l.HandleCreated += (_, _) => Fit();
        return l;
    }

    public static FlowLayoutPanel Row(params Control[] controls)
    {
        var f = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
        f.Controls.AddRange(controls);
        return f;
    }

    /// <summary>A page: each control gets its own row; the one marked fill takes the spare height.</summary>
    public static TableLayoutPanel Page(Control fill, params Control[] controls)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, BackColor = Back, ForeColor = Text, Padding = new Padding(12) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var c in controls)
        {
            t.RowStyles.Add(c == fill ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
            t.Controls.Add(c);
        }
        return t;
    }
}
