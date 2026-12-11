using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Media;

namespace CleanWindows.Core;

public sealed class DirNode : Observable
{
    public string Name { get; set; }
    public string FullPath { get; set; }
    public DirNode Parent { get; set; }
    public bool IsSummary { get; set; } // dòng gộp "các mục nhỏ"
    public ObservableCollection<DirNode> Children { get; set; } = new();

    long _size;
    public long Size
    {
        get => _size;
        set { if (Set(ref _size, value)) Raise(nameof(SizeText)); }
    }

    long _fileCount;
    public long FileCount
    {
        get => _fileCount;
        set { if (Set(ref _fileCount, value)) Raise(nameof(FilesText)); }
    }

    double _percent;
    public double Percent
    {
        get => _percent;
        set { if (Set(ref _percent, value)) Raise(nameof(PercentText)); }
    }

    public string SizeText => Fmt.Size(Size);
    public string PercentText => $"{Percent:0.0}%";
    public string FilesText => IsSummary ? "" : $"{FileCount:N0} file";

    public void RecalcChildrenPercents()
    {
        foreach (var c in Children)
            c.Percent = Size > 0 ? Math.Min(100.0, c.Size * 100.0 / Size) : 0;
    }
}

public sealed class BigFile
{
    public string Path { get; set; }
    public long Size { get; set; }
    public DateTime Modified { get; set; }
    public string SizeText => Fmt.Size(Size);
    public string ModifiedText => Modified == default ? "" : Modified.ToString("dd/MM/yyyy");
}

/// <summary>Thư mục thư viện / bản build của dự án lập trình có thể tạo lại được.</summary>
public sealed class ProjectJunk : Observable
{
    public string Path { get; set; }
    public string Kind { get; set; }
    public string ProjectName { get; set; }
    public string Description { get; set; }
    public long Size { get; set; }
    public int IdleDays { get; set; }
    public bool IsStale => IdleDays >= ProjectJunkFinder.StaleDays;

    public string SizeText => Fmt.Size(Size);
    public string StatusText => IsStale
        ? $"Cũ ({IdleDays} ngày)"
        : IdleDays <= 0 ? "Mới (hôm nay)" : $"Mới ({IdleDays} ngày)";
    public Brush StatusBrush => IsStale
        ? Brushes.SeaGreen
        : new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B));

    bool _checked;
    public bool IsChecked { get => _checked; set => Set(ref _checked, value); }
}

public sealed class DiskScanResult
{
    public DirNode Root;
    public List<BigFile> TopFiles = new();
    public List<ProjectJunk> ProjectJunks = new();
    public string Method;

    /// <summary>Cập nhật cây ngay sau khi xoá một thư mục (không cần quét lại cả ổ).</summary>
    public bool RemoveDirectory(string fullPath)
    {
        var key = NormKey(fullPath);
        if (key == null || Root == null) return false;
        var node = FindNode(Root, key);
        if (node == null || node.Parent == null) return false;

        long deltaSize = node.Size;
        long deltaFiles = node.FileCount;
        var parent = node.Parent;
        parent.Children.Remove(node);
        SubtractUp(parent, deltaSize, deltaFiles);

        var prefix = key + "\\";
        TopFiles.RemoveAll(f => NormKey(f.Path) is { } fk && (fk.Equals(key, StringComparison.OrdinalIgnoreCase) || fk.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));
        ProjectJunks.RemoveAll(j => NormKey(j.Path) is { } jk && (jk.Equals(key, StringComparison.OrdinalIgnoreCase) || jk.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));
        return true;
    }

    /// <summary>Cập nhật cây ngay sau khi xoá một file lớn.</summary>
    public bool RemoveFile(string fullPath, long fileSize)
    {
        var key = NormKey(fullPath);
        if (key == null || Root == null) return false;
        TopFiles.RemoveAll(f => NormKey(f.Path)?.Equals(key, StringComparison.OrdinalIgnoreCase) == true);

        // Tìm thư mục cha gần nhất còn trong cây
        var cur = Path.GetDirectoryName(key);
        DirNode host = null;
        while (!string.IsNullOrEmpty(cur))
        {
            host = FindNode(Root, NormKey(cur));
            if (host != null) break;
            var next = Path.GetDirectoryName(cur);
            if (next == cur) break;
            cur = next;
        }
        host ??= Root;
        SubtractUp(host, fileSize, 1);
        return true;
    }

    static void SubtractUp(DirNode start, long deltaSize, long deltaFiles)
    {
        for (var cur = start; cur != null; cur = cur.Parent)
        {
            cur.Size = Math.Max(0, cur.Size - deltaSize);
            cur.FileCount = Math.Max(0, cur.FileCount - deltaFiles);
            cur.RecalcChildrenPercents();
        }
    }

    static DirNode FindNode(DirNode root, string normKey)
    {
        if (NormKey(root.FullPath)?.Equals(normKey, StringComparison.OrdinalIgnoreCase) == true) return root;
        foreach (var c in root.Children)
        {
            if (c.IsSummary || string.IsNullOrEmpty(c.FullPath)) continue;
            var ck = NormKey(c.FullPath);
            if (ck == null) continue;
            if (ck.Equals(normKey, StringComparison.OrdinalIgnoreCase)) return c;
            if (normKey.StartsWith(ck + "\\", StringComparison.OrdinalIgnoreCase))
                return FindNode(c, normKey);
        }
        return null;
    }

    static string NormKey(string p)
    {
        if (string.IsNullOrWhiteSpace(p)) return null;
        var s = p.Trim();
        return s.Length <= 3 ? s.TrimEnd('\\') : s.TrimEnd('\\');
    }
}

/// <summary>Quét dung lượng: dùng WizTree nếu có (rất nhanh), không thì tự quét.</summary>
public static class DiskTree
{
    const int TopN = 200;
    const long MinNode = 1L << 20; // thư mục < 1 MB gộp lại cho gọn

    public static Task<DiskScanResult> ScanAsync(string root, IProgress<string> progress, CancellationToken ct) => Task.Run(() =>
    {
        root = Path.GetFullPath(root);
        if (!root.EndsWith('\\')) root += "\\";
        DiskScanResult res = null;
        var wt = WizTreeTool.Exe;
        if (wt != null)
        {
            try { res = ScanWizTree(wt, root, progress, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { progress?.Report("WizTree lỗi (" + ex.Message + "), chuyển sang bộ quét riêng…"); }
        }
        res ??= ScanOwn(root, progress, ct);
        progress?.Report("Đang phân tích rác dự án cũ…");
        res.ProjectJunks = ProjectJunkFinder.Find(res.Root, ct: ct);
        return res;
    }, ct);

    // ---------- WizTree ----------
    static DiskScanResult ScanWizTree(string exe, string root, IProgress<string> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(AppPaths.Tools);
        var csv = Path.Combine(AppPaths.Tools, "wiztree_export.csv");
        try
        {
            progress?.Report("WizTree đang đọc bảng file của ổ đĩa…");
            // Gốc ổ đĩa truyền dạng C:\ (không ngoặc kép, tránh \" bị hiểu là ký tự thoát); thư mục thì bỏ \ cuối
            var target = root.Length <= 3 ? root : $"\"{root.TrimEnd('\\')}\"";
            var psi = new System.Diagnostics.ProcessStartInfo(exe, $"{target} /export=\"{csv}\" /admin=1")
            { UseShellExecute = false, CreateNoWindow = true };
            using (var p = System.Diagnostics.Process.Start(psi))
            {
                while (!p.WaitForExit(500)) if (ct.IsCancellationRequested) { try { p.Kill(); } catch { } ct.ThrowIfCancellationRequested(); }
            }
            if (!File.Exists(csv)) throw new Exception("WizTree không xuất được file");
            progress?.Report("Đang đọc kết quả WizTree…");

            var nodes = new Dictionary<string, DirNode>(StringComparer.OrdinalIgnoreCase);
            var rawKids = new Dictionary<DirNode, List<DirNode>>();
            var top = new PriorityQueue<BigFile, long>();
            DirNode rootNode = null;
            long lineNo = 0;
            foreach (var line in File.ReadLines(csv))
            {
                if (++lineNo <= 2) continue; // dòng quảng cáo + tiêu đề
                if ((lineNo & 0xFFFF) == 0) { ct.ThrowIfCancellationRequested(); progress?.Report($"Đang đọc kết quả WizTree… {lineNo:N0} dòng"); }
                if (!ParseLine(line, out var path, out var cols)) continue;
                long alloc = cols.Length > 1 ? L(cols[1]) : 0;   // Allocated: dung lượng thật trên đĩa
                if (path.EndsWith('\\'))
                {
                    var key = path.TrimEnd('\\');
                    var node = new DirNode
                    {
                        FullPath = path.Length <= 3 ? path : key,
                        Name = path.Length <= 3 ? path : Path.GetFileName(key),
                        Size = alloc,
                        FileCount = cols.Length > 4 ? L(cols[4]) : 0,
                    };
                    nodes[key] = node;
                    rootNode ??= node;
                }
                else
                {
                    if (top.Count < TopN || alloc > top.Peek().Size)
                    {
                        DateTime.TryParseExact(cols.Length > 2 ? cols[2] : "", "yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture,
                            DateTimeStyles.None, out var mod);
                        top.Enqueue(new BigFile { Path = path, Size = alloc, Modified = mod }, alloc);
                        if (top.Count > TopN) top.Dequeue();
                    }
                }
            }
            if (rootNode == null) throw new Exception("file kết quả rỗng");
            // Nối con vào cha sau khi đọc hết (không phụ thuộc thứ tự dòng trong CSV)
            foreach (var (key, node) in nodes)
            {
                if (node == rootNode) continue;
                var parent = Path.GetDirectoryName(key)?.TrimEnd('\\');
                if (parent != null && nodes.TryGetValue(parent, out var pn))
                {
                    if (!rawKids.TryGetValue(pn, out var list)) rawKids[pn] = list = new();
                    list.Add(node);
                }
            }
            Finish(rootNode, rawKids);
            var res = new DiskScanResult { Root = rootNode, Method = "WizTree (đọc bảng MFT, dung lượng thật trên đĩa)" };
            while (top.Count > 0) res.TopFiles.Add(top.Dequeue());
            res.TopFiles.Reverse();
            return res;
        }
        finally
        {
            try { File.Delete(csv); } catch { }
        }
    }

    static long L(string s) => long.TryParse(s, out var v) ? v : 0;

    static bool ParseLine(string line, out string path, out string[] cols)
    {
        path = null; cols = null;
        if (line.Length == 0 || line[0] != '"') return false;
        var sb = new System.Text.StringBuilder();
        int i = 1;
        for (; i < line.Length; i++)
        {
            if (line[i] == '"')
            {
                if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else break;
            }
            else sb.Append(line[i]);
        }
        path = sb.ToString();
        var rest = i + 2 <= line.Length ? line.Substring(Math.Min(line.Length, i + 2)) : "";
        cols = rest.Split(',');
        return true;
    }

    // ---------- Bộ quét riêng ----------
    static DiskScanResult ScanOwn(string root, IProgress<string> progress, CancellationToken ct)
    {
        var top = new PriorityQueue<BigFile, long>();
        var gate = new object();
        long count = 0;
        var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false };

        DirNode Scan(string dir, int depth)
        {
            ct.ThrowIfCancellationRequested();
            var node = new DirNode { FullPath = dir, Name = dir.Length <= 3 ? dir : Path.GetFileName(dir) };
            List<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(dir).EnumerateFileSystemInfos("*", opts).ToList(); }
            catch { return node; }
            var subdirs = new List<string>();
            long ownSize = 0, ownFiles = 0;
            foreach (var e in entries)
            {
                if (PathGlob.IsReparse(e) || PathGlob.IsCloud(e)) continue;
                if (e is DirectoryInfo) subdirs.Add(e.FullName);
                else if (e is FileInfo f)
                {
                    ownSize += f.Length; ownFiles++;
                    lock (gate)
                    {
                        if (top.Count < TopN || f.Length > top.Peek().Size)
                        {
                            top.Enqueue(new BigFile { Path = f.FullName, Size = f.Length, Modified = f.LastWriteTime }, f.Length);
                            if (top.Count > TopN) top.Dequeue();
                        }
                    }
                }
            }
            var n = Interlocked.Add(ref count, entries.Count);
            if (n % 20000 < entries.Count) progress?.Report($"Đang tự quét… {n:N0} mục");
            var children = new DirNode[subdirs.Count];
            if (depth < 2)
                Parallel.For(0, subdirs.Count, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
                    i => children[i] = Scan(subdirs[i], depth + 1));
            else
                for (int i = 0; i < subdirs.Count; i++) children[i] = Scan(subdirs[i], depth + 1);
            var list = new List<DirNode>(children.Length);
            foreach (var c in children) { list.Add(c); ownSize += c.Size; ownFiles += c.FileCount; }
            node.Size = ownSize;
            node.FileCount = ownFiles;
            FinishChildren(node, list);
            return node;
        }

        var rootNode = Scan(root.Length <= 3 ? root : root.TrimEnd('\\'), 0);
        var res = new DiskScanResult { Root = rootNode, Method = "Bộ quét riêng (kích thước file, chậm hơn WizTree)" };
        while (top.Count > 0) res.TopFiles.Add(top.Dequeue());
        res.TopFiles.Reverse();
        return res;
    }

    static void Finish(DirNode n, Dictionary<DirNode, List<DirNode>> rawKids)
    {
        if (!rawKids.TryGetValue(n, out var list) || list.Count == 0) return;
        foreach (var c in list) Finish(c, rawKids);
        FinishChildren(n, list);
    }

    /// <summary>Sắp xếp theo dung lượng, gộp thư mục nhỏ, tính %, gắn Parent.</summary>
    static void FinishChildren(DirNode n, List<DirNode> list)
    {
        var big = list.Where(c => c.Size >= MinNode).OrderByDescending(c => c.Size).ToList();
        var small = list.Where(c => c.Size < MinNode).ToList();
        var oc = new ObservableCollection<DirNode>();
        foreach (var c in big)
        {
            c.Parent = n;
            c.Percent = n.Size > 0 ? Math.Min(100.0, c.Size * 100.0 / n.Size) : 0;
            oc.Add(c);
        }
        if (small.Count > 0)
        {
            long s = small.Sum(c => c.Size);
            oc.Add(new DirNode
            {
                Parent = n,
                Name = $"… {small.Count:N0} thư mục nhỏ hơn 1 MB", IsSummary = true, Size = s,
                Percent = n.Size > 0 ? Math.Min(100.0, s * 100.0 / n.Size) : 0,
            });
        }
        n.Children = oc;
    }
}

/// <summary>Nhận diện thư mục thư viện / build của dự án lập trình từ cây dung lượng đã quét và đo số ngày bỏ không.</summary>
public static class ProjectJunkFinder
{
    public const int StaleDays = 30;
    public const long DefaultMinSize = 10L << 20; // mặc định chỉ gợi ý thư mục >= 10 MB

    static readonly HashSet<string> SkipNamesForIdle = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "target", "build", "dist", ".next", ".turbo", ".parcel-cache",
        ".nuxt", ".svelte-kit", ".dart_tool", ".venv", "venv", "__pycache__", ".gradle", "bin", "obj",
    };

    static readonly HashSet<string> NextFamily = new(StringComparer.OrdinalIgnoreCase)
    {
        ".next", ".turbo", ".parcel-cache", ".nuxt", ".svelte-kit", ".dart_tool",
    };

    static readonly List<string> SystemAreaPrefixes = BuildSystemAreas();

    static List<string> BuildSystemAreas()
    {
        var list = new List<string>();
        foreach (var p in new[]
                 {
                     Env.WinDir, Env.ProgramFiles, Env.ProgramFilesX86, Env.ProgramData,
                     Path.Combine(Env.Local, "Programs"), Path.Combine(Env.Local, "Packages"),
                     AppPaths.Root,
                 })
        {
            var n = Safety.N(p);
            if (!string.IsNullOrEmpty(n)) list.Add(n);
        }
        return list;
    }

    static bool InPrefix(string normPath, string prefix) =>
        normPath.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
        normPath.StartsWith(prefix + "\\", StringComparison.OrdinalIgnoreCase);

    static bool InAppData(string normPath)
    {
        foreach (var r in new[] { Env.Local, Env.Roaming, Env.LocalLow })
        {
            var n = Safety.N(r);
            if (!string.IsNullOrEmpty(n) && InPrefix(normPath, n)) return true;
        }
        return false;
    }

    static bool InSystemArea(string normPath) =>
        SystemAreaPrefixes.Any(p => InPrefix(normPath, p));

    static string FindGitRepo(string dirPath)
    {
        var cur = Path.GetDirectoryName(dirPath);
        for (int i = 0; i < 6 && !string.IsNullOrEmpty(cur); i++)
        {
            var g = Path.Combine(cur, ".git");
            if (Directory.Exists(g) || File.Exists(g)) return cur; // hỗ trợ cả git worktree (.git là file)
            var next = Path.GetDirectoryName(cur);
            if (next == cur) break;
            cur = next;
        }
        return null;
    }

    static bool HasSibling(string dirPath, params string[] names)
    {
        var parent = Path.GetDirectoryName(dirPath);
        if (string.IsNullOrEmpty(parent)) return false;
        return names.Any(n => File.Exists(Path.Combine(parent, n)));
    }

    static int MeasureIdleDays(string projectRoot, Dictionary<string, int> cache)
    {
        if (cache.TryGetValue(projectRoot, out var cached)) return cached;
        DateTime newest = DateTime.MinValue;
        void Touch(DateTime t) { if (t > newest) newest = t; }

        try
        {
            foreach (var rel in new[] { @".git\index", @".git\HEAD", @".git\logs\HEAD" })
            {
                var p = Path.Combine(projectRoot, rel);
                if (File.Exists(p)) Touch(File.GetLastWriteTimeUtc(p));
            }

            var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false };
            var stack = new Stack<(string Dir, int Depth)>();
            stack.Push((projectRoot, 0));
            int seen = 0;
            while (stack.Count > 0 && seen < 2000)
            {
                var (d, depth) = stack.Pop();
                IEnumerable<FileSystemInfo> entries;
                try { entries = new DirectoryInfo(d).EnumerateFileSystemInfos("*", opts); }
                catch { continue; }
                foreach (var e in entries)
                {
                    if (++seen > 2000) break;
                    if (SkipNamesForIdle.Contains(e.Name) || PathGlob.IsReparse(e)) continue;
                    Touch(e.LastWriteTimeUtc);
                    if (e is DirectoryInfo && depth < 3) stack.Push((e.FullName, depth + 1));
                }
            }
        }
        catch { }

        int days = newest == DateTime.MinValue ? 0 : Math.Max(0, (int)(DateTime.UtcNow - newest).TotalDays);
        cache[projectRoot] = days;
        return days;
    }

    public static List<ProjectJunk> Find(DirNode root, long minSize = DefaultMinSize, CancellationToken ct = default)
    {
        var results = new List<ProjectJunk>();
        if (root == null) return results;
        var idleCache = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        void Walk(DirNode node)
        {
            ct.ThrowIfCancellationRequested();
            if (node.IsSummary || string.IsNullOrEmpty(node.FullPath)) return;
            if (node.Size < minSize) return;

            var norm = Safety.N(node.FullPath);
            if (norm == null || InSystemArea(norm)) return;

            if (TryClassify(node, norm, minSize, idleCache, out var junk))
            {
                results.Add(junk);
                return; // không chui tiếp vào con (vd node_modules lồng nhau)
            }

            foreach (var c in node.Children) Walk(c);
        }

        Walk(root);
        return results
            .OrderByDescending(j => j.IsStale)
            .ThenByDescending(j => j.Size)
            .ToList();
    }

    static bool TryClassify(DirNode node, string normPath, long minSize, Dictionary<string, int> idleCache, out ProjectJunk junk)
    {
        junk = null;
        var name = Path.GetFileName(normPath);
        if (string.IsNullOrEmpty(name)) return false;

        string desc = null;
        string projectRoot = null;

        if (name.Equals("node_modules", StringComparison.OrdinalIgnoreCase))
        {
            var repo = FindGitRepo(normPath);
            if (repo != null && HasSibling(normPath, "package.json"))
            {
                desc = "Thư viện npm — chạy lại npm install khi cần";
                projectRoot = repo;
            }
        }
        else if (NextFamily.Contains(name))
        {
            var repo = FindGitRepo(normPath);
            if (repo != null)
            {
                desc = "Cache bản build web — tự tạo lại khi build";
                projectRoot = repo;
            }
        }
        else if (name.Equals("target", StringComparison.OrdinalIgnoreCase))
        {
            var repo = FindGitRepo(normPath);
            if (repo != null && (HasSibling(normPath, "Cargo.toml", "pom.xml") || File.Exists(Path.Combine(normPath, "CACHEDIR.TAG"))))
            {
                desc = "Bản build Rust/Java — giống cargo clean";
                projectRoot = repo;
            }
        }
        else if (name.Equals("build", StringComparison.OrdinalIgnoreCase))
        {
            var repo = FindGitRepo(normPath);
            if (repo != null && HasSibling(normPath, "pubspec.yaml", "build.gradle", "build.gradle.kts", "CMakeLists.txt"))
            {
                desc = "Thư mục build — tạo lại được khi biên dịch";
                projectRoot = repo;
            }
        }
        else if (name.Equals("dist", StringComparison.OrdinalIgnoreCase))
        {
            var repo = FindGitRepo(normPath);
            if (repo != null && HasSibling(normPath, "package.json", "pyproject.toml"))
            {
                desc = "Bản đóng gói build — tạo lại được";
                projectRoot = repo;
            }
        }
        else if ((name.Equals(".venv", StringComparison.OrdinalIgnoreCase) || name.Equals("venv", StringComparison.OrdinalIgnoreCase))
                 && File.Exists(Path.Combine(normPath, "pyvenv.cfg")))
        {
            var repo = FindGitRepo(normPath);
            if (repo != null || !InAppData(normPath))
            {
                desc = "Môi trường ảo Python — tạo lại bằng pip/uv";
                projectRoot = repo ?? Path.GetDirectoryName(normPath);
            }
        }
        else if (name.Equals("__pycache__", StringComparison.OrdinalIgnoreCase) && !InAppData(normPath) &&
                 node.Size >= Math.Max(minSize, minSize > 0 ? 20L << 20 : 0))
        {
            desc = "Bytecode Python tự sinh — Python tự tạo lại khi chạy";
            projectRoot = FindGitRepo(normPath) ?? Path.GetDirectoryName(normPath);
        }

        if (desc == null || string.IsNullOrEmpty(projectRoot)) return false;
        if (!Safety.CanRecycle(normPath, out _)) return false;

        int idle = MeasureIdleDays(projectRoot, idleCache);
        junk = new ProjectJunk
        {
            Path = normPath,
            Kind = name,
            ProjectName = Path.GetFileName(projectRoot.TrimEnd('\\')),
            Description = desc,
            Size = node.Size,
            IdleDays = idle,
        };
        return true;
    }
}
