using System.Text.Json;

namespace WinCleaner.Core;

public static class Paths
{
    public static string DataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinCleaner");
}

static class JsonFile
{
    public static T Load<T>(string path) where T : new()
    {
        if (!File.Exists(path)) return new T();
        return JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? new T();
    }

    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, path, true);
    }
}

public sealed class Settings
{
    public bool RememberChoice { get; set; }
    public Dictionary<string, bool> Ticks { get; set; } = new();

    public static Settings Load(string path)
    {
        try { return JsonFile.Load<Settings>(path); }
        catch (Exception e) when (e is JsonException or IOException) { return new Settings(); }
    }
    public void Save(string path) => JsonFile.Save(path, this);
    public bool Ticked(CleanItem i) => RememberChoice && Ticks.TryGetValue(i.Id, out var v) ? v : i.DefaultOn;
}

public sealed class Saved
{
    public bool Existed { get; set; }
    public string Kind { get; set; } = "";
    public string Value { get; set; } = "";
}

/// <summary>Original values, kept until undone. It stores values only; targets always come from the built-in catalog.</summary>
public sealed class UndoJournal
{
    readonly string _path;
    readonly Dictionary<string, Saved> _items;

    public UndoJournal(string path)
    {
        _path = path;
        // A damaged file throws on purpose: silently starting empty would lose the undo data.
        _items = JsonFile.Load<Dictionary<string, Saved>>(path);
    }

    public bool Has(string key) => _items.ContainsKey(key);
    public Saved? Get(string key) => _items.GetValueOrDefault(key);
    public IReadOnlyCollection<string> Keys => _items.Keys;

    /// <summary>Records the first original value only, then saves before the caller changes anything.</summary>
    public void Remember(string key, Saved original)
    {
        if (_items.ContainsKey(key)) return;
        _items[key] = original;
        JsonFile.Save(_path, _items);
    }

    public void Forget(string key)
    {
        if (_items.Remove(key)) JsonFile.Save(_path, _items);
    }
}
