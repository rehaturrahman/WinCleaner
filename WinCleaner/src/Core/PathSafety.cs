using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WinCleaner.Core;

public static class PathSafety
{
    // Browser files that must never be deleted, whatever list they appear in.
    static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "Login Data", "Login Data For Account", "Bookmarks", "Bookmarks.bak", "Web Data",
        "Local State", "logins.json", "key4.db", "key3.db", "cert9.db", "places.sqlite", "favicons.sqlite"
    };

    public static bool IsProtectedName(string path) => Protected.Contains(Path.GetFileName(path));

    /// <summary>True only if path lies strictly inside root and no component is a junction or symlink.</summary>
    public static bool IsSafe(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(root)) return false;
        if (!Path.IsPathFullyQualified(path) || !Path.IsPathFullyQualified(root)) return false;
        if (path.StartsWith(@"\\") || root.StartsWith(@"\\")) return false;
        var p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var r = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (r.Length <= 3) return false; // never treat a whole drive as a cleanable root
        if (!p.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
        if (IsProtectedName(p)) return false;
        for (string? cur = p; cur != null; cur = Path.GetDirectoryName(cur))
            if (IsLink(cur)) return false;
        return true;
    }

    public static bool IsLink(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch { return true; } // cannot inspect it, so treat it as unsafe
    }

    /// <summary>
    /// Deletes one file or empty folder through a handle, after confirming that the handle really
    /// points where we think. This closes the gap in which a folder is swapped for a junction
    /// between the check and the delete. Returns false if in use, denied or redirected.
    /// </summary>
    public static bool TryDelete(string path, string root)
    {
        if (!IsSafe(path, root)) return false;
        try
        {
            using var h = CreateFileW(@"\\?\" + Path.GetFullPath(path),
                0x00010000 /*DELETE*/ | 0x80 /*READ_ATTRIBUTES*/, 7 /*share all*/, IntPtr.Zero,
                3 /*OPEN_EXISTING*/, 0x00200000 /*OPEN_REPARSE_POINT*/ | 0x02000000 /*BACKUP_SEMANTICS*/, IntPtr.Zero);
            if (h.IsInvalid) return false;
            var sb = new StringBuilder(32768);
            uint n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
            if (n == 0 || n >= sb.Capacity) return false;
            var actual = sb.ToString();
            if (actual.StartsWith(@"\\?\")) actual = actual[4..];
            // Compare against the long form so 8.3 names such as ADMINI~1 still match.
            if (!string.Equals(actual, LongPath(path), StringComparison.OrdinalIgnoreCase)) return false;
            int delete = 1;
            return SetFileInformationByHandle(h, 4 /*FileDispositionInfo*/, ref delete, 1);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception) { return false; }
    }

    public static string LongPath(string path)
    {
        var full = Path.GetFullPath(path);
        var sb = new StringBuilder(32768);
        uint n = GetLongPathNameW(full, sb, (uint)sb.Capacity);
        return n == 0 || n >= sb.Capacity ? full : sb.ToString();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder path, uint len, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetLongPathNameW(string shortPath, StringBuilder longPath, uint len);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle h, int cls, ref int info, int size);
}
