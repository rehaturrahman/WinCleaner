using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace WinCleaner.Core;

public static class SystemOps
{
    static string Sys(string exe) => Path.Combine(Environment.SystemDirectory, exe);

    /// <summary>Runs a Windows tool by full path, so a planted file with the same name is never used.</summary>
    public static (int Code, string Output) Run(string exe, string args, Encoding? encoding = null,
        Action<string>? line = null, CancellationToken ct = default)
    {
        var path = exe == "powershell.exe" ? Sys(@"WindowsPowerShell\v1.0\powershell.exe") : Sys(exe);
        var psi = new ProcessStartInfo(path, args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Environment.SystemDirectory
        };
        if (encoding != null) psi.StandardOutputEncoding = encoding;
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start " + exe);
        var all = new StringBuilder();
        void Take(object _, DataReceivedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            lock (all) all.AppendLine(e.Data);
            line?.Invoke(e.Data.Trim());
        }
        p.OutputDataReceived += Take;
        p.ErrorDataReceived += Take;
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        using (ct.Register(() => { try { p.Kill(true); } catch (InvalidOperationException) { } }))
            p.WaitForExit();
        ct.ThrowIfCancellationRequested();
        return (p.ExitCode, all.ToString());
    }

    static (int Code, string Output) PowerShell(string script) => Run("powershell.exe",
        "-NoProfile -NonInteractive -EncodedCommand " +
        Convert.ToBase64String(Encoding.Unicode.GetBytes("$ProgressPreference='SilentlyContinue';$ErrorActionPreference='Stop';" + script)));

    // ---- services ----
    // sc.exe prints the numeric state (4 = running) in every display language.
    public static bool IsServiceRunning(string name) =>
        System.Text.RegularExpressions.Regex.IsMatch(Run("sc.exe", "query " + name).Output, @":\s+4\s");

    public static bool StopIfRunning(string name)
    {
        if (!IsServiceRunning(name)) return false;
        Run("net.exe", $"stop {name} /y");
        return true;
    }

    public static void Start(string name) => Run("net.exe", "start " + name);

    // ---- restore point ----
    public static bool CreateRestorePoint(out string error)
    {
        bool ok = false;
        string err = "";
        var t = new Thread(() =>
        {
            const string keyPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";
            const string freq = "SystemRestorePointCreationFrequency";
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(keyPath, true);
                var old = key?.GetValue(freq);
                key?.SetValue(freq, 0, RegistryValueKind.DWord); // otherwise Windows skips it if one is under 24h old
                try
                {
                    var info = new RestorePointInfo { EventType = 100, Type = 12, Description = "WinCleaner" };
                    ok = SRSetRestorePointW(ref info, out var status);
                    if (ok)
                    {
                        info.EventType = 101;
                        info.Sequence = status.Sequence;
                        SRSetRestorePointW(ref info, out _);
                    }
                    else err = $"Windows error {status.Status}. System Protection may be turned off for drive C:.";
                }
                finally
                {
                    if (old == null) key?.DeleteValue(freq, false); else key?.SetValue(freq, old);
                }
            }
            catch (Exception e) { err = e.Message; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        error = err;
        return ok;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct RestorePointInfo
    {
        public int EventType; public int Type; public long Sequence;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Description;
    }
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct MgrStatus { public int Status; public long Sequence; }
    [DllImport("srclient.dll", CharSet = CharSet.Unicode)]
    static extern bool SRSetRestorePointW(ref RestorePointInfo info, out MgrStatus status);

    // ---- Windows.old, removed by Windows' own Disk Cleanup handler ----
    public static string RemoveWindowsOld()
    {
        var old = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "Windows.old");
        if (!Directory.Exists(old)) return "No Windows.old folder found.";
        const string keyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches\Previous Installations";
        using var key = Registry.LocalMachine.OpenSubKey(keyPath, true);
        if (key == null) return "Disk Cleanup cannot remove Windows.old on this PC.";
        key.SetValue("StateFlags0777", 2, RegistryValueKind.DWord);
        try { Run("cleanmgr.exe", "/sagerun:777"); }
        finally { key.DeleteValue("StateFlags0777", false); }
        return Directory.Exists(old) ? "Windows.old could not be fully removed." : "Windows.old removed.";
    }

    // ---- repair ----
    public static int Sfc(Action<string> line, CancellationToken ct) => Run("sfc.exe", "/scannow", Encoding.Unicode, line, ct).Code;
    public static int Dism(Action<string> line, CancellationToken ct) =>
        Run("dism.exe", "/Online /Cleanup-Image /RestoreHealth /LimitAccess", null, line, ct).Code;

    public static string ResetNetwork(string backupDir, Action<string> line)
    {
        Directory.CreateDirectory(backupDir);
        var backup = Path.Combine(backupDir, $"network-before-reset-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        File.WriteAllText(backup, Run("netsh.exe", "-c interface dump").Output);
        int failed = 0;
        foreach (var (exe, args) in new[] { ("netsh.exe", "winsock reset"), ("netsh.exe", "int ip reset"), ("ipconfig.exe", "/flushdns") })
            if (Run(exe, args, null, line).Code != 0) failed++;
        return $"{(failed == 0 ? "Network reset finished." : $"{failed} step(s) reported errors.")} Restart the PC. Previous settings saved to {backup}";
    }

    // ---- bundled apps: a fixed allow-list, so system components can never be selected ----
    public static readonly Dictionary<string, string> RemovableApps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Clipchamp.Clipchamp"] = "Clipchamp", ["Microsoft.BingNews"] = "News", ["Microsoft.BingWeather"] = "Weather",
        ["Microsoft.GetHelp"] = "Get Help", ["Microsoft.Getstarted"] = "Tips", ["Microsoft.MicrosoftOfficeHub"] = "Office hub",
        ["Microsoft.MicrosoftSolitaireCollection"] = "Solitaire", ["Microsoft.MixedReality.Portal"] = "Mixed Reality Portal",
        ["Microsoft.Microsoft3DViewer"] = "3D Viewer", ["Microsoft.People"] = "People", ["Microsoft.SkypeApp"] = "Skype",
        ["Microsoft.Todos"] = "Microsoft To Do", ["Microsoft.PowerAutomateDesktop"] = "Power Automate",
        ["Microsoft.WindowsFeedbackHub"] = "Feedback Hub", ["Microsoft.ZuneVideo"] = "Movies & TV",
        ["MicrosoftTeams"] = "Teams (personal)", ["Microsoft.Windows.DevHome"] = "Dev Home",
    };

    /// <returns>Package name and family name for each removable app installed for this user.</returns>
    public static List<(string Name, string Family)> InstalledApps()
    {
        var r = PowerShell("Get-AppxPackage | ForEach-Object { $_.Name + '|' + $_.PackageFamilyName }");
        if (r.Code != 0) throw new InvalidOperationException("Could not list apps: " + r.Output);
        return r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim().Split('|'))
            .Where(a => a.Length == 2 && RemovableApps.ContainsKey(a[0])).Select(a => (a[0], a[1])).ToList();
    }

    static bool ValidFamily(string family) =>
        System.Text.RegularExpressions.Regex.IsMatch(family, @"\A[A-Za-z0-9.\-]+_[a-z0-9]+\z") && RemovableApps.ContainsKey(family.Split('_')[0]);

    public static void RemoveApp(string name)
    {
        if (!RemovableApps.ContainsKey(name)) throw new InvalidOperationException("That app is protected.");
        var r = PowerShell($"Get-AppxPackage -Name '{name}' | Remove-AppxPackage");
        if (r.Code != 0) throw new InvalidOperationException(r.Output);
    }

    public static void ReinstallApp(string family)
    {
        if (!ValidFamily(family)) throw new InvalidDataException("Bad undo data");
        var r = PowerShell($"Add-AppxPackage -RegisterByFamilyName -MainPackage '{family}'");
        if (r.Code != 0) throw new InvalidOperationException("Windows no longer has a local copy. Reinstall it from the Microsoft Store.");
    }
}

/// <param name="Where">Which StartupApproved list holds the on/off flag.</param>
public sealed record StartupEntry(string Where, string Name, string Command, bool Enabled);

/// <summary>Uses the same on/off flag as Task Manager. Startup commands are never edited or removed.</summary>
public static class Startup
{
    const string Base = @"Software\Microsoft\Windows\CurrentVersion\";
    static readonly (string Where, RegistryHive Hive, RegistryView View, string? RunKey, Environment.SpecialFolder Folder, string Approved)[] Sources =
    {
        ("User", RegistryHive.CurrentUser, RegistryView.Registry64, Base + "Run", default, "Run"),
        ("All users", RegistryHive.LocalMachine, RegistryView.Registry64, Base + "Run", default, "Run"),
        ("All users (32-bit)", RegistryHive.LocalMachine, RegistryView.Registry32, Base + "Run", default, "Run32"),
        ("User folder", RegistryHive.CurrentUser, RegistryView.Registry64, null, Environment.SpecialFolder.Startup, "StartupFolder"),
        ("Common folder", RegistryHive.LocalMachine, RegistryView.Registry64, null, Environment.SpecialFolder.CommonStartup, "StartupFolder"),
    };

    public static List<StartupEntry> List()
    {
        var list = new List<StartupEntry>();
        foreach (var s in Sources)
        {
            using var hive = RegistryKey.OpenBaseKey(s.Hive, s.View);
            var items = new List<(string Name, string Cmd)>();
            if (s.RunKey != null)
            {
                using var run = hive.OpenSubKey(s.RunKey);
                if (run != null) items.AddRange(run.GetValueNames().Where(n => n != "").Select(n => (n, run.GetValue(n)?.ToString() ?? "")));
            }
            else
            {
                var dir = Environment.GetFolderPath(s.Folder);
                if (Directory.Exists(dir))
                    items.AddRange(Directory.GetFiles(dir).Where(f => !f.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase))
                        .Select(f => (Path.GetFileName(f), f)));
            }
            foreach (var i in items)
                list.Add(new(s.Where, i.Name, i.Cmd, ReadFlag(s.Where, i.Name) is not { Length: > 0 } b || (b[0] & 1) == 0));
        }
        return list;
    }

    static (RegistryKey Hive, string Path) Approved(string where)
    {
        var s = Sources.Single(x => x.Where == where);
        return (RegistryKey.OpenBaseKey(s.Hive, RegistryView.Registry64), Base + @"Explorer\StartupApproved\" + s.Approved);
    }

    static byte[]? ReadFlag(string where, string name)
    {
        var (hive, path) = Approved(where);
        using (hive)
        using (var k = hive.OpenSubKey(path))
            return k?.GetValue(name) as byte[];
    }

    static void WriteFlag(string where, string name, byte[]? value)
    {
        var (hive, path) = Approved(where);
        using (hive)
        using (var k = hive.CreateSubKey(path, true))
        {
            if (value == null) k.DeleteValue(name, false);
            else k.SetValue(name, value, RegistryValueKind.Binary);
        }
    }

    static string Key(StartupEntry e) => $"startup|{e.Where}|{e.Name}";

    public static void Set(StartupEntry e, bool enabled, UndoJournal journal)
    {
        var old = ReadFlag(e.Where, e.Name);
        journal.Remember(Key(e), new Saved { Existed = old != null, Value = old == null ? "" : Convert.ToBase64String(old) });
        var flag = new byte[12];
        flag[0] = enabled ? (byte)2 : (byte)3;
        WriteFlag(e.Where, e.Name, flag);
    }

    public static bool Undo(StartupEntry e, UndoJournal journal)
    {
        if (journal.Get(Key(e)) is not { } v) return false;
        WriteFlag(e.Where, e.Name, v.Existed ? Convert.FromBase64String(v.Value) : null);
        journal.Forget(Key(e));
        return true;
    }
}
