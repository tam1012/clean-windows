using System.IO.Enumeration;

namespace CleanWindows.Core;

/// <summary>Một "đích" cần dọn: 1 file, hoặc 1 thư mục (có thể lọc theo mẫu tên, tuổi file).</summary>
public sealed class Target
{
    public string Path;
    public bool IsDir = true;
    public bool Recurse = true;        // xoá cả trong thư mục con
    public bool RemoveSubdirs = true;  // xoá các thư mục con khi đã rỗng
    public bool RemoveSelf;            // xoá luôn chính thư mục đích khi đã rỗng
    public string[] Patterns;          // null = mọi file
    public int MinAgeHours;            // chỉ xoá file cũ hơn N giờ
    public List<ExcludeRule> Excludes;
    public long Size;
    public int Files;

    string[] _win32;
    internal string[] Win32Patterns => _win32 ??= Patterns?.Select(FileSystemName.TranslateWin32Expression).ToArray();
    public bool AllFiles => Patterns == null && (Excludes == null || Excludes.Count == 0) && MinAgeHours == 0;

    public string Describe()
    {
        var s = Path;
        if (Patterns != null) s += $"  [chỉ file: {string.Join(";", Patterns)}]";
        if (MinAgeHours > 0) s += $"  [file cũ hơn {MinAgeHours} giờ]";
        if (IsDir && !Recurse) s += "  [không vào thư mục con]";
        if (IsDir && RemoveSelf) s += "  [xoá cả thư mục]";
        return s;
    }
}

public sealed class ExcludeRule
{
    public string Dir;
    public bool Recursive;
    public string[] Patterns;
}

public sealed class DeleteStats
{
    public long Bytes;
    public int Files;
    public int Skipped;   // bị khoá / không có quyền
    public int Blocked;   // bị hàng rào an toàn chặn
    public void Add(DeleteStats o) { Bytes += o.Bytes; Files += o.Files; Skipped += o.Skipped; Blocked += o.Blocked; }
}

public static class PathGlob
{
    static readonly EnumerationOptions Opt = new()
    {
        IgnoreInaccessible = true, AttributesToSkip = 0, MatchType = MatchType.Win32,
        RecurseSubdirectories = false, ReturnSpecialDirectories = false,
    };

    const FileAttributes CloudMask = (FileAttributes)0x1000 | (FileAttributes)0x40000 | (FileAttributes)0x400000;

    public static bool IsReparse(FileSystemInfo fi) => (fi.Attributes & FileAttributes.ReparsePoint) != 0;

    public static bool IsCloud(FileAttributes attr) => (attr & CloudMask) != 0;

    public static bool IsCloud(FileSystemInfo fi) => IsCloud(fi.Attributes);

    public static bool IsReparseDir(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return true; }
    }

    static bool HasWild(string s) => s.IndexOfAny(new[] { '*', '?' }) >= 0;

    /// <summary>Các thư mục có thật khớp mẫu (có * ?). Không bao giờ đi xuyên junction/symlink.</summary>
    public static List<string> Dirs(string pattern) => Expand(pattern, false);

    /// <summary>File hoặc thư mục có thật khớp mẫu.</summary>
    public static List<string> Entries(string pattern) => Expand(pattern, true);

    static List<string> Expand(string pattern, bool wantFiles)
    {
        var none = new List<string>();
        if (string.IsNullOrWhiteSpace(pattern)) return none;
        pattern = pattern.Replace('/', '\\').TrimEnd('\\');
        if (pattern.Length < 3 || pattern[1] != ':' || pattern[2] != '\\') return none;
        string root = pattern.Substring(0, 3);
        var segs = pattern.Substring(3).Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Length == 0 || segs.Any(s => s == ".." || s == ".")) return none;
        var cur = new List<string> { root };
        for (int i = 0; i < segs.Length && cur.Count > 0; i++)
        {
            bool last = i == segs.Length - 1;
            var next = new List<string>();
            foreach (var b in cur)
            {
                if (HasWild(segs[i]))
                {
                    try
                    {
                        var di = new DirectoryInfo(b);
                        IEnumerable<FileSystemInfo> items = last && wantFiles
                            ? di.EnumerateFileSystemInfos(segs[i], Opt)
                            : di.EnumerateDirectories(segs[i], Opt);
                        foreach (var e in items)
                            if (!IsReparse(e)) next.Add(e.FullName);
                    }
                    catch { }
                }
                else
                {
                    var p = System.IO.Path.Combine(b, segs[i]);
                    if (Directory.Exists(p)) { if (!IsReparseDir(p)) next.Add(p); }
                    else if (last && wantFiles && File.Exists(p)) next.Add(p);
                }
            }
            cur = next;
        }
        return cur;
    }
}

/// <summary>Đo và xoá theo Target. Không đi xuyên liên kết, bỏ qua file đang bị khoá.</summary>
public static class FileEngine
{
    static readonly EnumerationOptions One = new()
    {
        IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false, ReturnSpecialDirectories = false,
    };

    static void EnforceTempAge(Target t)
    {
        if (t.MinAgeHours < 24 && Safety.InTemp(t.Path)) t.MinAgeHours = 24;
    }

    public static void Measure(Target t, CancellationToken ct)
    {
        EnforceTempAge(t);
        var s = new DeleteStats();
        var cutoff = DateTime.UtcNow.AddHours(-t.MinAgeHours);
        if (!t.IsDir)
        {
            try
            {
                var fi = new FileInfo(t.Path);
                if (fi.Exists && Match(t, fi, cutoff)) { s.Bytes = fi.Length; s.Files = 1; }
            }
            catch { }
        }
        else if (Directory.Exists(t.Path) && !PathGlob.IsReparseDir(t.Path))
            Walk(t, t.Path, false, s, ct, cutoff);
        t.Size = s.Bytes;
        t.Files = s.Files;
    }

    public static DeleteStats Delete(Target t, CancellationToken ct)
    {
        var s = new DeleteStats();
        EnforceTempAge(t);
        if (!Safety.CanDelete(t.Path, t.IsDir, t.RemoveSelf, out _)) { s.Blocked++; return s; }
        var cutoff = DateTime.UtcNow.AddHours(-t.MinAgeHours);
        if (!t.IsDir)
        {
            try
            {
                var fi = new FileInfo(t.Path);
                if (fi.Exists && Match(t, fi, cutoff)) DeleteFile(fi, s);
            }
            catch { s.Skipped++; }
            return s;
        }
        if (!Directory.Exists(t.Path) || PathGlob.IsReparseDir(t.Path)) return s;
        Walk(t, t.Path, true, s, ct, cutoff);
        if (t.RemoveSelf)
        {
            try { Directory.Delete(t.Path, false); } catch { }
        }
        return s;
    }

    static void DeleteFile(FileInfo fi, DeleteStats s)
    {
        if (Safety.IsCriticalName(fi.FullName)) { s.Blocked++; return; }
        bool wasReadOnly = false;
        try
        {
            long len = fi.Length;
            if (fi.IsReadOnly) { fi.IsReadOnly = false; wasReadOnly = true; }
            fi.Delete();
            s.Bytes += len;
            s.Files++;
        }
        catch
        {
            s.Skipped++;
            if (wasReadOnly) try { fi.IsReadOnly = true; } catch { } // xoá không được thì trả lại thuộc tính cũ
        }
    }

    static void Walk(Target t, string dir, bool delete, DeleteStats s, CancellationToken ct, DateTime cutoff)
    {
        ct.ThrowIfCancellationRequested();
        List<FileSystemInfo> entries;
        try { entries = new DirectoryInfo(dir).EnumerateFileSystemInfos("*", One).ToList(); }
        catch { s.Skipped++; return; }

        foreach (var e in entries)
        {
            if (e is DirectoryInfo d)
            {
                if (PathGlob.IsReparse(d))
                {
                    // Junction/symlink: chỉ gỡ cái "lối tắt", tuyệt đối không đi vào bên trong
                    if (delete && t.RemoveSubdirs && t.AllFiles && d.LinkTarget != null)
                    {
                        try { d.Delete(false); } catch { s.Skipped++; }
                    }
                    continue;
                }
                if (!t.Recurse) continue;
                if (Safety.IsCriticalName(d.FullName)) { if (delete) s.Blocked++; continue; }
                if (PathGlob.IsReparseDir(d.FullName)) continue; // kiểm lại ngay trước khi đi vào (phòng bị tráo thành junction)
                Walk(t, d.FullName, delete, s, ct, cutoff);
                if (delete && t.RemoveSubdirs)
                {
                    try { d.Delete(false); } catch { } // chỉ xoá được khi đã rỗng
                }
            }
            else if (e is FileInfo fi)
            {
                if (!Match(t, fi, cutoff)) continue;
                if (!delete && Safety.IsCriticalName(fi.FullName)) continue; // không tính file được bảo vệ vào dung lượng
                if (delete) DeleteFile(fi, s);
                else { s.Bytes += fi.Length; s.Files++; }
            }
        }
    }

    static bool Match(Target t, FileInfo fi, DateTime cutoff)
    {
        // File liên kết / file OneDrive "trên mây": không đụng (xoá có thể mất bản trên mây hoặc kích hoạt tải về)
        if (PathGlob.IsReparse(fi) || PathGlob.IsCloud(fi)) return false;
        // Tuổi file = mốc mới nhất giữa ngày sửa và ngày tạo (file vừa giải nén/copy giữ ngày sửa cũ nhưng ngày tạo là hôm nay)
        if (t.MinAgeHours > 0 && (fi.LastWriteTimeUtc > cutoff || fi.CreationTimeUtc > cutoff)) return false;
        if (t.Win32Patterns != null && !t.Win32Patterns.Any(p => FileSystemName.MatchesWin32Expression(p, fi.Name, true)))
            return false;
        if (t.Excludes != null)
        {
            var dir = fi.DirectoryName;
            foreach (var ex in t.Excludes)
            {
                bool inScope = ex.Recursive
                    ? dir.Equals(ex.Dir, StringComparison.OrdinalIgnoreCase) || dir.StartsWith(ex.Dir + "\\", StringComparison.OrdinalIgnoreCase)
                    : dir.Equals(ex.Dir, StringComparison.OrdinalIgnoreCase);
                if (!inScope) continue;
                if (ex.Patterns == null || ex.Patterns.Any(p => FileSystemName.MatchesWin32Expression(
                        FileSystemName.TranslateWin32Expression(p), fi.Name, true)))
                    return false;
            }
        }
        return true;
    }

    /// <summary>Kích thước nhanh của 1 thư mục (dùng cho mục thông tin).</summary>
    public static long DirSize(string path, CancellationToken ct = default)
    {
        var t = new Target { Path = path };
        Measure(t, ct);
        return t.Size;
    }
}
