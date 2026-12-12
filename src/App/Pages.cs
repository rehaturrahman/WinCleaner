using WinCleaner.Core;

namespace WinCleaner;

sealed partial class MainForm
{
    // ---- cleaning ----
    Control JunkPage() => CleanPage("Junk cleaner", Catalog.Junk, true);
    Control BrowserPage() => CleanPage("Browser cleaner", Catalog.Browsers, false);

    Control CleanPage(string title, Func<List<CleanItem>> load, bool quick)
    {
        var items = load();
        var list = Theme.List(true, "Item", "Files", "Size");
        foreach (var i in items)
            list.Items.Add(new ListViewItem(new[] { i.Name, "", "" }) { Tag = i, Checked = _settings.Ticked(i), ToolTipText = i.Warning ?? "" });
        var remember = new CheckBox { Text = "Remember my choice", AutoSize = true, Checked = _settings.RememberChoice, Margin = new Padding(8) };

        List<CleanItem> Ticked() => list.CheckedItems.Cast<ListViewItem>().Select(r => (CleanItem)r.Tag!).ToList();
        void Refill()
        {
            foreach (ListViewItem r in list.Items)
            {
                var i = (CleanItem)r.Tag!;
                r.SubItems[1].Text = i.Count.ToString("N0");
                r.SubItems[2].Text = Fmt(i.Size);
            }
        }
        void Remember()
        {
            _settings.RememberChoice = remember.Checked;
            foreach (ListViewItem r in list.Items)
            {
                var id = ((CleanItem)r.Tag!).Id;
                if (remember.Checked) _settings.Ticks[id] = r.Checked; else _settings.Ticks.Remove(id);
            }
            _settings.Save(_settingsPath);
        }

        async void Preview()
        {
            Remember();
            await Busy("Scanning...", (p, ct) => Cleaner.Scan(items, p, ct));
            Refill();
        }

        async void Run(List<CleanItem> chosen, bool askRestore)
        {
            if (chosen.Count == 0) { Tell("Nothing to clean", "Tick at least one item."); return; }
            // Always scan again, so the confirmation shows what is there now.
            if (!await Busy("Scanning...", (p, ct) => Cleaner.Scan(chosen, p, ct))) return;
            Refill();
            var warnings = string.Join("\n", chosen.Where(i => i.Warning != null).Select(i => "• " + i.Warning));
            if (!Confirm($"Permanently delete {Fmt(chosen.Sum(i => i.Size))}?",
                    string.Join("\n", chosen.Select(i => $"{i.Name}: {Fmt(i.Size)}")) + "\n\n" + warnings)) return;
            if (askRestore && chosen.Any(i => i.Kind == CleanKind.WindowsOld || i.StopServices.Length > 0) && !await RestorePoint()) return;
            CleanResult? result = null;
            await Busy("Cleaning...", (p, ct) => result = Cleaner.Clean(chosen, p, ct));
            if (result != null)
                Tell($"Freed {Fmt(result.Freed)}", $"{result.Deleted:N0} files cleaned, {result.Skipped:N0} skipped (in use or protected).\n{string.Join("\n", result.Notes)}");
            Preview();
        }

        var buttons = Theme.Row(Theme.Button("Preview", Preview), Theme.Button("Clean ticked", () => { Remember(); Run(Ticked(), true); }, true), remember);
        remember.CheckedChanged += (_, _) => Remember();
        if (quick)
            buttons.Controls.Add(Theme.Button("Quick Clean (safe items only)",
                () => Run(Catalog.Junk().Concat(Catalog.Browsers()).Where(i => i.Quick).ToList(), false), true));
        return Theme.Page(list, Theme.Label(title, true),
            Theme.Label("Preview shows sizes before anything is deleted. Close your browsers before cleaning them. Passwords and bookmarks are never touched."),
            list, buttons);
    }

    // ---- services and privacy ----
    Control TweakPage(string title, Tweak[] tweaks)
    {
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, ColumnCount = 2 };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var states = new List<Action>();

        foreach (var t in tweaks)
        {
            var text = Theme.Label("");
            async void Apply(string what, Action act, bool confirm)
            {
                if (confirm && !Confirm(what + ": " + t.Title, t.Warning)) return;
                if (!await RestorePoint()) return;
                await Busy("Applying...", (_, _) => act(), false);
                foreach (var s in states) s();
            }
            var off = Theme.Button("Turn off", () => Apply("Turn off", () => _tweaks.TurnOff(t), true), true);
            var undo = Theme.Button("Undo", () => Apply("Undo", () => _tweaks.Undo(t), false), false);
            var def = Theme.Button("Windows default", () => Apply("Restore default", () => _tweaks.RestoreDefault(t), false), false);
            async void State()
            {
                bool isOff = false, can = false;
                try { await Task.Run(() => { isOff = _tweaks.IsOff(t); can = _tweaks.CanUndo(t); }); }
                catch (Exception e) { text.Text = $"{t.Title}: cannot read ({e.Message})"; return; }
                text.Text = $"{t.Title}  [{(isOff ? "OFF" : "ON")}]\n{t.Warning}";
                undo.Enabled = can;
                off.Enabled = !isOff;
            }
            states.Add(State);
            State();
            var row = Theme.Row(off, undo, def);
            row.WrapContents = false;
            table.Controls.Add(text);
            table.Controls.Add(row);
        }
        return Theme.Page(table, Theme.Label(title, true), table);
    }

    // ---- startup ----
    Control StartupPage()
    {
        var list = Theme.List(false, "Name", "Status", "Source");
        async void Reload()
        {
            List<StartupEntry> entries = new();
            await Busy("Reading startup items...", (_, _) => entries = Startup.List(), false);
            list.Items.Clear();
            foreach (var e in entries)
                list.Items.Add(new ListViewItem(new[] { e.Name, e.Enabled ? "Enabled" : "Disabled", e.Where }) { Tag = e, ToolTipText = e.Command });
        }
        StartupEntry? Selected() => list.SelectedItems.Count > 0 ? (StartupEntry)list.SelectedItems[0].Tag! : null;
        async void Change(bool? enable)
        {
            if (Selected() is not { } e) { Tell("Select an item", "Click a startup item first."); return; }
            if (!await RestorePoint()) return;
            bool found = true;
            await Busy("Applying...", (_, _) =>
            {
                if (enable is { } on) Startup.Set(e, on, _journal);
                else found = Startup.Undo(e, _journal);
            }, false);
            if (!found) Tell("Nothing to undo", "WinCleaner has not changed this item.");
            Reload();
        }
        var page = Theme.Page(list, Theme.Label("Startup manager", true), list,
            Theme.Row(Theme.Button("Disable", () => Change(false), true), Theme.Button("Enable", () => Change(true)),
                Theme.Button("Undo", () => Change(null)), Theme.Button("Refresh", Reload)));
        page.HandleCreated += (_, _) => page.BeginInvoke(Reload);
        return page;
    }

    // ---- bundled apps ----
    Control AppsPage()
    {
        var list = Theme.List(true, "App", "Status");
        async void Reload()
        {
            List<(string Name, string Family)> apps = new();
            var removed = _journal.Keys.Where(k => k.StartsWith("app|")).ToList();
            if (!await Busy("Listing apps...", (_, _) => apps = SystemOps.InstalledApps(), false)) return;
            list.Items.Clear();
            foreach (var a in apps)
                list.Items.Add(new ListViewItem(new[] { SystemOps.RemovableApps[a.Name], "Installed" }) { Tag = (a.Name, a.Family) });
            foreach (var key in removed)
            {
                var name = key[4..];
                if (apps.Any(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) || !SystemOps.RemovableApps.ContainsKey(name)) continue;
                list.Items.Add(new ListViewItem(new[] { SystemOps.RemovableApps[name], "Removed (can undo)" }) { Tag = (name, _journal.Get(key)!.Value) });
            }
        }
        async void Change(bool remove)
        {
            var chosen = list.CheckedItems.Cast<ListViewItem>()
                .Where(r => r.SubItems[1].Text.StartsWith(remove ? "Installed" : "Removed"))
                .Select(r => ((string Name, string Family))r.Tag!).ToList();
            if (chosen.Count == 0) { Tell("Nothing selected", remove ? "Tick installed apps to remove." : "Tick removed apps to bring back."); return; }
            if (remove && !Confirm($"Remove {chosen.Count} app(s) for your account?",
                    "Data saved inside these apps may be lost. Undo reinstalls an app only if Windows still has a local copy, and does not restore its data.")) return;
            if (!await RestorePoint()) return;
            await Busy(remove ? "Removing..." : "Restoring...", (p, ct) =>
            {
                var errors = new List<string>();
                foreach (var a in chosen)
                {
                    ct.ThrowIfCancellationRequested();
                    p.Report(SystemOps.RemovableApps[a.Name]);
                    try
                    {
                        if (remove)
                        {
                            _journal.Remember("app|" + a.Name, new Saved { Existed = true, Value = a.Family });
                            SystemOps.RemoveApp(a.Name);
                        }
                        else
                        {
                            SystemOps.ReinstallApp(a.Family);
                            _journal.Forget("app|" + a.Name);
                        }
                    }
                    catch (Exception e) { errors.Add($"{SystemOps.RemovableApps[a.Name]}: {e.Message}"); }
                }
                if (errors.Count > 0) throw new InvalidOperationException(string.Join("\n", errors));
            });
            Reload();
        }
        var page = Theme.Page(list, Theme.Label("Bloatware remover", true),
            Theme.Label("Only optional apps from a fixed list are shown. System components cannot be selected."), list,
            Theme.Row(Theme.Button("Remove ticked", () => Change(true), true), Theme.Button("Undo ticked", () => Change(false)), Theme.Button("Refresh", Reload)));
        page.HandleCreated += (_, _) => page.BeginInvoke(Reload);
        return page;
    }

    // ---- large and duplicate files ----
    Control FinderPage()
    {
        var list = Theme.List(false, "File", "Size", "Duplicate group");
        var folder = new TextBox { Width = LogicalToDeviceUnits(360), Text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), BackColor = Theme.Panel, ForeColor = Theme.Text, Margin = new Padding(4, 8, 4, 4) };
        var min = new NumericUpDown { Minimum = 1, Maximum = 100000, Value = 100, Width = LogicalToDeviceUnits(90), BackColor = Theme.Panel, ForeColor = Theme.Text, Margin = new Padding(4, 8, 4, 4) };
        void Browse()
        {
            using var d = new FolderBrowserDialog { SelectedPath = folder.Text };
            if (d.ShowDialog(this) == DialogResult.OK) folder.Text = d.SelectedPath;
        }
        async void Find(bool duplicates)
        {
            var root = folder.Text.Trim();
            long bytes = (long)min.Value << 20;
            List<FoundFile> found = new();
            if (!await Busy("Searching...", (p, ct) => found = duplicates ? Finder.Duplicates(root, bytes, p, ct) : Finder.Large(root, bytes, p, ct))) return;
            list.BeginUpdate();
            list.Items.Clear();
            list.Items.AddRange(found.Take(5000).Select(f => new ListViewItem(new[] { f.Path, Fmt(f.Size), f.Group }) { ToolTipText = f.Path }).ToArray());
            list.EndUpdate();
            _status.Text = $"{found.Count:N0} files found.";
        }
        void Open() { if (list.SelectedItems.Count > 0) OpenInExplorer(list.SelectedItems[0].Text); }
        list.DoubleClick += (_, _) => Open();
        return Theme.Page(list, Theme.Label("Large and duplicate files", true),
            Theme.Label("WinCleaner never deletes these. Open a file's folder and decide yourself."),
            Theme.Row(folder, Theme.Button("Browse", Browse), min, new Label { Text = "MB or larger", AutoSize = true, Margin = new Padding(4, 12, 4, 4) }),
            list,
            Theme.Row(Theme.Button("Find large", () => Find(false), true), Theme.Button("Find duplicates", () => Find(true), true), Theme.Button("Open folder", Open)));
    }

    // ---- repair ----
    Control RepairPage()
    {
        var output = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Theme.Panel, ForeColor = Theme.Text };
        async void Run(string heading, string warning, bool cancellable, Func<Action<string>, CancellationToken, string> work)
        {
            if (!Confirm(heading, warning) || !await RestorePoint()) return;
            output.Clear(); // on screen only; nothing is saved
            var show = new Progress<string>(s => output.AppendText(s + Environment.NewLine));
            string result = "";
            if (await Busy(heading, (_, ct) => result = work(((IProgress<string>)show).Report, ct), cancellable))
                Tell(heading, result);
        }
        return Theme.Page(output, Theme.Label("Repair", true),
            Theme.Row(
                Theme.Button("Check system files (SFC)", () => Run("Run SFC?", "Checks and repairs Windows files. It can take a long time.", true,
                    (line, ct) => $"SFC finished with code {SystemOps.Sfc(line, ct)}. Read the output for details."), true),
                Theme.Button("Repair Windows image (DISM)", () => Run("Run DISM?", "Repairs using files already on this PC. Windows Update is not used, so some damage may not be repairable.", true,
                    (line, ct) => $"DISM finished with code {SystemOps.Dism(line, ct)} (0 means success)."), true),
                Theme.Button("Reset network", () => Run("Reset network settings?",
                    "Static IP, DNS and some VPN settings can be lost. A restart is needed. This cannot be undone automatically.", false,
                    (line, _) => SystemOps.ResetNetwork(Paths.DataDir, line)))),
            output);
    }
}
