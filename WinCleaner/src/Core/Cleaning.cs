using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinCleaner.Core;

public enum CleanKind { Files, RecycleBin, WindowsOld, FirefoxHistory }

/// <param name="Root">Folder that every deletion must stay inside.</param>
public sealed record Target(string Root, string Pattern = "*", bool Recurse = true, TimeSpan MinAge = default);

public sealed class CleanItem
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public CleanKind Kind { get; init; } = CleanKind.Files;
    public List<Target> Targets { get; init; } = new();
    public bool DefaultOn { get; init; }
    public bool Quick { get; init; }
    public string[] ClosedProcesses { get; init; } = Array.Empty<string>();
    public string[] StopServices { get; init; } = Array.Empty<string>();
    public string? Warning { get; init; }
    public long Size { get; set; }
    public int Count { get; set; }
}

public sealed record CleanResult(long Freed, int Deleted, int Skipped, List<string> Notes);

public static class Catalog
{
    static string Env(Environment.SpecialFolder f) => Environment.GetFolderPath(f);

    public static List<CleanItem> Junk()
    {
        var local = Env(Environment.SpecialFolder.LocalApplicationData);
        var win = Env(Environment.SpecialFolder.Windows);
        var data = Env(Environment.SpecialFolder.CommonApplicationData);
        var day = TimeSpan.FromDays(1);
        CleanItem Item(string id, string name, bool quick, params Target[] t) =>
            new() { Id = id, Name = name, Quick = quick, DefaultOn = quick, Targets = t.ToList() };

        return new()
        {
            Item("temp.user", "User temporary files (older than 1 day)", true, new Target(Path.Combine(local, "Temp"), MinAge: day)),
            Item("temp.win", "Windows temporary files (older than 1 day)", true, new Target(Path.Combine(win, "Temp"), MinAge: day)),
            Item("thumbs", "Thumbnail and icon cache", true,
                new Target(Path.Combine(local, @"Microsoft\Windows\Explorer"), "thumbcache_*.db", false),
                new Target(Path.Combine(local, @"Microsoft\Windows\Explorer"), "iconcache_*.db", false)),
            Item("shader", "DirectX shader cache", true, new Target(Path.Combine(local, "D3DSCache"))),
            Item("dumps", "Application crash dumps", true, new Target(Path.Combine(local, "CrashDumps"))),
            Item("wer", "Windows Error Reporting files", true,
                new Target(Path.Combine(data, @"Microsoft\Windows\WER\ReportArchive")),
                new Target(Path.Combine(data, @"Microsoft\Windows\WER\ReportQueue"))),
            new() { Id = "wu", Name = "Windows Update downloaded files", StopServices = new[] { "wuauserv", "bits" },
                Targets = new() { new Target(Path.Combine(win, @"SoftwareDistribution\Download")) },
                Warning = "Updates that are downloaded but not installed will have to be downloaded again." },
            new() { Id = "recycle", Name = "Recycle Bin (all drives)", Kind = CleanKind.RecycleBin,
                Warning = "Files in the Recycle Bin are removed permanently." },
            new() { Id = "winold", Name = "Previous Windows installation (Windows.old)", Kind = CleanKind.WindowsOld,
                Warning = "You will LOSE the ability to roll back to your previous Windows version. Old personal files inside Windows.old are deleted too." },
        };
    }

    public static List<CleanItem> Browsers()
    {
        var local = Env(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Env(Environment.SpecialFolder.ApplicationData);
        var list = new List<CleanItem>();
        Chromium(list, "chrome", "Chrome", "chrome", Path.Combine(local, @"Google\Chrome\User Data"));
        Chromium(list, "edge", "Edge", "msedge", Path.Combine(local, @"Microsoft\Edge\User Data"));
        Firefox(list, Path.Combine(roaming, @"Mozilla\Firefox\Profiles"), Path.Combine(local, @"Mozilla\Firefox\Profiles"));
        return list;
    }

    static IEnumerable<string> Dirs(string root) =>
        Directory.Exists(root) && !PathSafety.IsLink(root)
            ? Directory.GetDirectories(root).Where(d => !PathSafety.IsLink(d))
            : Enumerable.Empty<string>();

    public static void Chromium(List<CleanItem> list, string id, string name, string process, string userData)
    {
        var profiles = Dirs(userData).Where(d => Path.GetFileName(d) == "Default" || Path.GetFileName(d).StartsWith("Profile ")).ToList();
        if (profiles.Count == 0) return;
        List<Target> Files(params string[] rel) => profiles.SelectMany(p => rel.Select(r =>
        {
            var full = Path.Combine(p, r);
            return new Target(Path.GetDirectoryName(full)!, Path.GetFileName(full), false);
        })).ToList();

        Add(list, id, name, process,
            profiles.SelectMany(p => new[] { "Cache", "Code Cache", "GPUCache" }.Select(c => new Target(Path.Combine(p, c)))).ToList(),
            Files(@"Network\Cookies", @"Network\Cookies-journal"),
            Files("History", "History-journal", "Visited Links", "Top Sites", "Top Sites-journal"),
            CleanKind.Files);
    }

    public static void Firefox(List<CleanItem> list, string roaming, string local)
    {
        var profiles = Dirs(roaming).ToList();
        if (profiles.Count == 0) return;
        Add(list, "firefox", "Firefox", "firefox",
            Dirs(local).SelectMany(p => new[] { "cache2", "startupCache" }.Select(c => new Target(Path.Combine(p, c)))).ToList(),
            profiles.SelectMany(p => new[] { "cookies.sqlite", "cookies.sqlite-wal", "cookies.sqlite-shm" }.Select(f => new Target(p, f, false))).ToList(),
            profiles.Select(p => new Target(p, "places.sqlite", false)).ToList(),
            CleanKind.FirefoxHistory);
    }

    static void Add(List<CleanItem> list, string id, string name, string process,
        List<Target> cache, List<Target> cookies, List<Target> history, CleanKind historyKind)
    {
        var closed = new[] { process };
        list.Add(new() { Id = id + ".cache", Name = name + ": cache", Targets = cache, ClosedProcesses = closed, DefaultOn = true, Quick = true });
        list.Add(new() { Id = id + ".cookies", Name = name + ": cookies", Targets = cookies, ClosedProcesses = closed,
            Warning = name + " cookies: you will be signed out of websites." });
        list.Add(new() { Id = id + ".history", Name = name + ": history", Targets = history, Kind = historyKind, ClosedProcesses = closed,
            Warning = name + " history: browsing and download history is removed permanently. Bookmarks are kept." });
    }
}

public static class Cleaner
{
    public static readonly string SelfExtractDir = Path.Combine(Path.GetTempPath(), ".net");

    public static IEnumerable<FileInfo> Files(Target t, CancellationToken ct)
    {
        if (!Directory.Exists(t.Root) || PathSafety.IsLink(t.Root)) yield break;
        var opts = new EnumerationOptions { RecurseSubdirectories = t.Recurse, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var cutoff = DateTime.UtcNow - t.MinAge;
        foreach (var f in new DirectoryInfo(t.Root).EnumerateFiles(t.Pattern, opts))
        {
            ct.ThrowIfCancellationRequested();
            if (t.MinAge > TimeSpan.Zero && (f.LastWriteTimeUtc > cutoff || f.CreationTimeUtc > cutoff)) continue;
            if (f.FullName.StartsWith(SelfExtractDir + @"\", StringComparison.OrdinalIgnoreCase)) continue;
            yield return f;
        }
    }

    public static void Scan(IEnumerable<CleanItem> items, IProgress<string>? progress, CancellationToken ct)
    {
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report("Scanning: " + item.Name);
            item.Size = 0; item.Count = 0;
            if (item.Kind == CleanKind.RecycleBin)
            {
                var info = new RecycleInfo { cbSize = Marshal.SizeOf<RecycleInfo>() };
                if (SHQueryRecycleBinW(null, ref info) == 0) { item.Size = info.size; item.Count = (int)info.count; }
                continue;
            }
            if (item.Kind == CleanKind.WindowsOld)
            {
                var old = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "Windows.old");
                foreach (var f in Files(new Target(old), ct)) { item.Size += f.Length; item.Count++; }
                continue;
            }
            foreach (var t in item.Targets)
                foreach (var f in Files(t, ct)) { item.Size += f.Length; item.Count++; }
        }
    }

    public static bool IsRunning(string name)
    {
        var ps = Process.GetProcessesByName(name);
        foreach (var p in ps) p.Dispose();
        return ps.Length > 0;
    }

    public static CleanResult Clean(IEnumerable<CleanItem> items, IProgress<string>? progress, CancellationToken ct)
    {
        long freed = 0; int deleted = 0, skipped = 0;
        var notes = new List<string>();
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            var open = item.ClosedProcesses.FirstOrDefault(IsRunning);
            if (open != null) { notes.Add($"{item.Name}: skipped, close {open} first."); continue; }
            progress?.Report("Cleaning: " + item.Name);

            if (item.Kind == CleanKind.RecycleBin)
            {
                if (item.Count == 0) continue;
                if (SHEmptyRecycleBinW(IntPtr.Zero, null, 7) == 0) { freed += item.Size; deleted += item.Count; }
                else notes.Add("Recycle Bin could not be emptied.");
                continue;
            }
            if (item.Kind == CleanKind.WindowsOld) { notes.Add(SystemOps.RemoveWindowsOld()); continue; }
            if (item.Kind == CleanKind.FirefoxHistory)
            {
                foreach (var t in item.Targets)
                {
                    var db = Path.Combine(t.Root, t.Pattern);
                    if (!File.Exists(db) || PathSafety.IsLink(db) || PathSafety.IsLink(t.Root)) continue;
                    try { FirefoxHistory.Clear(db); deleted++; }
                    catch (Exception e) { skipped++; notes.Add("Firefox history not cleared: " + e.Message); }
                }
                continue;
            }

            var stopped = item.StopServices.Where(SystemOps.StopIfRunning).ToList();
            try
            {
                foreach (var t in item.Targets)
                {
                    var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var f in Files(t, ct))
                    {
                        long len = f.Length;
                        if (PathSafety.TryDelete(f.FullName, t.Root))
                        {
                            freed += len; deleted++;
                            for (var d = f.DirectoryName; d != null && d.Length > t.Root.Length; d = Path.GetDirectoryName(d)) dirs.Add(d);
                        }
                        else skipped++;
                    }
                    // Only folders we emptied ourselves; a non-empty folder simply refuses deletion.
                    foreach (var d in dirs.OrderByDescending(d => d.Length)) PathSafety.TryDelete(d, t.Root);
                }
            }
            finally { foreach (var s in stopped) SystemOps.Start(s); }
        }
        return new CleanResult(freed, deleted, skipped, notes);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RecycleInfo { public int cbSize; public long size; public long count; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBinW(string? root, ref RecycleInfo info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHEmptyRecycleBinW(IntPtr hwnd, string? root, uint flags);
}

/// <summary>Removes Firefox history but keeps bookmarks, using the SQLite library built into Windows.</summary>
public static class FirefoxHistory
{
    public static void Clear(string db)
    {
        Check(sqlite3_open16(db, out var h), h);
        try
        {
            sqlite3_busy_timeout(h, 2000);
            Exec(h, "PRAGMA secure_delete=ON");
            Exec(h, "BEGIN IMMEDIATE");
            Exec(h, "DELETE FROM moz_historyvisits");
            Exec(h, "DELETE FROM moz_places WHERE foreign_count = 0");
            Exec(h, "UPDATE moz_places SET visit_count = 0, last_visit_date = NULL");
            TryExec(h, "DELETE FROM moz_inputhistory WHERE place_id NOT IN (SELECT id FROM moz_places)");
            TryExec(h, "DELETE FROM moz_places_metadata");
            TryExec(h, "DELETE FROM moz_origins WHERE id NOT IN (SELECT origin_id FROM moz_places WHERE origin_id IS NOT NULL)");
            Exec(h, "COMMIT");
            TryExec(h, "VACUUM");
        }
        finally { sqlite3_close(h); } // closing rolls back an unfinished transaction
    }

    public static void Exec(IntPtr h, string sql) => Check(sqlite3_exec(h, Utf8(sql), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero), h);
    static void TryExec(IntPtr h, string sql) => sqlite3_exec(h, Utf8(sql), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
    static byte[] Utf8(string s) => System.Text.Encoding.UTF8.GetBytes(s + "\0");
    static void Check(int rc, IntPtr h)
    {
        if (rc != 0) throw new IOException($"SQLite error {rc}: {Marshal.PtrToStringUni(sqlite3_errmsg16(h))}");
    }

    [DllImport("winsqlite3.dll", CharSet = CharSet.Unicode)] public static extern int sqlite3_open16(string file, out IntPtr db);
    [DllImport("winsqlite3.dll")] public static extern int sqlite3_close(IntPtr db);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr cb, IntPtr arg, IntPtr err);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_busy_timeout(IntPtr db, int ms);
    [DllImport("winsqlite3.dll")] static extern IntPtr sqlite3_errmsg16(IntPtr db);
}
