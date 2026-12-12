using System.Diagnostics;
using WinCleaner.Core;

namespace WinCleaner;

sealed partial class MainForm : Form
{
    readonly string _settingsPath = Path.Combine(Paths.DataDir, "settings.json");
    readonly Settings _settings;
    readonly UndoJournal _journal;
    readonly TweakEngine _tweaks;
    readonly Panel _content = new() { Dock = DockStyle.Fill };
    readonly FlowLayoutPanel _nav = new() { Dock = DockStyle.Left, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Panel, Padding = new Padding(6) };
    readonly Label _status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
    readonly ProgressBar _bar = new() { Dock = DockStyle.Right, Width = 160, Style = ProgressBarStyle.Marquee, Visible = false };
    readonly Button _cancel;
    CancellationTokenSource? _cts;
    bool _restorePointMade;

    public MainForm()
    {
        _settings = Settings.Load(_settingsPath);
        _journal = new UndoJournal(Path.Combine(Paths.DataDir, "undo.json"));
        _tweaks = new TweakEngine(new WindowsSystem(), _journal);

        Text = "WinCleaner";
        using (var s = typeof(MainForm).Assembly.GetManifestResourceStream("app.ico")!) Icon = new Icon(s);
        Font = new Font("Segoe UI", 9);
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        StartPosition = FormStartPosition.CenterScreen;
        var area = Screen.PrimaryScreen!.WorkingArea;
        ClientSize = new Size(Math.Min(area.Width * 9 / 10, LogicalToDeviceUnits(1100)), Math.Min(area.Height * 85 / 100, LogicalToDeviceUnits(720)));

        _bar.Width = LogicalToDeviceUnits(160);
        _cancel = Theme.Button("Cancel", () => _cts?.Cancel());
        _cancel.Dock = DockStyle.Right;
        _cancel.Visible = false;
        var bottom = new Panel { Dock = DockStyle.Bottom, Height = LogicalToDeviceUnits(44), Padding = new Padding(8, 2, 8, 2), BackColor = Theme.Panel };
        bottom.Controls.AddRange(new Control[] { _status, _bar, _cancel });

        var pages = new (string, Func<Control>)[]
        {
            ("Junk cleaner", JunkPage), ("Browsers", BrowserPage),
            ("Services", () => TweakPage("Services", Tweaks.Services)), ("Privacy", () => TweakPage("Privacy", Tweaks.Privacy)),
            ("Startup", StartupPage), ("Bloatware", AppsPage), ("File finder", FinderPage), ("Repair", RepairPage)
        };
        var built = new Dictionary<string, Control>();
        foreach (var (name, make) in pages)
            _nav.Controls.Add(Theme.Button(name, () =>
            {
                // Pages are built on first visit, which keeps startup fast and memory low.
                if (!built.TryGetValue(name, out var page)) built[name] = page = make();
                ShowPage(page);
            }));

        Controls.AddRange(new Control[] { _content, _nav, bottom });
        Shown += (_, _) => ((Button)_nav.Controls[0]).PerformClick();
        FormClosing += (_, e) =>
        {
            if (_cts == null) return;
            e.Cancel = true;
            _status.Text = "Please wait for the current task to finish, or press Cancel.";
        };
    }

    void ShowPage(Control page)
    {
        _content.SuspendLayout();
        _content.Controls.Clear();
        _content.Controls.Add(page);
        _content.ResumeLayout();
    }

    /// <summary>Runs work off the UI thread. One task at a time.</summary>
    async Task<bool> Busy(string text, Action<IProgress<string>, CancellationToken> work, bool cancellable = true)
    {
        if (_cts != null) return false;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _nav.Enabled = _content.Enabled = false;
        _bar.Visible = true;
        _cancel.Visible = cancellable;
        _status.Text = text;
        var progress = new Progress<string>(s => { if (_cts != null) _status.Text = s; });
        try
        {
            await Task.Run(() => work(progress, token), token);
            _status.Text = "Done.";
            return true;
        }
        catch (OperationCanceledException) { _status.Text = "Cancelled."; return false; }
        catch (Exception e) { _status.Text = "Failed."; Tell("Something went wrong", e.Message); return false; }
        finally
        {
            _cts.Dispose();
            _cts = null;
            _nav.Enabled = _content.Enabled = true;
            _bar.Visible = _cancel.Visible = false;
        }
    }

    void Tell(string heading, string text) => TaskDialog.ShowDialog(this, new TaskDialogPage
    {
        Caption = "WinCleaner", Heading = heading, Text = text, Icon = new TaskDialogIcon(Icon!), AllowCancel = true
    });

    bool Confirm(string heading, string text) => TaskDialog.ShowDialog(this, new TaskDialogPage
    {
        Caption = "WinCleaner", Heading = heading, Text = text, Icon = new TaskDialogIcon(Icon!),
        Buttons = { TaskDialogButton.Yes, TaskDialogButton.No }, DefaultButton = TaskDialogButton.No
    }) == TaskDialogButton.Yes;

    /// <summary>Makes one restore point per session before system changes. If it fails, the user decides.</summary>
    async Task<bool> RestorePoint()
    {
        if (_restorePointMade) return true;
        bool ok = false;
        string error = "";
        if (!await Busy("Creating a restore point...", (_, _) => ok = SystemOps.CreateRestorePoint(out error), false)) return false;
        if (ok) return _restorePointMade = true;
        return Confirm("No restore point could be created", error + "\n\nContinue without one?");
    }

    static string Fmt(long b) => b >= 1L << 30 ? $"{b / (double)(1L << 30):0.00} GB" : b >= 1 << 20 ? $"{b / (double)(1 << 20):0.0} MB" : $"{b / 1024.0:0} KB";

    static void OpenInExplorer(string path) => Process.Start(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"/select,\"{path}\"");
}
