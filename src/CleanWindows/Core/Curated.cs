using System.Text.Json;
using System.Text.RegularExpressions;
using static CleanWindows.Core.Env;

namespace CleanWindows.Core;

/// <summary>Bộ luật tích hợp sẵn, đã kiểm chứng an toàn (nguồn "Tích hợp").</summary>
public static class Curated
{
    const string Src = "Tích hợp";

    static Target Dir(string path, bool removeSelf = false, int minAgeHours = 0, string[] patterns = null,
        bool recurse = true, bool removeSubdirs = true) => new()
    {
        Path = path, IsDir = true, RemoveSelf = removeSelf, MinAgeHours = minAgeHours, Patterns = patterns,
        Recurse = recurse, RemoveSubdirs = removeSubdirs,
    };

    static CleanItem Item(string id, string name, string group, Level level, string note, IEnumerable<Target> targets,
        params ProcGuard[] guards)
    {
        var it = new CleanItem { Id = id, Name = name, Group = group, Level = level, Note = note, Source = Src };
        it.Targets.AddRange(targets);
        it.Guards.AddRange(guards);
        return it;
    }

    static bool HasDir(string p) => Directory.Exists(p) && !PathGlob.IsReparseDir(p);

    static IEnumerable<DirectoryInfo> SubDirs(string p)
    {
        if (!HasDir(p)) return Enumerable.Empty<DirectoryInfo>();
        try
        {
            return new DirectoryInfo(p).EnumerateDirectories("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 })
                .Where(d => !PathGlob.IsReparse(d)).ToList();
        }
        catch { return Enumerable.Empty<DirectoryInfo>(); }
    }

    // ===== Trình duyệt nhân Chromium =====
    static readonly (string Name, string UserData, ProcGuard Guard)[] Browsers =
    {
        ("Thorium", P(Local, "Thorium", "User Data"), new ProcGuard("thorium", "Thorium")),
        ("Google Chrome", P(Local, "Google", "Chrome", "User Data"), new ProcGuard("chrome", "Google Chrome", @"\Google\Chrome\")),
        ("Microsoft Edge", P(Local, "Microsoft", "Edge", "User Data"), new ProcGuard("msedge", "Microsoft Edge (kể cả chạy nền)")),
        ("Brave", P(Local, "BraveSoftware", "Brave-Browser", "User Data"), new ProcGuard("brave", "Brave")),
        ("Cốc Cốc", P(Local, "CocCoc", "Browser", "User Data"), new ProcGuard("browser", "Cốc Cốc", @"\CocCoc\")),
        ("Vivaldi", P(Local, "Vivaldi", "User Data"), new ProcGuard("vivaldi", "Vivaldi")),
        ("Chromium", P(Local, "Chromium", "User Data"), new ProcGuard("chrome", "Chromium", @"\Chromium\")),
        ("Antigravity (trình duyệt riêng)", P(Profile, ".gemini", "antigravity-browser-profile"), null),
    };

    static readonly string[] ProfileCaches =
    {
        "Cache", "Code Cache", "GPUCache", "DawnGraphiteCache", "DawnWebGPUCache", "GraphiteDawnCache",
        @"Service Worker\CacheStorage", @"Service Worker\ScriptCache",
    };

    static readonly string[] RootCaches =
    {
        "component_crx_cache", "extensions_crx_cache", "GrShaderCache", "ShaderCache", "GraphiteDawnCache",
        "GPUPersistentCache", "DawnGraphiteCache", "DawnWebGPUCache",
    };

    // App Electron: gợi ý nhận diện tiến trình
    static readonly Dictionary<string, (string Hint, string Display)> ElectronHints = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Claude"] = (@"\AnthropicClaude\", "Claude Desktop"),
        ["Codex"] = (@"OpenAI.Codex_", "Codex"),
        ["Antigravity"] = (@"\Antigravity\", "Antigravity"),
        ["Antigravity IDE"] = (@"\Antigravity IDE\", "Antigravity IDE"),
        ["Code"] = (@"\Microsoft VS Code\", "VS Code"),
        ["Telegram Desktop"] = (@"\Telegram Desktop\", "Telegram"),
    };

    static readonly Dictionary<string, string> IdeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        [".vscode"] = "VS Code", [".vscode-insiders"] = "VS Code Insiders", [".antigravity-ide"] = "Antigravity IDE",
        [".antigravity"] = "Antigravity", [".cursor"] = "Cursor", [".windsurf"] = "Windsurf", [".kiro"] = "Kiro",
    };

    public static List<CleanItem> Build()
    {
        var items = new List<CleanItem>();
        AddBrowsers(items);
        AddElectron(items);
        AddCapCut(items);
        AddIdeObsolete(items);
        AddOldVersions(items);
        AddDevCaches(items);
        AddWindows(items);
        AddInfo(items);
        return items;
    }

    static void AddBrowsers(List<CleanItem> items)
    {
        foreach (var (name, userData, guard) in Browsers)
        {
            if (!HasDir(userData)) continue;
            var targets = new List<Target>();
            int profiles = 0;
            foreach (var d in SubDirs(userData))
            {
                if (!File.Exists(P(d.FullName, "Preferences"))) continue;
                profiles++;
                foreach (var c in ProfileCaches)
                    if (HasDir(P(d.FullName, c))) targets.Add(Dir(P(d.FullName, c), removeSelf: true));
            }
            foreach (var c in RootCaches)
                if (HasDir(P(userData, c))) targets.Add(Dir(P(userData, c), removeSelf: true));
            if (targets.Count == 0) continue;
            var note = $"Chỉ xoá bộ nhớ đệm (cache) của {profiles} profile. KHÔNG mất đăng nhập, mật khẩu, bookmark, lịch sử. " +
                       "Lần đầu mở lại các trang sẽ tải chậm hơn chút.";
            if (guard == null) note += " Nên tắt trình duyệt này trước; file đang dùng sẽ được bỏ qua.";
            items.Add(Item("browser:" + name, $"Cache trình duyệt {name}", "Trình duyệt", Level.Safe, note, targets,
                guard == null ? Array.Empty<ProcGuard>() : new[] { guard }));
        }
    }

    static void AddElectron(List<CleanItem> items)
    {
        foreach (var root in new[] { Roaming, Local })
        foreach (var d in SubDirs(root))
        {
            if (!HasDir(P(d.FullName, "Code Cache")) && !HasDir(P(d.FullName, "GPUCache"))) continue;
            bool vscodeFamily = File.Exists(P(d.FullName, "User", "settings.json")) || HasDir(P(d.FullName, "CachedExtensionVSIXs"));
            var names = new List<string> { "Cache", "Code Cache", "GPUCache", "DawnGraphiteCache", "DawnWebGPUCache", "GraphiteDawnCache" };
            if (vscodeFamily) names.AddRange(new[] { "CachedData", "CachedExtensionVSIXs" });
            var targets = names.Where(n => HasDir(P(d.FullName, n))).Select(n => Dir(P(d.FullName, n), removeSelf: true)).ToList();
            if (targets.Count == 0) continue;
            var (hint, display) = ElectronHints.TryGetValue(d.Name, out var h) ? h : ($@"\{d.Name}\", d.Name);
            var note = "Bộ nhớ đệm của app (nhân Chromium/Electron). Xoá xong app tự tạo lại, không mất dữ liệu hay đăng nhập." +
                       (vscodeFamily ? " Có cả bản cài extension đã tải về (CachedExtensionVSIXs)." : "");
            items.Add(Item("electron:" + d.FullName, $"Cache ứng dụng {display}", "Ứng dụng", Level.Safe, note, targets,
                new ProcGuard(null, display, hint)));
        }
    }

    static void AddCapCut(List<CleanItem> items)
    {
        var ud = P(Local, "CapCut", "User Data");
        if (!HasDir(ud)) return;
        var targets = new List<Target>();
        foreach (var sub in new[] { "Cache", "Download", "Log", "VELog", "ByteBench", "Crash" })
            if (HasDir(P(ud, sub))) targets.Add(Dir(P(ud, sub)));
        var cef = P(ud, "CEF");
        if (HasDir(cef))
        {
            foreach (var sub in new[] { "Cache", "Code Cache", "GPUCache", "GraphiteDawnCache", "GrShaderCache", "ShaderCache", "DawnGraphiteCache", "DawnWebGPUCache" })
                if (HasDir(P(cef, sub))) targets.Add(Dir(P(cef, sub), removeSelf: true));
            var cefLog = P(cef, "cef_log.log");
            if (File.Exists(cefLog)) targets.Add(new Target { Path = cefLog, IsDir = false });
        }
        if (targets.Count == 0) return;
        items.Add(Item("capcut-cache", "Cache & file tạm CapCut", "Ứng dụng", Level.Safe,
            "Chỉ xoá bộ nhớ đệm, log và file tải tạm của CapCut (giữ nguyên dự án Projects, cài đặt và tài khoản).",
            targets, new ProcGuard("CapCut", "CapCut")));
    }

    static void AddIdeObsolete(List<CleanItem> items)
    {
        foreach (var obs in PathGlob.Entries(P(Profile, ".*", "extensions", ".obsolete")))
        {
            try
            {
                var extDir = Path.GetDirectoryName(obs);
                var ideFolder = Path.GetFileName(Path.GetDirectoryName(extDir));
                using var doc = JsonDocument.Parse(File.ReadAllText(obs));
                var targets = new List<Target>();
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Value.ValueKind != JsonValueKind.True) continue;
                    var name = prop.Name.Trim();
                    if (name.Length < 3 || name.Contains('\\') || name.Contains('/') || name.Contains("..") || name.Contains(':')) continue;
                    var dir = P(extDir, name);
                    // phải đúng là 1 thư mục con trực tiếp của extensions (file .obsolete hỏng thì bỏ qua)
                    if (!Path.GetFileName(dir).Equals(name, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(Path.GetDirectoryName(dir), extDir, StringComparison.OrdinalIgnoreCase)) continue;
                    if (HasDir(dir)) targets.Add(Dir(dir, removeSelf: true));
                }
                if (targets.Count == 0) continue;
                var ide = IdeNames.TryGetValue(ideFolder, out var n) ? n : ideFolder;
                items.Add(Item("ideobs:" + ideFolder, $"Extension cũ của {ide} ({targets.Count} bản)", "Lập trình", Level.Safe,
                    $"Chính {ide} đã đánh dấu bỏ các bản này (file .obsolete) sau khi cập nhật, chỉ là chưa tự xoá. " +
                    "Bản đang dùng không bị ảnh hưởng.", targets));
            }
            catch { }
        }

        // Thư mục giải nén tạm bị kẹt khi cài/cập nhật extension IDE (.xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx, cũ hơn 3 ngày)
        var stagingCut = DateTime.UtcNow.AddDays(-3);
        foreach (var extDir in PathGlob.Dirs(P(Profile, ".*", "extensions")))
        {
            var ideFolder = Path.GetFileName(Path.GetDirectoryName(extDir));
            var stuck = SubDirs(extDir)
                .Where(d => d.Name.Length == 37 && d.Name[0] == '.' && Guid.TryParseExact(d.Name.AsSpan(1), "D", out _) &&
                            d.LastWriteTimeUtc < stagingCut)
                .Select(d => Dir(d.FullName, removeSelf: true)).ToList();
            if (stuck.Count == 0) continue;
            var ide = IdeNames.TryGetValue(ideFolder, out var n) ? n : ideFolder;
            items.Add(Item("idestaging:" + ideFolder, $"Thư mục cài dở extension của {ide} ({stuck.Count} mục)", "Lập trình", Level.Safe,
                $"Thư mục giải nén tạm khi {ide} cập nhật extension nhưng bị tắt ngang (đã cũ hơn 3 ngày). Xoá không ảnh hưởng extension đang dùng.", stuck));
        }

        // Thư mục tạm bị kẹt khi npm cập nhật gói toàn cục (.<tên>-<8 ký tự>, cũ hơn 3 ngày)
        var npmStagingRe = new Regex(@"^\.[a-z0-9._-]+-[A-Za-z0-9]{8}$", RegexOptions.Compiled);
        var npmRoots = new List<string> { P(Roaming, "npm", "node_modules") };
        npmRoots.AddRange(PathGlob.Dirs(P(Roaming, "npm", "node_modules", "@*")));
        var npmStuck = npmRoots.SelectMany(SubDirs)
            .Where(d => npmStagingRe.IsMatch(d.Name) && d.LastWriteTimeUtc < stagingCut)
            .Select(d => Dir(d.FullName, removeSelf: true)).ToList();
        if (npmStuck.Count > 0)
            items.Add(Item("npm-global-staging", $"Thư mục cập nhật dở của npm ({npmStuck.Count} mục)", "Lập trình", Level.Safe,
                "Thư mục tạm do npm tạo khi nâng cấp công cụ dòng lệnh nhưng bị ngắt quãng (đã cũ hơn 3 ngày). Công cụ đang dùng giữ nguyên.", npmStuck));
    }

    static readonly Regex VerNumsRe = new(@"\d+", RegexOptions.Compiled);
    static readonly Regex PureVerDirRe = new(@"^\d+\.\d+(?:\.\d+)*$", RegexOptions.Compiled);
    static readonly Regex PlaywrightRevRe = new(@"^([a-zA-Z0-9_]+)-(\d+)$", RegexOptions.Compiled);

    internal static int[] ParseVer(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var ms = VerNumsRe.Matches(s);
        if (ms.Count < 2) return null;
        var arr = new int[ms.Count];
        for (int i = 0; i < ms.Count; i++)
            if (!int.TryParse(ms[i].Value, out arr[i])) return null;
        return arr;
    }

    internal static int CompareVer(int[] a, int[] b)
    {
        int len = Math.Max(a.Length, b.Length);
        for (int i = 0; i < len; i++)
        {
            int va = i < a.Length ? a[i] : 0;
            int vb = i < b.Length ? b[i] : 0;
            if (va != vb) return va.CompareTo(vb);
        }
        return a.Length.CompareTo(b.Length);
    }

    internal static List<(string OldPath, string OldName, string KeptName, bool IsDir)> FindVersionedOld(
        string containerDir, Func<DirectoryInfo, bool> isNewestComplete, params string[] oldExeNames)
    {
        var result = new List<(string, string, string, bool)>();
        if (!HasDir(containerDir)) return result;
        var vers = SubDirs(containerDir)
            .Where(d => PureVerDirRe.IsMatch(d.Name))
            .Select(d => (Dir: d, Ver: ParseVer(d.Name)))
            .Where(x => x.Ver != null)
            .ToList();
        vers.Sort((a, b) => CompareVer(b.Ver, a.Ver));
        if (vers.Count >= 2 && isNewestComplete(vers[0].Dir))
        {
            var kept = vers[0].Dir.Name;
            foreach (var x in vers.Skip(1))
                result.Add((x.Dir.FullName, x.Dir.Name, kept, true));
        }
        foreach (var oldExe in oldExeNames)
        {
            var p = P(containerDir, oldExe);
            if (File.Exists(p) && !PathGlob.IsReparseDir(p))
                result.Add((p, oldExe, "bản hiện tại", false));
        }
        return result;
    }

    internal static List<(string OldPath, string OldName, string KeptName)> FindPlaywrightOld(string pwDir)
    {
        var result = new List<(string, string, string)>();
        if (!HasDir(pwDir)) return result;
        var groups = new Dictionary<string, List<(long Rev, DirectoryInfo Dir)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in SubDirs(pwDir))
        {
            var m = PlaywrightRevRe.Match(d.Name);
            if (!m.Success || !long.TryParse(m.Groups[2].Value, out var rev)) continue;
            var key = m.Groups[1].Value;
            if (!groups.TryGetValue(key, out var list)) groups[key] = list = new();
            list.Add((rev, d));
        }
        foreach (var (_, list) in groups)
        {
            if (list.Count < 2) continue;
            list.Sort((a, b) => b.Rev.CompareTo(a.Rev));
            var kept = list[0].Dir.Name;
            foreach (var x in list.Skip(1))
                result.Add((x.Dir.FullName, x.Dir.Name, kept));
        }
        return result;
    }

    static bool HasLargeFile(DirectoryInfo dir, string pattern, long minBytes)
    {
        try { return dir.EnumerateFiles(pattern).Any(f => f.Length > minBytes); }
        catch { return false; }
    }

    static void AddOldVersions(List<CleanItem> items)
    {
        // App kiểu Squirrel / Launcher lưu nhiều thư mục app-<phiên bản> (Claude Desktop, Google\Gemini, Discord, Slack...): giữ bản mới nhất
        var appCandidates = SubDirs(Local).Select(d => (Dir: d, Display: d.Name)).ToList();
        foreach (var vendor in new[] { "Google", "Microsoft", "Anthropic" })
            foreach (var sub in SubDirs(P(Local, vendor)))
                appCandidates.Add((sub, $"{vendor} {sub.Name}"));

        foreach (var (d, display) in appCandidates)
        {
            bool hasLauncher;
            try { hasLauncher = File.Exists(P(d.FullName, "Update.exe")) || d.EnumerateFiles("*.exe").Any(); }
            catch { hasLauncher = false; }
            if (!hasLauncher) continue;

            var vers = SubDirs(d.FullName).Where(x => x.Name.StartsWith("app-", StringComparison.OrdinalIgnoreCase))
                .Select(x => (Dir: x, Ver: ParseVer(x.Name))).Where(x => x.Ver != null).ToList();
            vers.Sort((a, b) => CompareVer(b.Ver, a.Ver));
            if (vers.Count < 2) continue;
            // Bản mới nhất phải "hoàn chỉnh" (có file .exe > 1 MB), không thì có thể là bản cập nhật hỏng dở -> không xoá bản cũ
            if (!HasLargeFile(vers[0].Dir, "*.exe", 1L << 20)) continue;
            var targets = vers.Skip(1).Select(x => Dir(x.Dir.FullName, removeSelf: true)).ToList();
            items.Add(Item("squirrel:" + d.FullName, $"Bản cũ của {display} ({targets.Count} bản)", "Ứng dụng", Level.Safe,
                $"Mỗi lần cập nhật app để lại bản cũ. Giữ bản mới nhất {vers[0].Dir.Name}, xoá các bản cũ hơn.", targets,
                new ProcGuard(null, display, $@"\{d.Name}\")));
        }

        // CapCut: bản cũ trong AppData\Local\CapCut\Apps\<phiên bản>
        var capCutOld = FindVersionedOld(P(Local, "CapCut", "Apps"), d => HasLargeFile(d, "*.exe", 1L << 20));
        if (capCutOld.Count > 0)
            items.Add(Item("capcut-old-versions", $"Bản cũ của CapCut ({capCutOld.Count} bản)", "Ứng dụng", Level.Safe,
                $"CapCut giữ lại bản cũ sau khi cập nhật (mỗi bản thường hơn 1 GB). Giữ bản mới nhất {capCutOld[0].KeptName}.",
                capCutOld.Select(x => Dir(x.OldPath, removeSelf: true)),
                new ProcGuard("CapCut", "CapCut")));

        // Chrome & Edge: thư mục phiên bản cũ + old_chrome.exe / old_msedge.exe
        var browserAppDirs = new (string Id, string Name, string[] Dirs, string OldExe, ProcGuard Guard)[]
        {
            ("chrome-old-versions", "Google Chrome",
                new[] { P(ProgramFiles, "Google", "Chrome", "Application"), P(ProgramFilesX86 ?? "", "Google", "Chrome", "Application"), P(Local, "Google", "Chrome", "Application") },
                "old_chrome.exe", new ProcGuard("chrome", "Google Chrome", @"\Google\Chrome\")),
            ("edge-old-versions", "Microsoft Edge",
                new[] { P(ProgramFilesX86 ?? "", "Microsoft", "Edge", "Application"), P(ProgramFiles, "Microsoft", "Edge", "Application") },
                "old_msedge.exe", new ProcGuard("msedge", "Microsoft Edge (kể cả chạy nền)")),
        };
        foreach (var (id, name, dirs, oldExe, guard) in browserAppDirs)
        {
            var found = new List<(string OldPath, string OldName, string KeptName, bool IsDir)>();
            foreach (var dir in dirs.Where(HasDir).Distinct(StringComparer.OrdinalIgnoreCase))
                found.AddRange(FindVersionedOld(dir, d => HasLargeFile(d, "*.dll", 1L << 20), oldExe));
            if (found.Count == 0) continue;
            var targets = found.Select(x => x.IsDir ? Dir(x.OldPath, removeSelf: true) : new Target { Path = x.OldPath, IsDir = false }).ToList();
            items.Add(Item(id, $"Bản cũ của {name} ({found.Count} mục)", "Trình duyệt", Level.Safe,
                $"Bản cài đặt cũ còn sót sau khi {name} cập nhật (giữ bản mới nhất). Đóng hẳn trình duyệt trước khi dọn.", targets, guard));
        }

        // Playwright: chỉ xoá revision cũ, giữ bản mới nhất của từng loại trình duyệt
        var pwOld = FindPlaywrightOld(P(Local, "ms-playwright"));
        if (pwOld.Count > 0)
            items.Add(Item("playwright-old-versions", $"Playwright: bản trình duyệt cũ ({pwOld.Count} bản)", "Lập trình", Level.Safe,
                "Chỉ xoá các bản trình duyệt test cũ hơn trong ms-playwright, giữ lại bản mới nhất của từng loại (Chromium/Firefox/WebKit).",
                pwOld.Select(x => Dir(x.OldPath, removeSelf: true))));

        // Bộ cài cập nhật đã tải về của các app Electron (*-updater trong AppData\Local, chỉ xoá file cũ hơn 3 ngày)
        var electronUpdaters = SubDirs(Local)
            .Where(d => d.Name.EndsWith("-updater", StringComparison.OrdinalIgnoreCase) &&
                        (File.Exists(P(d.FullName, "installer.exe")) || HasDir(P(d.FullName, "pending"))))
            .Select(d => Dir(d.FullName, minAgeHours: 24 * 3, patterns: new[] { "*.exe", "*.nupkg", "*.blockmap" }, removeSubdirs: false))
            .ToList();
        var squirrelTemp = P(Local, "Squirrel-Temp");
        if (HasDir(squirrelTemp))
            electronUpdaters.Add(Dir(squirrelTemp, minAgeHours: 24 * 3));
        if (electronUpdaters.Count > 0)
            items.Add(Item("electron-updaters", "Bộ cài cập nhật cũ của các app (*-updater / Squirrel-Temp)", "Ứng dụng", Level.Safe,
                "File cài đặt (.exe/.nupkg) mà các ứng dụng tải về khi tự nâng cấp (ZCode, Antigravity, Qwen…). Chỉ xoá file đã cũ hơn 3 ngày, giữ nguyên bản mới tải.",
                electronUpdaters));

        // Gói cài đặt Squirrel cũ còn sót trong AppData\Local\<App>\packages (giữ gói .nupkg mới nhất, xoá gói cũ >3 ngày & SquirrelTemp >1 ngày)
        var skipLocal = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Microsoft", "Packages", "Programs", "Temp", "Application Data" };
        var sqPkgTargets = new List<Target>();
        var cut3d = DateTime.UtcNow.AddDays(-3);
        foreach (var d in SubDirs(Local))
        {
            if (skipLocal.Contains(d.Name)) continue;
            var pkgDir = P(d.FullName, "packages");
            if (!HasDir(pkgDir)) continue;
            try
            {
                var nupkgs = new DirectoryInfo(pkgDir).EnumerateFiles("*.nupkg", new EnumerationOptions { IgnoreInaccessible = true })
                    .Where(f => !PathGlob.IsReparse(f))
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .ToList();
                // Giữ gói mới nhất để cập nhật delta vẫn mượt; chỉ xoá các gói cũ hơn 3 ngày
                foreach (var oldPkg in nupkgs.Skip(1).Where(f => f.LastWriteTimeUtc < cut3d))
                    sqPkgTargets.Add(new Target { Path = oldPkg.FullName, IsDir = false });
            }
            catch { }
            var sqTmp = P(pkgDir, "SquirrelTemp");
            if (HasDir(sqTmp)) sqPkgTargets.Add(Dir(sqTmp, minAgeHours: 24));
        }
        if (sqPkgTargets.Count > 0)
            items.Add(Item("squirrel-packages-old", $"Gói cài đặt cập nhật cũ trong packages ({sqPkgTargets.Count} mục)", "Ứng dụng", Level.Safe,
                "Các gói .nupkg cũ hơn 3 ngày và thư mục tạm SquirrelTemp còn sót sau khi ứng dụng tự cập nhật (luôn giữ gói mới nhất).", sqPkgTargets));

        // GoogleUpdater & EdgeUpdate: các gói cập nhật Chrome/Edge/Google đã tải về (giữ file mới <3 ngày)
        var gu = new[]
        {
            P(Local, "Google", "GoogleUpdater", "crx_cache"),
            P(ProgramFilesX86 ?? "", "Google", "GoogleUpdater", "crx_cache"),
            P(ProgramFiles, "Google", "GoogleUpdater", "crx_cache"),
            P(Local, "Google", "Update", "Download"),
            P(ProgramFilesX86 ?? "", "Microsoft", "EdgeUpdate", "Download"),
            P(ProgramFilesX86 ?? "", "Microsoft", "EdgeUpdate", "Install"),
            P(Local, "Microsoft", "EdgeUpdate", "Download"),
        }.Where(HasDir).Distinct(StringComparer.OrdinalIgnoreCase)
         .Select(p => Dir(p, minAgeHours: 24 * 3)).ToList();
        if (gu.Count > 0)
            items.Add(Item("googleupdater-crx", "Gói cập nhật cũ của Chrome / Edge / Google", "Ứng dụng", Level.Safe,
                "Kho gói cài đặt cập nhật Chrome, Edge và Google đã tải về (chỉ xoá bản cũ hơn 3 ngày). Lần cập nhật sau trình duyệt tự tải lại.", gu));

        // Claude Desktop: các bản Claude Code đi kèm
        var cc = P(Roaming, "Claude", "claude-code");
        var ccVers = SubDirs(cc).Select(x => (Dir: x, Ver: ParseVer(x.Name))).Where(x => x.Ver != null).ToList();
        ccVers.Sort((a, b) => CompareVer(b.Ver, a.Ver));
        if (ccVers.Count >= 2)
            items.Add(Item("claude-cc-old", $"Claude Code cũ trong Claude Desktop ({ccVers.Count - 1} bản)", "Ứng dụng", Level.Consider,
                $"Claude Desktop lưu nhiều bản Claude Code. Giữ bản mới nhất {ccVers[0].Dir.Name}. Nếu app cần bản cũ sẽ tự tải lại.",
                ccVers.Skip(1).Select(x => Dir(x.Dir.FullName, removeSelf: true)),
                new ProcGuard(null, "Claude Desktop", @"\AnthropicClaude\")));

        // Claude Code CLI độc lập (.local\share\claude\versions): giữ file phiên bản mới nhất
        var ccCliDir = P(Profile, ".local", "share", "claude", "versions");
        if (HasDir(ccCliDir))
        {
            try
            {
                var cliVers = new DirectoryInfo(ccCliDir).EnumerateFiles("*", new EnumerationOptions { IgnoreInaccessible = true })
                    .Where(f => !PathGlob.IsReparse(f))
                    .Select(f => (File: f, Ver: ParseVer(f.Name)))
                    .Where(x => x.Ver != null)
                    .ToList();
                cliVers.Sort((a, b) => CompareVer(b.Ver, a.Ver));
                if (cliVers.Count >= 2 && cliVers[0].File.Length > (10L << 20))
                    items.Add(Item("claude-cli-old", $"Claude Code CLI bản cũ ({cliVers.Count - 1} bản)", "Lập trình", Level.Consider,
                        $"Giữ lại bản mới nhất ({cliVers[0].File.Name}), xoá các bản cũ hơn trong .local\\share\\claude\\versions.",
                        cliVers.Skip(1).Select(x => new Target { Path = x.File.FullName, IsDir = false }),
                        new ProcGuard("claude", "Claude Code CLI")));
            }
            catch { }
        }

        // Codex: runtime cũ và bản cài dở (cũ hơn 1 ngày)
        var rt = P(Profile, ".cache", "codex-runtimes");
        var old = SubDirs(rt).Where(x =>
                (x.Name.Contains(".previous-", StringComparison.OrdinalIgnoreCase) ||
                 x.Name.StartsWith("codex-runtime-install-", StringComparison.OrdinalIgnoreCase)) &&
                x.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1))
            .Select(x => Dir(x.FullName, removeSelf: true)).ToList();
        if (old.Count > 0)
            items.Add(Item("codex-runtime-old", $"Runtime Codex bản cũ ({old.Count} thư mục)", "Lập trình", Level.Safe,
                "Codex giữ lại các runtime cũ (.previous-…) và bản cài dở sau mỗi lần cập nhật. Runtime đang dùng không bị đụng.", old));
    }

    static void AddDevCaches(List<CleanItem> items)
    {
        void Cache(string id, string name, Level level, string note, params string[] paths)
        {
            var t = paths.Where(HasDir).Select(p => Dir(p)).ToList();
            if (t.Count > 0) items.Add(Item(id, name, "Lập trình", level, note, t));
        }
        const string redl = "Kho tải tạm trên ổ C, cần thì tự tải lại từ internet.";
        bool npmMoved = false;
        try { var rc = P(Profile, ".npmrc"); npmMoved = File.Exists(rc) && !File.ReadAllText(rc).Contains(SystemDrive, StringComparison.OrdinalIgnoreCase); } catch { }
        string npmNote = npmMoved ? "Cache cũ còn nằm trên ổ C (cache mới của npm đã chuyển sang ổ D). Xoá xong sẽ không phình lại trên ổ C nữa." : redl;
        bool pipMoved = (Environment.GetEnvironmentVariable("PIP_CACHE_DIR", EnvironmentVariableTarget.User) ?? "") is { Length: > 2 } pv &&
                        !pv.StartsWith(SystemDrive, StringComparison.OrdinalIgnoreCase);
        string pipNote = pipMoved ? "Cache cũ còn nằm trên ổ C (cache mới của pip đã chuyển sang ổ D)." : redl;
        bool uvMoved = (Environment.GetEnvironmentVariable("UV_CACHE_DIR", EnvironmentVariableTarget.User) ?? "") is { Length: > 2 } uvv &&
                       !uvv.StartsWith(SystemDrive, StringComparison.OrdinalIgnoreCase);
        string uvNote = uvMoved ? "Cache cũ còn nằm trên ổ C (cache mới của uv đã chuyển sang ổ D)." : redl;

        Cache("npm", "npm cache (trên ổ C)", Level.Safe, npmNote, P(Local, "npm-cache"), P(Profile, ".npm", "_cacache"));
        Cache("pip", "pip cache (Python, trên ổ C)", Level.Safe, pipNote, P(Local, "pip", "cache"));
        Cache("uv", "uv cache (Python, trên ổ C)", Level.Safe, uvNote, P(Local, "uv", "cache"));
        Cache("yarn", "Yarn cache", Level.Safe, redl, P(Local, "Yarn", "Cache"));
        Cache("bun", "Bun cache", Level.Safe, redl, P(Profile, ".bun", "install", "cache"));
        Cache("gobuild", "Go build cache", Level.Safe, redl, P(Local, "go-build"));
        Cache("cargo", "Cargo cache (Rust)", Level.Safe, redl, P(Profile, ".cargo", "registry", "cache"));
        Cache("nugethttp", "NuGet cache tải về", Level.Safe, redl, P(Local, "NuGet", "v3-cache"), P(Local, "NuGet", "Cache"));
        Cache("electroncache", "Electron / node-gyp cache", Level.Safe, redl, P(Local, "electron", "Cache"), P(Local, "node-gyp", "Cache"));
        Cache("nugetpkgs", "Thư viện NuGet (.NET)", Level.Consider,
            "Các dự án .NET sẽ phải tải lại thư viện ở lần build sau (cần internet).", P(Profile, ".nuget", "packages"));
        Cache("gradle", "Gradle cache (Java/Android)", Level.Consider, "Dự án Java/Android build lần sau sẽ tải lại, khá lâu.", P(Profile, ".gradle", "caches"));
        Cache("maven", "Maven repository (Java)", Level.Consider, "Dự án Java build lần sau sẽ tải lại.", P(Profile, ".m2", "repository"));
        Cache("pnpm", "pnpm store", Level.Consider, "Các dự án dùng pnpm cần chạy lại pnpm install.", P(Local, "pnpm", "store"));
        Cache("playwright", "Trình duyệt test Playwright (toàn bộ)", Level.Consider,
            "Xoá toàn bộ trình duyệt test Playwright (vài trăm MB, sẽ phải tải lại khi chạy test). Nếu chỉ muốn bỏ bản cũ, dùng mục bản cũ ở nhóm Nên dọn.", P(Local, "ms-playwright"));
        Cache("puppeteer", "Trình duyệt test Puppeteer", Level.Consider, "Công cụ test web sẽ phải tải lại trình duyệt.", P(Profile, ".cache", "puppeteer"));

        // Kho model AI cục bộ (mức Cân nhắc — tải lại nặng, không tick sẵn)
        var hfHub = P(Profile, ".cache", "huggingface", "hub");
        if (HasDir(hfHub))
        {
            var models = SubDirs(hfHub)
                .Where(d => !d.Name.StartsWith('.') && !d.Name.Equals("blobs", StringComparison.OrdinalIgnoreCase))
                .Select(d =>
                {
                    var idx = d.Name.IndexOf("--", StringComparison.Ordinal);
                    if (idx <= 0) return d.Name;
                    var kind = d.Name[..idx];
                    var rest = d.Name[(idx + 2)..].Replace("--", "/");
                    return kind.Equals("models", StringComparison.OrdinalIgnoreCase) ? rest : $"{rest} ({kind})";
                }).ToList();
            var listNote = models.Count > 0
                ? $" Đang chứa {models.Count} mục: {string.Join(", ", models.Take(5))}{(models.Count > 5 ? "…" : "")}."
                : "";
            items.Add(Item("ai-huggingface", "Model AI đã tải (HuggingFace Hub)", "Lập trình", Level.Consider,
                "Kho model AI tải về từ HuggingFace (.cache\\huggingface\\hub). Xoá sẽ phải tải lại khá lâu khi dùng." + listNote,
                new[] { Dir(hfHub) }));
        }
        Cache("ai-ollama", "Model AI đã tải (Ollama)", Level.Consider,
            "Các model chạy cục bộ của Ollama (.ollama\\models). Xoá sẽ phải chạy ollama pull lại.", P(Profile, ".ollama", "models"));
        Cache("ai-lmstudio", "Model AI đã tải (LM Studio)", Level.Consider,
            "Các model chạy cục bộ của LM Studio (.lmstudio\\models). Xoá sẽ phải tải lại.", P(Profile, ".lmstudio", "models"));

        // node_modules trong các worktree của agent (superpowers)
        var wtRoot = P(Profile, ".config", "superpowers", "worktrees");
        var nm = new List<Target>();
        int wtCount = 0;
        foreach (var wt in PathGlob.Dirs(P(wtRoot, "*", "*")))
        {
            wtCount++;
            var queue = new Queue<(string, int)>();
            queue.Enqueue((wt, 0));
            while (queue.Count > 0)
            {
                var (dir, depth) = queue.Dequeue();
                foreach (var sd in SubDirs(dir))
                {
                    if (sd.Name.Equals("node_modules", StringComparison.OrdinalIgnoreCase)) nm.Add(Dir(sd.FullName, removeSelf: true));
                    else if (depth < 2 && !sd.Name.StartsWith('.')) queue.Enqueue((sd.FullName, depth + 1));
                }
            }
        }
        if (nm.Count > 0)
            items.Add(Item("wt-node-modules", $"node_modules trong worktree của agent ({nm.Count} chỗ / {wtCount} worktree)", "Lập trình",
                Level.Consider, "Thư viện tải sẵn trong các bản code phụ do agent tạo (.config\\superpowers\\worktrees). " +
                "Code và file chưa commit giữ nguyên. Muốn chạy lại bản code nào thì chạy npm install trong đó.", nm));

        // Ảnh/video quay màn hình trình duyệt tự động của agent AI (cũ hơn 7 ngày)
        var recs = PathGlob.Dirs(P(Profile, ".gemini", "*", "browser_recordings")).Select(p => Dir(p, minAgeHours: 24 * 7)).ToList();
        if (recs.Count > 0)
            items.Add(Item("agent-browser-recordings", "Ảnh/video quay trình duyệt cũ của agent AI", "Lập trình", Level.Consider,
                "Các đoạn ghi hình khi agent AI tự mở trình duyệt kiểm tra trước đây (.gemini\\*\\browser_recordings, chỉ xoá file cũ hơn 7 ngày).", recs));
    }

    static void AddWindows(List<CleanItem> items)
    {
        items.Add(Item("temp-user", "File tạm người dùng (Temp)", "Windows", Level.Safe,
            "Chỉ xoá file cũ hơn 1 ngày; file đang được dùng sẽ tự bỏ qua.", new[] { Dir(Temp, minAgeHours: 24) }));
        items.Add(Item("temp-win", "File tạm của Windows (Windows\\Temp)", "Windows", Level.Safe,
            "Chỉ xoá file cũ hơn 1 ngày; file đang được dùng sẽ tự bỏ qua.", new[] { Dir(P(WinDir, "Temp"), minAgeHours: 24) }));

        var wu = Item("winupdate", "File cập nhật Windows đã tải về", "Windows", Level.Safe,
            "Bản cập nhật đã tải (SoftwareDistribution\\Download). App sẽ tạm dừng dịch vụ Windows Update rồi bật lại. " +
            "Nếu đang có bản cập nhật chưa cài, Windows sẽ tải lại.", new[] { Dir(P(WinDir, "SoftwareDistribution", "Download")) });
        wu.Services = new[] { "wuauserv", "bits" };
        items.Add(wu);

        var doPath = P(WinDir, "ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows", "DeliveryOptimization", "Cache");
        items.Add(new CleanItem
        {
            Id = "delivery-opt", Name = "Bộ nhớ chia sẻ cập nhật (Delivery Optimization)", Group = "Windows", Level = Level.Safe,
            Source = Src, Note = "Windows giữ bản cập nhật để chia sẻ cho máy khác. Dọn bằng lệnh chính thức của Microsoft (Delete-DeliveryOptimizationCache).",
            SpecialMeasure = () => FileEngine.DirSize(doPath),
            SpecialPreview = "Chạy lệnh PowerShell: Delete-DeliveryOptimizationCache -Force -IncludePinnedFiles",
            SpecialClean = log => Shell.RunAsync("powershell.exe",
                "-NoProfile -Command \"Delete-DeliveryOptimizationCache -Force -IncludePinnedFiles\"", log),
        });

        items.Add(Item("wer", "Báo cáo lỗi Windows", "Windows", Level.Safe,
            "Báo cáo lỗi ứng dụng đã gửi/chờ gửi cho Microsoft. Không cần giữ.",
            new[] { "ReportArchive", "ReportQueue", "Temp" }.Select(n => P(ProgramData, "Microsoft", "Windows", "WER", n)).Where(HasDir).Select(p => Dir(p))));

        var dumps = new List<Target>();
        if (HasDir(P(Local, "CrashDumps"))) dumps.Add(Dir(P(Local, "CrashDumps")));
        if (HasDir(P(WinDir, "Minidump"))) dumps.Add(Dir(P(WinDir, "Minidump")));
        if (HasDir(P(WinDir, "LiveKernelReports"))) dumps.Add(Dir(P(WinDir, "LiveKernelReports"), patterns: new[] { "*.dmp" }));
        if (File.Exists(P(WinDir, "MEMORY.DMP"))) dumps.Add(new Target { Path = P(WinDir, "MEMORY.DMP"), IsDir = false });
        items.Add(Item("dumps", "File ghi lỗi khi app/Windows bị crash (dump)", "Windows", Level.Safe,
            "Chỉ dùng khi cần gửi cho kỹ thuật viên phân tích lỗi màn hình xanh/crash.", dumps));

        items.Add(Item("winlogs", "Nhật ký Windows cũ (hơn 7 ngày)", "Windows", Level.Consider,
            "Nhật ký cài đặt/cập nhật cũ. Chỉ cần khi điều tra lỗi Windows.",
            new[] { Dir(P(WinDir, "Logs"), minAgeHours: 24 * 7, patterns: new[] { "*.log", "*.etl", "*.cab", "*.txt" }, removeSubdirs: false) }));

        items.Add(Item("thumbcache", "Ảnh thu nhỏ (thumbnail) của Explorer", "Windows", Level.Consider,
            "Windows sẽ tạo lại ảnh thu nhỏ khi bạn mở thư mục ảnh/video (chậm hơn lúc đầu). File đang dùng sẽ bỏ qua.",
            new[] { Dir(P(Local, "Microsoft", "Windows", "Explorer"), patterns: new[] { "thumbcache_*.db" }, recurse: false) }));

        string drive = SystemDrive + "\\";
        items.Add(new CleanItem
        {
            Id = "recyclebin", Name = "Thùng rác ổ C", Group = "Windows", Level = Level.Consider, Source = "Windows",
            Note = "File trong Thùng rác sẽ MẤT HẲN. Mở Thùng rác xem trước nếu chưa chắc.",
            SpecialMeasure = () => Native.RecycleBinInfo(drive).size,
            SpecialPreview = "Làm trống Thùng rác của ổ C",
            SpecialClean = log => { Native.EmptyRecycleBin(drive); log("Đã làm trống Thùng rác ổ C."); return Task.CompletedTask; },
        });
    }

    static void AddInfo(List<CleanItem> items)
    {
        CleanItem Info(string id, string name, string note, bool measure, params Target[] t)
        {
            var it = Item(id, name, "Thông tin", Level.Avoid, note, t);
            it.Measure = measure;
            return it;
        }
        string sd = SystemDrive + "\\";
        foreach (var (file, note) in new[]
                 {
                     ("pagefile.sys", "Bộ nhớ ảo — Windows dùng khi thiếu RAM. Máy hay thiếu RAM thì càng phải giữ."),
                     ("hiberfil.sys", "File ngủ đông. Muốn bỏ thì tắt ngủ đông ở tab \"Windows sâu\", không xoá tay."),
                 })
        {
            try
            {
                var fi = new DirectoryInfo(sd).EnumerateFiles(file, new EnumerationOptions { AttributesToSkip = 0 }).FirstOrDefault();
                if (fi == null) continue;
                var it = Info("info:" + file, file, note, false);
                it.Size = fi.Length; it.Measured = true;
                items.Add(it);
            }
            catch { }
        }
        items.Add(Info("info:installer", "Windows\\Installer", "File để gỡ/sửa phần mềm (Office...). Xoá tay sẽ làm hỏng việc gỡ hoặc cập nhật phần mềm.",
            true, Dir(P(WinDir, "Installer"))));
        items.Add(Info("info:pkgcache", "ProgramData\\Package Cache", "Bộ cài của phần mềm đã cài (Visual C++, .NET...). Cần khi gỡ/sửa phần mềm.",
            true, Dir(P(ProgramData, "Package Cache"))));
        items.Add(Info("info:winsxs", "Windows\\WinSxS", "Kho thành phần Windows. Dọn ĐÚNG CÁCH ở tab \"Windows sâu\" (DISM), tuyệt đối không xoá tay.", false));
        if (HasDir(P(sd, "Windows.old")))
            items.Add(Info("info:windowsold", "Windows.old", "Bản Windows cũ sau khi nâng cấp lớn. Muốn xoá an toàn thì bấm \"Mở Disk Cleanup\" ở tab \"Windows sâu\".",
                true, Dir(P(sd, "Windows.old"))));
        if (HasDir(P(Roaming, "npm")))
            items.Add(Info("info:npmglobal", "AppData\\Roaming\\npm", "Các công cụ dòng lệnh đã cài (Claude Code, Codex...), không phải cache.",
                true, Dir(P(Roaming, "npm"))));
        foreach (var (name, userData, _) in Browsers)
            if (HasDir(userData))
                items.Add(Info("info:profile:" + name, $"Dữ liệu đăng nhập {name}",
                    "Mật khẩu, cookie, bookmark, lịch sử, extension. App KHÔNG BAO GIỜ đụng vào phần này.", false));
    }
}
