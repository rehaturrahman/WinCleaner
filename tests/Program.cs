using System.Diagnostics;
using WinCleaner.Core;

// Dependency-free test runner. Works only inside a fresh folder under %TEMP%.
int passed = 0, failed = 0;
var tmp = PathSafety.LongPath(Path.GetTempPath());
var sandbox = Path.Combine(tmp, "wc-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(sandbox);

void Test(string name, Action body)
{
    try { body(); passed++; Console.WriteLine("PASS  " + name); }
    catch (Exception e) { failed++; Console.WriteLine($"FAIL  {name}: {e.Message}"); }
}
void Is(bool condition, string what = "assertion") { if (!condition) throw new Exception(what + " failed"); }
string Dir(string name) { var d = Path.Combine(sandbox, name); Directory.CreateDirectory(d); return d; }
string Make(string dir, string name, string text = "x") { var p = Path.Combine(dir, name); File.WriteAllText(p, text); return p; }
void Junction(string link, string target)
{
    using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true })!;
    p.WaitForExit();
    Is(Directory.Exists(link), "junction creation");
}
CleanItem Item(string root) => new() { Id = "t", Name = "t", Targets = new() { new Target(root) } };

Test("path: inside root allowed, outside and root itself refused", () =>
{
    var root = Dir("a");
    Is(PathSafety.IsSafe(Path.Combine(root, "f"), root));
    Is(!PathSafety.IsSafe(root, root));
    Is(!PathSafety.IsSafe(Path.Combine(root, @"..\f"), root), "traversal");
    Is(!PathSafety.IsSafe(root + "-sibling\\f", root), "prefix");
    Is(!PathSafety.IsSafe(@"C:\Windows", @"C:\"), "drive root");
    Is(!PathSafety.IsSafe(@"\\server\share\dir\f", @"\\server\share\dir"), "network path");
});
Test("path: passwords and bookmarks refused", () =>
{
    var root = Dir("p");
    foreach (var n in new[] { "Login Data", "Bookmarks", "logins.json", "key4.db", "places.sqlite" })
    {
        var f = Make(root, n);
        Is(!PathSafety.TryDelete(f, root) && File.Exists(f), n);
    }
});
Test("delete: never follows a junction", () =>
{
    var root = Dir("j"); var outside = Dir("outside");
    var keep = Make(outside, "keep.txt");
    Junction(Path.Combine(root, "link"), outside);
    var item = Item(root);
    Cleaner.Scan(new[] { item }, null, default);
    Is(item.Count == 0, "scan");
    Cleaner.Clean(new[] { item }, null, default);
    Is(!PathSafety.TryDelete(Path.Combine(root, "link", "keep.txt"), root), "direct delete");
    Is(File.Exists(keep), "outside file kept");
});
Test("scan and clean: counts, sizes, empty folders removed, root kept", () =>
{
    var root = Dir("s"); var sub = Path.Combine(root, "sub"); Directory.CreateDirectory(sub);
    Make(root, "a", "12345"); Make(sub, "b", "123");
    var item = Item(root);
    Cleaner.Scan(new[] { item }, null, default);
    Is(item.Count == 2 && item.Size == 8);
    var r = Cleaner.Clean(new[] { item }, null, default);
    Is(r.Deleted == 2 && r.Freed == 8 && !Directory.Exists(sub) && Directory.Exists(root));
});
Test("clean: file in use is skipped", () =>
{
    var root = Dir("u");
    var f = Make(root, "locked");
    using var hold = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None);
    var r = Cleaner.Clean(new[] { Item(root) }, null, default);
    Is(r.Skipped == 1 && File.Exists(f));
});
Test("scan: recent files excluded by minimum age; cancel works", () =>
{
    var root = Dir("g"); Make(root, "new");
    Is(!Cleaner.Files(new Target(root, MinAge: TimeSpan.FromDays(1)), default).Any());
    var cts = new CancellationTokenSource(); cts.Cancel();
    try { Cleaner.Scan(new[] { Item(root) }, null, cts.Token); throw new Exception("not cancelled"); }
    catch (OperationCanceledException) { }
});
Test("catalog: cookies, history and risky items off by default", () =>
{
    var user = Dir("chrome"); Directory.CreateDirectory(Path.Combine(user, "Default"));
    var list = new List<CleanItem>();
    Catalog.Chromium(list, "c", "C", "none", user);
    Is(list.Single(i => i.Id == "c.cache").DefaultOn);
    Is(list.Where(i => i.Id != "c.cache").All(i => !i.DefaultOn && !i.Quick));
    Is(list.SelectMany(i => i.Targets).All(t => !PathSafety.IsProtectedName(t.Pattern)), "protected target");
    Is(Catalog.Junk().Where(i => i.Id is "winold" or "recycle" or "wu").All(i => !i.DefaultOn && !i.Quick));
});
Test("settings: remember choice round trip; damaged file gives defaults", () =>
{
    var path = Path.Combine(Dir("set"), "settings.json");
    var item = new CleanItem { Id = "k", Name = "k", DefaultOn = true };
    var s = new Settings { RememberChoice = true }; s.Ticks["k"] = false; s.Save(path);
    Is(!Settings.Load(path).Ticked(item));
    File.WriteAllText(path, "{bad");
    Is(Settings.Load(path).Ticked(item));
});
Test("undo: restores originals, survives reload, second apply keeps first original", () =>
{
    var path = Path.Combine(Dir("undo"), "undo.json");
    var sys = new Fake();
    var tweak = Tweaks.Services[0];
    var first = tweak.Registry[0];
    sys.Reg[first.Name] = new Saved { Existed = true, Kind = "DWord", Value = "7" };
    sys.Svc["wuauserv"] = ("demand", true); sys.Svc["UsoSvc"] = ("delayed-auto", false);
    var engine = new TweakEngine(sys, new UndoJournal(path));
    engine.TurnOff(tweak); engine.TurnOff(tweak);
    Is(engine.IsOff(tweak));
    new TweakEngine(sys, new UndoJournal(path)).Undo(tweak); // as after a reboot
    Is(sys.Reg[first.Name].Value == "7");
    Is(sys.Svc["wuauserv"] == ("demand", true) && sys.Svc["UsoSvc"] == ("delayed-auto", false));
    Is(!new TweakEngine(sys, new UndoJournal(path)).CanUndo(tweak));
});
Test("undo: a value that did not exist is removed again, for every privacy switch", () =>
{
    var sys = new Fake();
    var engine = new TweakEngine(sys, new UndoJournal(Path.Combine(Dir("undo2"), "undo.json")));
    foreach (var t in Tweaks.Privacy) { engine.TurnOff(t); Is(engine.IsOff(t), t.Id); engine.Undo(t); }
    Is(sys.Reg.Count == 0);
});
Test("finder: duplicates by content, large files, nothing changed", () =>
{
    var root = Dir("dup");
    Make(root, "1", "same"); Make(root, "2", "same"); Make(root, "3", "diff");
    var d = Finder.Duplicates(root, 1, null, default);
    Is(d.Count == 2 && d.All(f => f.Group == "1"));
    Is(Finder.Large(root, 1, null, default).Count == 3 && Directory.GetFiles(root).Length == 3);
    Is(!Finder.IsLocalFolder(@"\\server\share"));
});
Test("firefox: history cleared, bookmarks kept", () =>
{
    var db = Path.Combine(Dir("ff"), "places.sqlite");
    Is(FirefoxHistory.sqlite3_open16(db, out var h) == 0);
    FirefoxHistory.Exec(h, "CREATE TABLE moz_places(id INTEGER PRIMARY KEY, url TEXT, foreign_count INT, visit_count INT, last_visit_date INT, origin_id INT);" +
        "CREATE TABLE moz_historyvisits(place_id INT);" +
        "INSERT INTO moz_places VALUES(1,'bookmarked',1,5,9,NULL),(2,'visited',0,1,9,NULL);INSERT INTO moz_historyvisits VALUES(1),(2);");
    FirefoxHistory.sqlite3_close(h);
    FirefoxHistory.Clear(db);
    Is(FirefoxHistory.sqlite3_open16(db, out h) == 0);
    // A CHECK constraint makes the statement fail if the expected rows are not exactly there.
    FirefoxHistory.Exec(h, "CREATE TEMP TABLE chk(v INT CHECK(v=1));" +
        "INSERT INTO chk SELECT COUNT(*) FROM moz_places;" +
        "INSERT INTO chk SELECT COUNT(*) FROM moz_places WHERE url='bookmarked' AND visit_count=0;" +
        "INSERT INTO chk SELECT COUNT(*)=0 FROM moz_historyvisits;");
    FirefoxHistory.sqlite3_close(h);
});
Test("apps: only allow-listed names; system apps refused", () =>
{
    foreach (var n in new[] { "Microsoft.WindowsStore", "Microsoft.Windows.ShellExperienceHost", "Microsoft.SecHealthUI", "*" })
    {
        Is(!SystemOps.RemovableApps.ContainsKey(n), n);
        try { SystemOps.RemoveApp(n); throw new Exception("removed " + n); }
        catch (InvalidOperationException) { }
    }
});

// Remove junctions first so recursive cleanup cannot go through them.
var link = Path.Combine(sandbox, "j", "link");
if (Directory.Exists(link)) Directory.Delete(link);
try { Directory.Delete(sandbox, true); } catch (IOException) { }
Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

sealed class Fake : ISystem
{
    public Dictionary<string, Saved> Reg = new();
    public Dictionary<string, (string Start, bool Run)> Svc = new();
    public Saved ReadRegistry(RegSetting s) => Reg.GetValueOrDefault(s.Name) ?? new Saved();
    public void WriteRegistry(RegSetting s, Saved v) { if (v.Existed) Reg[s.Name] = v; else Reg.Remove(s.Name); }
    public string? ServiceStart(string n) => Svc.TryGetValue(n, out var v) ? v.Start : null;
    public bool ServiceRunning(string n) => Svc.TryGetValue(n, out var v) && v.Run;
    public void SetService(string n, string start, bool run) => Svc[n] = (start, run);
}
