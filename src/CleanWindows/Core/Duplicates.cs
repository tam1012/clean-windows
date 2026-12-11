using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace CleanWindows.Core;

public sealed class DupFile : Observable
{
    public string Path { get; set; }
    public DateTime Modified { get; set; }
    public DupGroup Group { get; set; }
    public string RoleHint { get; set; }
    public string ModifiedText => Modified.ToString("dd/MM/yyyy HH:mm");
    bool _checked;
    public bool IsChecked { get => _checked; set => Set(ref _checked, value); }
}

public sealed class DupGroup
{
    public long Size { get; set; }
    public ObservableCollection<DupFile> Files { get; set; } = new();
    public long Wasted => Size * (Files.Count - 1);
    public string Header => $"{Files.Count} bản giống hệt nhau · mỗi bản {Fmt.Size(Size)} · lãng phí {Fmt.Size(Wasted)}";
}

/// <summary>Tìm file trùng lặp: cùng dung lượng → mẫu băm 3 điểm (đầu/giữa/cuối) → mã băm toàn bộ (SHA-256).</summary>
public static class DupFinder
{
    static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "target", "venv", ".venv", "__pycache__", "site-packages", "build", "dist", "bin", "obj",
    };

    static readonly string[] TempExts = { ".tmp", ".temp", ".part", ".partial", ".crdownload", ".download" };

    static readonly Regex CopyNameRe = new(@"(\s*\(\d+\)|\s*-\s*(copy|bản sao)(\s*\(\d+\))?)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly string[] LooseRoots = new[]
    {
        Safety.N(Env.Downloads),
        Safety.N(Environment.GetFolderPath(Environment.SpecialFolder.Desktop)),
    }.Where(p => !string.IsNullOrEmpty(p)).ToArray();

    public static bool IsCopyName(string filePath)
    {
        var stem = Path.GetFileNameWithoutExtension(filePath);
        return !string.IsNullOrEmpty(stem) && CopyNameRe.IsMatch(stem);
    }

    public static bool IsLooseInRoot(string filePath)
    {
        var dir = Safety.N(Path.GetDirectoryName(filePath));
        return dir != null && LooseRoots.Any(r => dir.Equals(r, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Tự chọn thông minh: ưu tiên giữ bản gốc đã cất gọn trong thư mục con; chọn xoá bản có tên (1)/Copy hoặc nằm rời ở Downloads/Desktop.</summary>
    public static void SelectSmart(IEnumerable<DupGroup> groups)
    {
        foreach (var g in groups)
        {
            if (g.Files.Count < 2) continue;
            // Danh sách Files đã được xếp theo thứ tự ưu tiên giữ ở đầu (index 0)
            for (int i = 0; i < g.Files.Count; i++)
                g.Files[i].IsChecked = i > 0;
        }
    }

    /// <summary>So lại từng byte trước khi chuyển vào Thùng rác để bảo đảm file chưa bị thay đổi từ lúc quét.</summary>
    public static bool VerifyStillIdentical(string candidatePath, string keepPath)
    {
        try
        {
            var a = Safety.N(candidatePath);
            var b = Safety.N(keepPath);
            if (a == null || b == null || a.Equals(b, StringComparison.OrdinalIgnoreCase)) return false;
            if (!File.Exists(a) || !File.Exists(b)) return false;
            using var fa = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536);
            using var fb = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536);
            if (fa.Length != fb.Length) return false;
            var ba = new byte[65536];
            var bb = new byte[65536];
            while (true)
            {
                int ra = fa.Read(ba, 0, ba.Length);
                if (ra == 0) return true;
                int off = 0;
                while (off < ra)
                {
                    int rb = fb.Read(bb, off, ra - off);
                    if (rb == 0) return false;
                    off += rb;
                }
                if (!ba.AsSpan(0, ra).SequenceEqual(bb.AsSpan(0, ra))) return false;
            }
        }
        catch { return false; }
    }

    public static Task<List<DupGroup>> FindAsync(IEnumerable<string> roots, long minSize, IProgress<string> progress, CancellationToken ct) =>
        Task.Run(() =>
        {
            var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false };
            var bySize = new Dictionary<long, List<FileInfo>>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long n = 0;

            foreach (var root in roots.Where(Directory.Exists))
            {
                var stack = new Stack<string>();
                stack.Push(root);
                while (stack.Count > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    var dir = stack.Pop();
                    List<FileSystemInfo> entries;
                    try { entries = new DirectoryInfo(dir).EnumerateFileSystemInfos("*", opts).ToList(); }
                    catch { continue; }

                    // Bỏ qua kho mã nguồn (.git): file trùng trong repo là bình thường, không nên xoá như file cá nhân
                    if (entries.Any(e => e.Name.Equals(".git", StringComparison.OrdinalIgnoreCase))) continue;

                    foreach (var e in entries)
                    {
                        if (PathGlob.IsReparse(e) || PathGlob.IsCloud(e)) continue;
                        if (e is DirectoryInfo d)
                        {
                            if (!d.Name.StartsWith('.') && !SkipDirs.Contains(d.Name))
                                stack.Push(d.FullName);
                        }
                        else if (e is FileInfo f)
                        {
                            if (++n % 5000 == 0) progress?.Report($"Đang liệt kê file… {n:N0}");
                            if (f.Length < minSize || !seen.Add(f.FullName)) continue;
                            if ((f.Attributes & FileAttributes.System) != 0) continue;
                            if (TempExts.Any(ext => f.Name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))) continue;
                            if (!bySize.TryGetValue(f.Length, out var l)) bySize[f.Length] = l = new List<FileInfo>();
                            l.Add(f);
                        }
                    }
                }
            }

            var candidates = bySize.Where(kv => kv.Value.Count > 1).ToList();
            long totalBytes = candidates.Sum(kv => kv.Key * kv.Value.Count), doneBytes = 0;
            var groups = new List<DupGroup>();
            foreach (var (size, files) in candidates)
            {
                ct.ThrowIfCancellationRequested();
                // Bỏ hardlink (nhiều tên nhưng cùng 1 file thật, không tốn thêm chỗ)
                var unique = new List<(FileInfo f, string partial)>();
                var ids = new HashSet<string>();
                foreach (var f in files)
                {
                    try
                    {
                        using var h = File.OpenHandle(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        var id = Native.FileId(h);
                        if (id != null && !ids.Add(id)) continue;
                        unique.Add((f, PartialHash(h, size)));
                    }
                    catch { }
                }
                foreach (var pg in unique.GroupBy(u => u.partial).Where(g => g.Count() > 1))
                {
                    var full = new List<(FileInfo f, string hash)>();
                    foreach (var (f, _) in pg)
                    {
                        progress?.Report($"Đang so nội dung file… {Fmt.Size(doneBytes)} / {Fmt.Size(totalBytes)}");
                        var hsh = FullHash(f.FullName, ct);
                        doneBytes += size;
                        if (hsh != null) full.Add((f, hsh));
                    }
                    foreach (var fg in full.GroupBy(x => x.hash).Where(g => g.Count() > 1))
                    {
                        var grp = new DupGroup { Size = size };
                        var ordered = fg
                            .Select(x => x.f)
                            .OrderBy(f => IsCopyName(f.FullName) ? 1 : 0)
                            .ThenBy(f => IsLooseInRoot(f.FullName) ? 1 : 0)
                            .ThenBy(f => f.LastWriteTimeUtc)
                            .ThenBy(f => f.FullName.Length)
                            .ToList();
                        for (int i = 0; i < ordered.Count; i++)
                        {
                            var f = ordered[i];
                            string hint = i == 0
                                ? "Bản giữ (gợi ý)"
                                : IsCopyName(f.FullName) ? "Tên bản sao"
                                : IsLooseInRoot(f.FullName) ? "Nằm rời ở Downloads/Desktop"
                                : "Bản trùng";
                            grp.Files.Add(new DupFile { Path = f.FullName, Modified = f.LastWriteTime, Group = grp, RoleHint = hint });
                        }
                        groups.Add(grp);
                    }
                }
            }
            return groups.OrderByDescending(g => g.Wasted).ToList();
        }, ct);

    /// <summary>Lấy mẫu 3 điểm (64 KB đầu + 64 KB giữa + 64 KB cuối) để lọc nhanh file lớn.</summary>
    static string PartialHash(Microsoft.Win32.SafeHandles.SafeFileHandle h, long size)
    {
        const int chunk = 64 * 1024;
        var buf = new byte[Math.Min(size, chunk)];
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        int read = RandomAccess.Read(h, buf, 0);
        sha.AppendData(buf, 0, read);

        if (size > chunk * 3)
        {
            long mid = (size / 2) - (chunk / 2);
            read = RandomAccess.Read(h, buf, mid);
            sha.AppendData(buf, 0, read);
        }
        if (size > chunk * 2)
        {
            read = RandomAccess.Read(h, buf, size - chunk);
            sha.AppendData(buf, 0, read);
        }
        return Convert.ToHexString(sha.GetHashAndReset());
    }

    static string FullHash(string path, CancellationToken ct)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[1 << 20];
            int r;
            while ((r = fs.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                sha.AppendData(buf, 0, r);
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }
}
