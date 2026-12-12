using Microsoft.Win32;

namespace WinCleaner.Core;

public sealed record RegSetting(string Hive, string Key, string Name, int Off);
public sealed record ServiceSetting(string Name, string DefaultStart);

public sealed record Tweak(string Id, string Title, string Warning, RegSetting[] Registry, ServiceSetting[] Services);

public interface ISystem
{
    Saved ReadRegistry(RegSetting s);
    void WriteRegistry(RegSetting s, Saved value);   // Existed=false deletes the value
    string? ServiceStart(string name);               // auto, delayed-auto, demand, disabled; null if absent
    bool ServiceRunning(string name);
    void SetService(string name, string start, bool run);
}

public static class Tweaks
{
    static RegSetting U(string key, string name, int off) => new("HKCU", key, name, off);
    static RegSetting M(string key, string name, int off) => new("HKLM", key, name, off);
    static Tweak Reg(string id, string title, string warn, params RegSetting[] r) => new(id, title, warn, r, Array.Empty<ServiceSetting>());
    const string Cdm = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";

    public static readonly Tweak[] Services =
    {
        new("svc.update", "Windows Update",
            "Your PC stops receiving security fixes and becomes easier to attack. The Store may stop working. Windows can turn this back on by itself.",
            new[] { M(@"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", "NoAutoUpdate", 1) },
            new ServiceSetting[] { new("wuauserv", "demand"), new("UsoSvc", "delayed-auto") }),
        new("svc.search", "Windows Search indexing",
            "Searching in Start, Explorer and Outlook becomes slower and may miss results.",
            Array.Empty<RegSetting>(), new ServiceSetting[] { new("WSearch", "delayed-auto") }),
        new("svc.sysmain", "SysMain (Superfetch)",
            "Frequently used apps may open more slowly, especially on a hard disk.",
            Array.Empty<RegSetting>(), new ServiceSetting[] { new("SysMain", "auto") }),
        new("svc.telemetry", "Telemetry services",
            "Less diagnostic data is sent to Microsoft. Some feedback and troubleshooting features stop working. Home and Pro editions may still send required data.",
            new[] { M(@"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 0) },
            new ServiceSetting[] { new("DiagTrack", "auto"), new("dmwappushservice", "demand") }),
    };

    public static readonly Tweak[] Privacy =
    {
        Reg("p.adid", "Advertising ID", "Apps can no longer use your advertising ID.",
            U(@"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0)),
        Reg("p.tailored", "Tailored experiences", "Microsoft tips and ads stop using your diagnostic data.",
            U(@"Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0)),
        Reg("p.start", "Start menu suggestions", "Suggested apps no longer appear in Start.",
            U(Cdm, "SystemPaneSuggestionsEnabled", 0), U(Cdm, "SubscribedContent-338388Enabled", 0)),
        Reg("p.tips", "Windows tips", "Tips and welcome suggestions are hidden.",
            U(Cdm, "SubscribedContent-338389Enabled", 0), U(Cdm, "SoftLandingEnabled", 0)),
        Reg("p.settings", "Suggestions in Settings", "Suggested content in Settings is hidden.",
            U(Cdm, "SubscribedContent-338393Enabled", 0), U(Cdm, "SubscribedContent-353694Enabled", 0), U(Cdm, "SubscribedContent-353696Enabled", 0)),
        Reg("p.silent", "Automatic install of suggested apps", "Windows stops adding promoted apps.",
            U(Cdm, "SilentInstalledAppsEnabled", 0)),
        Reg("p.launch", "App launch tracking", "Start no longer learns your most used apps.",
            U(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "Start_TrackProgs", 0)),
        Reg("p.activity", "Activity history", "Your activity is no longer recorded or uploaded.",
            M(@"SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", 0),
            M(@"SOFTWARE\Policies\Microsoft\Windows\System", "UploadUserActivities", 0)),
        Reg("p.websearch", "Web suggestions in Start search", "Start search stops showing web suggestions. Sign out to apply.",
            U(@"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1)),
    };
}

public sealed class TweakEngine
{
    readonly ISystem _sys;
    readonly UndoJournal _journal;
    public TweakEngine(ISystem sys, UndoJournal journal) { _sys = sys; _journal = journal; }

    static string RegKey(Tweak t, RegSetting r) => $"{t.Id}|reg|{r.Name}";
    static string SvcKey(Tweak t, ServiceSetting s) => $"{t.Id}|svc|{s.Name}";

    public bool IsOff(Tweak t)
    {
        var reg = t.Registry.All(r => _sys.ReadRegistry(r) is { Existed: true } v && v.Value == r.Off.ToString());
        var svc = t.Services.All(s => _sys.ServiceStart(s.Name) is null or "disabled");
        return reg && svc;
    }

    public bool CanUndo(Tweak t) => _journal.Keys.Any(k => k.StartsWith(t.Id + "|"));

    public void TurnOff(Tweak t)
    {
        // Record every original first, so a failure part way through can still be undone.
        foreach (var r in t.Registry) _journal.Remember(RegKey(t, r), _sys.ReadRegistry(r));
        foreach (var s in t.Services)
            if (_sys.ServiceStart(s.Name) is { } start)
                _journal.Remember(SvcKey(t, s), new Saved { Existed = true, Kind = _sys.ServiceRunning(s.Name) ? "running" : "stopped", Value = start });
        foreach (var r in t.Registry) _sys.WriteRegistry(r, new Saved { Existed = true, Kind = "DWord", Value = r.Off.ToString() });
        foreach (var s in t.Services)
            if (_sys.ServiceStart(s.Name) != null) _sys.SetService(s.Name, "disabled", false);
    }

    public void Undo(Tweak t)
    {
        foreach (var r in t.Registry)
            if (_journal.Get(RegKey(t, r)) is { } v) { _sys.WriteRegistry(r, v); _journal.Forget(RegKey(t, r)); }
        foreach (var s in t.Services)
            if (_journal.Get(SvcKey(t, s)) is { } v)
            {
                if (v.Value is not ("auto" or "delayed-auto" or "demand" or "disabled")) throw new InvalidDataException("Bad undo data");
                _sys.SetService(s.Name, v.Value, v.Kind == "running");
                _journal.Forget(SvcKey(t, s));
            }
    }

    public void RestoreDefault(Tweak t)
    {
        foreach (var r in t.Registry) { _sys.WriteRegistry(r, new Saved()); _journal.Forget(RegKey(t, r)); }
        foreach (var s in t.Services)
        {
            if (_sys.ServiceStart(s.Name) != null) _sys.SetService(s.Name, s.DefaultStart, s.DefaultStart != "demand");
            _journal.Forget(SvcKey(t, s));
        }
    }
}

public sealed class WindowsSystem : ISystem
{
    static RegistryKey Hive(string h) => RegistryKey.OpenBaseKey(h == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64);

    public Saved ReadRegistry(RegSetting s)
    {
        using var hive = Hive(s.Hive);
        using var k = hive.OpenSubKey(s.Key);
        var v = k?.GetValue(s.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (v == null) return new Saved();
        var kind = k!.GetValueKind(s.Name);
        if (kind is not (RegistryValueKind.DWord or RegistryValueKind.String))
            throw new InvalidOperationException($"Unexpected registry type for {s.Name}; left unchanged.");
        return new Saved { Existed = true, Kind = kind.ToString(), Value = v.ToString()! };
    }

    public void WriteRegistry(RegSetting s, Saved value)
    {
        using var hive = Hive(s.Hive);
        if (!value.Existed)
        {
            using var k = hive.OpenSubKey(s.Key, true);
            k?.DeleteValue(s.Name, false);
            return;
        }
        using var w = hive.CreateSubKey(s.Key, true);
        if (value.Kind == "String") w.SetValue(s.Name, value.Value, RegistryValueKind.String);
        else w.SetValue(s.Name, int.Parse(value.Value), RegistryValueKind.DWord);
    }

    public string? ServiceStart(string name)
    {
        using var hive = Hive("HKLM");
        using var k = hive.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name);
        if (k?.GetValue("Start") is not int start) return null;
        return start switch
        {
            2 => k.GetValue("DelayedAutostart") is 1 ? "delayed-auto" : "auto",
            3 => "demand",
            4 => "disabled",
            _ => null
        };
    }

    public bool ServiceRunning(string name) => SystemOps.IsServiceRunning(name);

    public void SetService(string name, string start, bool run)
    {
        var r = SystemOps.Run("sc.exe", $"config {name} start= {start}");
        if (r.Code != 0) throw new InvalidOperationException($"Windows refused to change {name} (error {r.Code}).");
        if (run) SystemOps.Start(name);
        else if (start == "disabled") SystemOps.StopIfRunning(name);
    }
}
