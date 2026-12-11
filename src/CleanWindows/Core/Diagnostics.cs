using System.Text;

namespace CleanWindows.Core;

/// <summary>Các lệnh kiểm tra chạy không giao diện (--report, --selftest, --tree, --dups).</summary>
public static class Diagnostics
{
    public static async Task<string> ReportAsync()
    {
        var sb = new StringBuilder();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = await Scanner.ScanAsync(null, CancellationToken.None);
        sb.AppendLine($"Quét xong sau {sw.Elapsed.TotalSeconds:0.0}s, {r.Items.Count} mục. Ổ C trống {Fmt.Size(Cleaner.DriveFree())}");
        foreach (var n in r.Notes) sb.AppendLine("NOTE: " + n);
        foreach (var lv in r.Items.GroupBy(i => i.Level))
        {
            sb.AppendLine($"\n##### {lv.Key}  (tổng {Fmt.Size(lv.Sum(i => i.Size))}, tick sẵn {Fmt.Size(lv.Where(i => i.IsChecked).Sum(i => i.Size))})");
            foreach (var it in lv)
            {
                sb.AppendLine($"[{(it.IsChecked ? "x" : " ")}] {it.SizeText,10} | {it.Group} | {it.Name} | {it.Source} | đích {it.Targets.Count}" +
                              (it.BlockedTargets > 0 ? $" | chặn {it.BlockedTargets}" : "") +
                              (it.BlockReason != null ? $" | KHOÁ: {it.BlockReason}" : ""));
                foreach (var t in it.Targets.OrderByDescending(t => t.Size).Take(3))
                    sb.AppendLine($"        {Fmt.Size(t.Size),10}  {t.Describe()}");
            }
        }
        return sb.ToString();
    }

    public static async Task<string> TreeAsync(string root)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = await DiskTree.ScanAsync(root, null, CancellationToken.None);
        var sb = new StringBuilder($"{r.Method} — {sw.Elapsed.TotalSeconds:0.0}s — {r.Root.FullPath} {r.Root.SizeText}\n");
        foreach (var c in r.Root.Children.Take(15))
        {
            sb.AppendLine($"  {c.SizeText,10} {c.PercentText,6}  {c.Name}");
            foreach (var g in c.Children.Take(3)) sb.AppendLine($"      {g.SizeText,10}  {g.Name}");
        }
        sb.AppendLine("Top file:");
        foreach (var f in r.TopFiles.Take(10)) sb.AppendLine($"  {f.SizeText,10}  {f.ModifiedText}  {f.Path}");
        sb.AppendLine($"Rác dự án ({r.ProjectJunks.Count} mục, {r.ProjectJunks.Count(j => j.IsStale)} cũ >{ProjectJunkFinder.StaleDays} ngày):");
        foreach (var j in r.ProjectJunks.Take(20))
            sb.AppendLine($"  {j.SizeText,10} | {j.StatusText,-20} | {j.Kind,-14} | {j.Path}");
        return sb.ToString();
    }

    public static async Task<string> HealthAsync()
    {
        var sb = new StringBuilder();
        var vols = DiskHealth.GetVolumes();
        sb.AppendLine($"Phân vùng cố định ({vols.Count}):");
        foreach (var v in vols) sb.AppendLine($"  {v.SummaryText} (đã dùng {v.UsedPercent:0.0}%)");
        var disks = await DiskHealth.GetPhysicalDisksAsync();
        sb.AppendLine($"Ổ cứng vật lý ({disks.Count}):");
        foreach (var d in disks)
        {
            sb.AppendLine($"  {d.Name} | {d.SpecLine} | {d.BadgeText}");
            sb.AppendLine($"    {d.MetricsLine}");
        }
        return sb.ToString();
    }

    public static async Task<string> DupsAsync(string root)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var g = await DupFinder.FindAsync(new[] { root }, 1 << 20, null, CancellationToken.None);
        var sb = new StringBuilder($"{g.Count} nhóm trùng, lãng phí {Fmt.Size(g.Sum(x => x.Wasted))}, {sw.Elapsed.TotalSeconds:0.0}s\n");
        foreach (var x in g.Take(10))
        {
            sb.AppendLine(x.Header);
            foreach (var f in x.Files) sb.AppendLine("   " + f.ModifiedText + "  " + f.Path);
        }
        return sb.ToString();
    }

    /// <summary>Tự kiểm tra bộ máy xoá + hàng rào an toàn trong thư mục thử (AppData\Local\CleanWindows_selftest và %TEMP%\cw_selftest_age).</summary>
    public static string SelfTest()
    {
        var sb = new StringBuilder();
        int fail = 0;
        void Check(string name, bool ok) { sb.AppendLine((ok ? "PASS  " : "FAIL  ") + name); if (!ok) fail++; }
        void Old(string f) { File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-3)); File.SetCreationTimeUtc(f, DateTime.UtcNow.AddDays(-3)); }

        // 0. Trong Temp: file mới luôn được giữ dù luật không đặt giới hạn tuổi
        var tbox = Path.Combine(Env.Temp, "cw_selftest_age");
        Directory.CreateDirectory(tbox);
        File.WriteAllText(Path.Combine(tbox, "new.txt"), "n");
        File.WriteAllText(Path.Combine(tbox, "old.txt"), "o");
        Old(Path.Combine(tbox, "old.txt"));
        File.WriteAllText(Path.Combine(tbox, "unzipped.txt"), "u");
        File.SetLastWriteTimeUtc(Path.Combine(tbox, "unzipped.txt"), DateTime.UtcNow.AddDays(-30)); // giải nén: ngày sửa cũ, ngày tạo mới
        FileEngine.Delete(new Target { Path = tbox }, default);
        Check("Temp: giữ file mới + file vừa giải nén, xoá file cũ",
            File.Exists(Path.Combine(tbox, "new.txt")) && File.Exists(Path.Combine(tbox, "unzipped.txt")) && !File.Exists(Path.Combine(tbox, "old.txt")));
        try { Directory.Delete(tbox, true); } catch { }

        var box = Path.Combine(Env.Local, "CleanWindows_selftest");
        if (Directory.Exists(box)) Directory.Delete(box, true);
        Directory.CreateDirectory(box);

        // 1. Junction không bị đi xuyên
        var outside = Path.Combine(box, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "sentinel.txt"), "keep");
        var cache = Path.Combine(box, "cache");
        Directory.CreateDirectory(Path.Combine(cache, "sub"));
        File.WriteAllText(Path.Combine(cache, "a.txt"), new string('x', 1000));
        File.WriteAllText(Path.Combine(cache, "sub", "b.txt"), "b");
        var ro = Path.Combine(cache, "ro.txt");
        File.WriteAllText(ro, "r");
        File.SetAttributes(ro, FileAttributes.ReadOnly);
        var link = Path.Combine(cache, "link");
        var mk = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{outside}\"")
            { CreateNoWindow = true, UseShellExecute = false });
        mk.WaitForExit();
        Check("tạo được junction để thử", Directory.Exists(link) && PathGlob.IsReparseDir(link));
        var t1 = new Target { Path = cache, RemoveSelf = true };
        FileEngine.Measure(t1, default);
        Check($"đo không tính file bên kia junction (đo được {t1.Files} file)", t1.Files == 3);
        var st = FileEngine.Delete(t1, default);
        Check("file sentinel bên kia junction CÒN NGUYÊN", File.Exists(Path.Combine(outside, "sentinel.txt")));
        Check("thư mục cache đã bị xoá hết (kể cả file chỉ-đọc)", !Directory.Exists(cache));

        // 2. Mẫu tên + tuổi file
        var p2 = Path.Combine(box, "logs");
        Directory.CreateDirectory(p2);
        File.WriteAllText(Path.Combine(p2, "old.log"), "o");
        Old(Path.Combine(p2, "old.log"));
        File.WriteAllText(Path.Combine(p2, "new.log"), "n");
        File.WriteAllText(Path.Combine(p2, "keep.txt"), "k");
        Old(Path.Combine(p2, "keep.txt"));
        FileEngine.Delete(new Target { Path = p2, Patterns = new[] { "*.log" }, MinAgeHours = 24 }, default);
        Check("chỉ xoá *.log cũ hơn 24h", !File.Exists(Path.Combine(p2, "old.log")) && File.Exists(Path.Combine(p2, "new.log")) && File.Exists(Path.Combine(p2, "keep.txt")));

        // 3. Loại trừ
        var p3 = Path.Combine(box, "ex");
        Directory.CreateDirectory(p3);
        File.WriteAllText(Path.Combine(p3, "a.log"), "a");
        File.WriteAllText(Path.Combine(p3, "b.log"), "b");
        FileEngine.Delete(new Target { Path = p3, Excludes = new() { new ExcludeRule { Dir = p3, Patterns = new[] { "b.log" } } } }, default);
        Check("ExcludeKey giữ lại b.log", !File.Exists(Path.Combine(p3, "a.log")) && File.Exists(Path.Combine(p3, "b.log")));

        // 4. File quan trọng của trình duyệt nằm lẫn trong cache vẫn được giữ
        var c4 = Path.Combine(box, "User Data", "Default", "Cache");
        Directory.CreateDirectory(c4);
        File.WriteAllText(Path.Combine(c4, "data_1"), "d");
        Directory.CreateDirectory(Path.Combine(box, "User Data", "Default", "Cache", "Network"));
        File.WriteAllText(Path.Combine(box, "User Data", "Default", "Cache", "Network", "Cookies"), "c");
        FileEngine.Delete(new Target { Path = c4, RemoveSelf = true }, default);
        Check("cookie lẫn trong cache vẫn còn, file cache bị xoá",
            File.Exists(Path.Combine(c4, "Network", "Cookies")) && !File.Exists(Path.Combine(c4, "data_1")));

        // 5. Hàng rào an toàn
        string P(params string[] x) => Path.Combine(x);
        Check("cấm: Documents", !Safety.CanDelete(P(Env.Documents, "x.txt"), false, false, out _));
        Check("cấm: Downloads", !Safety.CanDelete(P(Env.Downloads, "a"), true, true, out _));
        Check("cấm: nội dung AppData\\Local", !Safety.CanDelete(Env.Local, true, false, out _));
        Check("cấm: nội dung thư mục người dùng", !Safety.CanDelete(Env.Profile, true, false, out _));
        Check("cấm: System32", !Safety.CanDelete(P(Env.WinDir, "System32", "x.dll"), false, false, out _));
        Check("cấm: Login Data trình duyệt", !Safety.CanDelete(P(Env.Local, "Thorium", "User Data", "Default", "Login Data"), false, false, out _));
        Check("cấm: .git", !Safety.CanDelete(P(Env.Local, "proj", ".git", "x"), false, false, out _));
        Check("cấm: .ssh", !Safety.CanDelete(P(Env.Profile, ".ssh", "id_rsa"), false, false, out _));
        Check("cấm: xoá cả thư mục Temp", !Safety.CanDelete(Env.Temp, true, true, out _));
        Check("cấm: xoá nguyên thư mục app trong Local", !Safety.CanDelete(P(Env.Local, "npm-cache"), true, true, out _));
        Check("cấm: Program Files\\WindowsApps", !Safety.CanDelete(P(Env.ProgramFiles, "WindowsApps", "x"), true, false, out _));
        Check("cấm: thư mục của chính app", !Safety.CanDelete(P(AppPaths.Root, "rules"), true, false, out _));
        Check("cho phép: nội dung Temp", Safety.CanDelete(Env.Temp, true, false, out _));
        Check("cho phép: Windows\\Temp", Safety.CanDelete(P(Env.WinDir, "Temp"), true, false, out _));
        Check("cho phép: SoftwareDistribution\\Download", Safety.CanDelete(P(Env.WinDir, "SoftwareDistribution", "Download"), true, false, out _));
        Check("cho phép: cache Thorium", Safety.CanDelete(P(Env.Local, "Thorium", "User Data", "Default", "Cache"), true, true, out _));
        Check("cho phép: nội dung npm-cache", Safety.CanDelete(P(Env.Local, "npm-cache"), true, false, out _));
        Check("cấm Thùng rác: C:\\Windows", !Safety.CanRecycle(Env.WinDir, out _));
        Check("cấm Thùng rác: thư mục Documents gốc", !Safety.CanRecycle(Env.Documents, out _));
        Check("cho phép Thùng rác: file trong Downloads", Safety.CanRecycle(P(Env.Downloads, "setup.exe"), out _));
        Check("cấm: bản nháp Word chưa lưu", !Safety.CanDelete(P(Env.Roaming, "Microsoft", "Word", "x.asd"), false, false, out _));
        Check("cấm: Office UnsavedFiles", !Safety.CanDelete(P(Env.Local, "Microsoft", "Office", "UnsavedFiles"), true, false, out _));
        Check("cấm: lịch sử lệnh PowerShell", !Safety.CanDelete(P(Env.Roaming, "Microsoft", "Windows", "PowerShell", "PSReadLine"), true, false, out _));
        Check("cấm: jump list / Recent", !Safety.CanDelete(P(Env.Roaming, "Microsoft", "Windows", "Recent", "AutomaticDestinations"), true, false, out _));
        Check("cấm: cookie WinINet", !Safety.CanDelete(P(Env.Local, "Microsoft", "Windows", "INetCookies"), true, false, out _));
        var wl = P(Env.Local, "Microsoft", "Olk", "EBWebView", "Default", "Login Data");
        Check("cấm: Login Data trong WebView2 (Outlook)", !Safety.CanDelete(wl, false, false, out _) || !File.Exists(P(Env.Local, "Microsoft", "Olk", "EBWebView", "Default", "Preferences")));
        Check("BleachBit có chữ ký số hợp lệ", BleachBitTool.Exe != null || !File.Exists(P(Env.Local, "BleachBit", "bleachbit_console.exe")));
        Check("WizTree có chữ ký số hợp lệ", WizTreeTool.Exe != null || !File.Exists(P(Env.ProgramFiles, "WizTree", "WizTree64.exe")));
        var fake = P(box, "fake_signed.exe");
        File.WriteAllBytes(fake, new byte[] { 0x4D, 0x5A, 0, 0 });
        Check("file giả không chữ ký bị từ chối", !Signature.IsValid(fake, "Andrew Ziem"));

        // 6. Quy trình Dọn trọn vẹn (Cleaner) trên thư mục thử
        var p6 = Path.Combine(box, "cleaner");
        Directory.CreateDirectory(Path.Combine(p6, "x"));
        File.WriteAllText(Path.Combine(p6, "x", "f.bin"), new string('z', 5000));
        var item = new CleanItem { Name = "thử", Level = Level.Safe, Source = "test" };
        item.Targets.Add(new Target { Path = p6 });
        var lines = new List<string>();
        var res = Task.Run(() => Cleaner.CleanAsync(new[] { item }, l => { lock (lines) lines.Add(l); }, default)).GetAwaiter().GetResult();
        Check($"Cleaner xoá đúng 1 file 5000 byte (xoá {res.stats.Files} file, {res.stats.Bytes} byte)",
            res.stats.Files == 1 && res.stats.Bytes == 5000 && !File.Exists(Path.Combine(p6, "x", "f.bin")) && Directory.Exists(p6));
        var logLine = lines.FirstOrDefault(l => l.StartsWith("Nhật ký: "));
        Check("Cleaner ghi nhật ký ra file", logLine != null && File.Exists(logLine.Substring(9)));
        if (logLine != null) try { File.Delete(logLine.Substring(9)); } catch { } // nhật ký của bài thử, không giữ

        // 7. Winapp2 bỏ qua cờ CHECKSUM + AppLog tách riêng từng phiên
        var iniChk = Path.Combine(box, "chk.ini");
        var chkTarget = Path.Combine(box, "chkdir");
        Directory.CreateDirectory(chkTarget);
        File.WriteAllText(Path.Combine(chkTarget, "x.dat"), "123");
        File.WriteAllText(iniChk, $"[Test Checksum *]\nFileKey1={chkTarget}|*.dat|CHECKSUM\n");
        var builtChk = Winapp2.Build(iniChk, out _, out _);
        Check("Winapp2 bỏ qua FileKey có cờ CHECKSUM", builtChk.Count == 0);

        var lf1 = AppLog.Start("selftest-a");
        var lf2 = AppLog.Start("selftest-b");
        AppLog.Write(lf1, "dong-a");
        AppLog.Write(lf2, "dong-b");
        bool logIsolated = File.ReadAllText(lf1).Contains("dong-a") && !File.ReadAllText(lf1).Contains("dong-b") &&
                           File.ReadAllText(lf2).Contains("dong-b");
        Check("AppLog tách biệt khi 2 tác vụ chạy đồng thời", logIsolated);
        try { File.Delete(lf1); File.Delete(lf2); } catch { }

        // 8. Luật bản cũ (version compare, trình duyệt/CapCut bản cũ, Playwright revision cũ)
        Check("ParseVer so sánh đúng 1.10.0 > 1.9.9 và 4 cụm số",
            Curated.CompareVer(Curated.ParseVer("app-1.10.0"), Curated.ParseVer("app-1.9.9")) > 0 &&
            Curated.CompareVer(Curated.ParseVer("158.0.8127.109"), Curated.ParseVer("158.0.8127.99")) > 0);
        var verBox = Path.Combine(box, "appvers");
        Directory.CreateDirectory(Path.Combine(verBox, "1.0.0.1"));
        Directory.CreateDirectory(Path.Combine(verBox, "2.0.0.1"));
        File.WriteAllBytes(Path.Combine(verBox, "2.0.0.1", "core.dll"), new byte[1024]);
        File.WriteAllText(Path.Combine(verBox, "old_chrome.exe"), "x");
        var vFound = Curated.FindVersionedOld(verBox, d => d.EnumerateFiles("*.dll").Any(), "old_chrome.exe");
        Check("FindVersionedOld giữ bản mới nhất 2.0.0.1, chọn bản cũ 1.0.0.1 + old_chrome.exe",
            vFound.Count == 2 && vFound.Any(x => x.OldName == "1.0.0.1") && vFound.Any(x => x.OldName == "old_chrome.exe"));
        var vIncomplete = Curated.FindVersionedOld(verBox, d => d.EnumerateFiles("*.dll").Any(f => f.Length > 10_000));
        Check("FindVersionedOld không xoá bản cũ khi bản mới chưa hoàn chỉnh", vIncomplete.Count == 0);

        var pwBox = Path.Combine(box, "pw");
        Directory.CreateDirectory(Path.Combine(pwBox, "chromium-1091"));
        Directory.CreateDirectory(Path.Combine(pwBox, "chromium-1140"));
        Directory.CreateDirectory(Path.Combine(pwBox, "firefox-1466"));
        var pwFound = Curated.FindPlaywrightOld(pwBox);
        Check("FindPlaywrightOld giữ bản mới nhất mỗi loại trình duyệt",
            pwFound.Count == 1 && pwFound[0].OldName == "chromium-1091" && pwFound[0].KeptName == "chromium-1140");

        // 9. Cảnh báo ngữ cảnh xoá tay & sức chứa Thùng rác
        var gitProj = Path.Combine(box, "myrepo");
        Directory.CreateDirectory(Path.Combine(gitProj, ".git"));
        Check("ManualDeleteWarning nhận diện kho .git", (Safety.ManualDeleteWarning(gitProj) ?? "").Contains(".git"));
        Check("ManualDeleteWarning nhận diện OneDrive", (Safety.ManualDeleteWarning(Path.Combine(Env.Profile, "OneDrive", "doc.docx")) ?? "").Contains("đám mây"));
        Check("ManualDeleteWarning nhận diện dữ liệu cá nhân", (Safety.ManualDeleteWarning(Path.Combine(Env.Documents, "report.pdf")) ?? "").Contains("cá nhân"));
        Check("ManualDeleteWarning nhận diện AppData", (Safety.ManualDeleteWarning(Path.Combine(Env.Roaming, "SomeApp", "cfg")) ?? "").Contains("AppData"));
        Check("RecycleBinMaxBytes đọc không lỗi", Native.RecycleBinMaxBytes(Env.SystemDrive + "\\") >= -1);

        // 10. Cập nhật cây tức thì (RemoveDirectory / RemoveFile) & phát hiện rác dự án cũ
        var projBox = Path.Combine(box, "projects");
        var oldProj = Path.Combine(projBox, "old-web");
        var newProj = Path.Combine(projBox, "new-web");
        var looseProj = Path.Combine(projBox, "no-git");
        Directory.CreateDirectory(Path.Combine(oldProj, ".git"));
        Directory.CreateDirectory(Path.Combine(oldProj, "node_modules"));
        Directory.CreateDirectory(Path.Combine(oldProj, ".venv"));
        File.WriteAllText(Path.Combine(oldProj, "package.json"), "{}");
        File.WriteAllText(Path.Combine(oldProj, ".git", "HEAD"), "ref: refs/heads/main");
        File.WriteAllText(Path.Combine(oldProj, ".venv", "pyvenv.cfg"), "home = C:\\Python");
        File.SetLastWriteTimeUtc(Path.Combine(oldProj, "package.json"), DateTime.UtcNow.AddDays(-60));
        File.SetLastWriteTimeUtc(Path.Combine(oldProj, ".git", "HEAD"), DateTime.UtcNow.AddDays(-60));
        Directory.SetLastWriteTimeUtc(Path.Combine(oldProj, ".git"), DateTime.UtcNow.AddDays(-60));
        Directory.CreateDirectory(Path.Combine(newProj, ".git"));
        Directory.CreateDirectory(Path.Combine(newProj, "node_modules"));
        File.WriteAllText(Path.Combine(newProj, "package.json"), "{}");
        Directory.CreateDirectory(Path.Combine(looseProj, "node_modules"));
        File.WriteAllText(Path.Combine(looseProj, "package.json"), "{}");

        var rootNode = new DirNode { Name = "projects", FullPath = projBox, Size = 1000, FileCount = 10 };
        var oldNode = new DirNode { Name = "old-web", FullPath = oldProj, Parent = rootNode, Size = 600, FileCount = 6 };
        var oldNm = new DirNode { Name = "node_modules", FullPath = Path.Combine(oldProj, "node_modules"), Parent = oldNode, Size = 400, FileCount = 4 };
        var oldVenv = new DirNode { Name = ".venv", FullPath = Path.Combine(oldProj, ".venv"), Parent = oldNode, Size = 200, FileCount = 2 };
        oldNode.Children.Add(oldNm); oldNode.Children.Add(oldVenv);
        var newNode = new DirNode { Name = "new-web", FullPath = newProj, Parent = rootNode, Size = 300, FileCount = 3 };
        var newNm = new DirNode { Name = "node_modules", FullPath = Path.Combine(newProj, "node_modules"), Parent = newNode, Size = 300, FileCount = 3 };
        newNode.Children.Add(newNm);
        var looseNode = new DirNode { Name = "no-git", FullPath = looseProj, Parent = rootNode, Size = 100, FileCount = 1 };
        var looseNm = new DirNode { Name = "node_modules", FullPath = Path.Combine(looseProj, "node_modules"), Parent = looseNode, Size = 100, FileCount = 1 };
        looseNode.Children.Add(looseNm);
        rootNode.Children.Add(oldNode); rootNode.Children.Add(newNode); rootNode.Children.Add(looseNode);
        rootNode.RecalcChildrenPercents();

        var junks = ProjectJunkFinder.Find(rootNode, minSize: 0);
        Check("ProjectJunkFinder bỏ qua node_modules ngoài repo .git", !junks.Any(j => j.Path.StartsWith(looseProj, StringComparison.OrdinalIgnoreCase)));
        Check("ProjectJunkFinder phân biệt dự án cũ (>30 ngày) và mới làm",
            junks.Any(j => j.Path.Equals(oldNm.FullPath, StringComparison.OrdinalIgnoreCase) && j.IsStale) &&
            junks.Any(j => j.Path.Equals(oldVenv.FullPath, StringComparison.OrdinalIgnoreCase) && j.IsStale) &&
            junks.Any(j => j.Path.Equals(newNm.FullPath, StringComparison.OrdinalIgnoreCase) && !j.IsStale));

        var scanRes = new DiskScanResult { Root = rootNode, ProjectJunks = junks };
        bool removed = scanRes.RemoveDirectory(oldNm.FullPath);
        Check("DiskScanResult.RemoveDirectory trừ dung lượng ngược lên cha và cập nhật %",
            removed && oldNode.Size == 200 && rootNode.Size == 600 && !oldNode.Children.Contains(oldNm) && Math.Abs(newNode.Percent - 50.0) < 0.2);

        // 11. DupFinder: bỏ qua .git & file tải dở, mẫu 3 điểm phân biệt file khác ở giữa, Tự chọn thông minh & VerifyStillIdentical
        var dupBox = Path.Combine(box, "dups");
        var organized = Path.Combine(dupBox, "Archive");
        var repoDup = Path.Combine(dupBox, "RepoWithGit");
        Directory.CreateDirectory(organized);
        Directory.CreateDirectory(Path.Combine(repoDup, ".git"));
        var payload = new byte[300_000];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)((i * 31 + 7) & 0xFF);
        var midDiff = (byte[])payload.Clone();
        midDiff[payload.Length / 2] ^= 0xFF; // chỉ khác đúng 1 byte ở giữa

        var keepFile = Path.Combine(organized, "doc.bin");
        var copyFile = Path.Combine(organized, "doc (1).bin");
        var diffFile = Path.Combine(organized, "doc - Copy.bin");
        var partialDl = Path.Combine(organized, "doc.crdownload");
        var gitFile1 = Path.Combine(repoDup, "a.bin");
        var gitFile2 = Path.Combine(repoDup, "b.bin");
        File.WriteAllBytes(keepFile, payload);
        File.WriteAllBytes(copyFile, payload);
        File.WriteAllBytes(diffFile, midDiff);
        File.WriteAllBytes(partialDl, payload);
        File.WriteAllBytes(gitFile1, payload);
        File.WriteAllBytes(gitFile2, payload);

        var dupGroups = Task.Run(() => DupFinder.FindAsync(new[] { dupBox }, 100_000, null, default)).GetAwaiter().GetResult();
        Check("DupFinder bỏ qua .git, .crdownload và phân biệt file khác 1 byte ở giữa",
            dupGroups.Count == 1 && dupGroups[0].Files.Count == 2);
        DupFinder.SelectSmart(dupGroups);
        Check("DupFinder.SelectSmart giữ doc.bin và chọn xoá doc (1).bin",
            dupGroups.Count == 1 &&
            dupGroups[0].Files.Any(f => f.Path.Equals(keepFile, StringComparison.OrdinalIgnoreCase) && !f.IsChecked) &&
            dupGroups[0].Files.Any(f => f.Path.Equals(copyFile, StringComparison.OrdinalIgnoreCase) && f.IsChecked));
        Check("VerifyStillIdentical xác nhận 2 file giống hệt", DupFinder.VerifyStillIdentical(copyFile, keepFile));
        File.WriteAllBytes(copyFile, midDiff);
        Check("VerifyStillIdentical chặn xoá khi file vừa thay đổi nội dung", !DupFinder.VerifyStillIdentical(copyFile, keepFile));

        // 12. DiskHealth: đọc ổ đĩa & phân tích JSON SMART
        Check("DiskHealth.GetVolumes tìm thấy ổ hệ thống", DiskHealth.GetVolumes().Any(v => v.Root.StartsWith(Env.SystemDrive, StringComparison.OrdinalIgnoreCase)));
        var parsedDisks = DiskHealth.ParseSmartJson(
            "[{\"name\":\"NVMe A\",\"media\":\"SSD\",\"bus\":\"NVMe\",\"size\":512000000000,\"health\":\"Healthy\",\"temp\":38,\"wear\":2}," +
            "{\"name\":\"NVMe B\",\"media\":\"SSD\",\"bus\":\"NVMe\",\"size\":512000000000,\"health\":\"Healthy\",\"temp\":75,\"wear\":92,\"read_err\":4}]");
        Check("DiskHealth.ParseSmartJson phân loại đúng Tốt (98%) và Nên thay ổ (8%, nóng 75°C)",
            parsedDisks.Count == 2 &&
            parsedDisks[0].Verdict().Level == HealthLevel.Ok && parsedDisks[0].HealthPercent == 98 &&
            parsedDisks[1].Verdict().Level == HealthLevel.Bad && parsedDisks[1].HealthPercent == 8 && parsedDisks[1].Verdict().Issues.Count >= 3);

        try { Directory.Delete(box, true); } catch { }
        sb.Insert(0, fail == 0 ? "TẤT CẢ ĐẠT\n" : $"CÓ {fail} LỖI\n");
        return sb.ToString();
    }
}
