using System.Security.Cryptography;

namespace WinCleaner.Core;

public sealed record FoundFile(string Path, long Size, string Group);

/// <summary>Read-only search. Nothing here deletes, moves or writes.</summary>
public static class Finder
{
    // Cloud-only placeholders: reading them would download them, so they are skipped.
    const FileAttributes CloudOnly = FileAttributes.Offline | (FileAttributes)0x00400000 | (FileAttributes)0x00040000;

    public static bool IsLocalFolder(string root)
    {
        if (!Path.IsPathFullyQualified(root) || root.StartsWith(@"\\")) return false;
        try { return new DriveInfo(Path.GetPathRoot(root)!).DriveType != DriveType.Network; }
        catch (ArgumentException) { return false; }
    }

    static IEnumerable<FileInfo> Walk(string root, long min, IProgress<string>? progress, CancellationToken ct)
    {
        if (!IsLocalFolder(root)) throw new InvalidOperationException("Choose a folder on a local drive.");
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
        };
        int n = 0;
        foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", opts))
        {
            ct.ThrowIfCancellationRequested();
            if (++n % 500 == 0) progress?.Report($"Looked at {n:N0} files");
            if ((f.Attributes & CloudOnly) == 0 && f.Length >= min) yield return f;
        }
    }

    public static List<FoundFile> Large(string root, long min, IProgress<string>? progress, CancellationToken ct) =>
        Walk(root, min, progress, ct).Select(f => new FoundFile(f.FullName, f.Length, ""))
            .OrderByDescending(f => f.Size).Take(500).ToList();

    public static List<FoundFile> Duplicates(string root, long min, IProgress<string>? progress, CancellationToken ct)
    {
        var result = new List<FoundFile>();
        int group = 0;
        foreach (var sameSize in Walk(root, Math.Max(1, min), progress, ct).GroupBy(f => f.Length).Where(g => g.Count() > 1).OrderByDescending(g => g.Key))
        {
            progress?.Report($"Comparing files of {sameSize.Key:N0} bytes");
            foreach (var quick in sameSize.GroupBy(f => Hash(f.FullName, 65536, ct)).Where(g => g.Key != null && g.Count() > 1))
                foreach (var full in quick.GroupBy(f => Hash(f.FullName, long.MaxValue, ct)).Where(g => g.Key != null && g.Count() > 1))
                {
                    group++;
                    result.AddRange(full.Select(f => new FoundFile(f.FullName, f.Length, group.ToString())));
                }
        }
        return result;
    }

    static string? Hash(string path, long limit, CancellationToken ct)
    {
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[65536];
            long total = 0;
            int n;
            while (total < limit && (n = s.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                h.AppendData(buf, 0, n);
                total += n;
            }
            return Convert.ToHexString(h.GetHashAndReset());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
