namespace CleanWindows.Core;

public sealed class ScanResult
{
    public List<CleanItem> Items = new();
    public List<string> Notes = new();
}

public static class Scanner
{
    public const long MinShowSize = 1L << 20; // mục Winapp2/BleachBit nhỏ hơn 1 MB thì ẩn

    static readonly HashSet<string> Vendors = new(StringComparer.OrdinalIgnoreCase) { "Microsoft", "Google", "Packages", "Programs", "Mozilla", "Adobe" };

    /// <summary>Thư mục gốc của ứng dụng chứa đường dẫn (vd Roaming\Telegram Desktop) để nhận ra app đang mở.</summary>
    static string AppRootOf(string path)
    {
        foreach (var root in new[] { Env.Local, Env.Roaming, Env.LocalLow, Env.ProgramFiles, Env.ProgramFilesX86, Env.ProgramData, Env.Profile })
        {
            if (string.IsNullOrEmpty(root) || !path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) continue;
            var segs = path.Substring(root.Length + 1).Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (segs.Length == 0 || segs[0].Equals("AppData", StringComparison.OrdinalIgnoreCase)) return null;
            int take = Vendors.Contains(segs[0]) ? 2 : 1;
            if (segs.Length < take + 1) return null; // đích chính là thư mục gốc app, bỏ qua
            return Path.Combine(root, string.Join("\\", segs.Take(take)));
        }
        return null;
    }

    public static Task<ScanResult> ScanAsync(IProgress<string> progress, CancellationToken ct) => Task.Run(() =>
    {
        var r = new ScanResult();
        progress?.Report("Đang đọc bộ luật tích hợp…");
        var items = Curated.Build();

        progress?.Report("Đang dò phần mềm trên máy theo kho luật Winapp2…");
        try
        {
            if (!File.Exists(AppPaths.Winapp2File))
            {
                r.Notes.Add("Chưa tải kho luật mở rộng Winapp2 (tuỳ chọn) — mở tab \"Công cụ & thông tin\" → Cập nhật Winapp2 nếu muốn quét thêm phần mềm bên thứ ba.");
            }
            else
            {
                var wa = Winapp2.Build(AppPaths.Winapp2File, out var det, out var hid);
                // Trình duyệt đã có luật tích hợp (nhẹ tay hơn) -> ẩn luật "... Caches" của Winapp2 để khỏi trùng
                var curatedBrowsers = items.Where(i => i.Id.StartsWith("browser:")).Select(i => i.Id.Substring(8)).ToList();
                int dupHidden = wa.RemoveAll(w => w.Name.Contains("Cache", StringComparison.OrdinalIgnoreCase) &&
                                                  curatedBrowsers.Any(b => w.Name.StartsWith(b, StringComparison.OrdinalIgnoreCase)));
                // Khử đếm trùng đường dẫn đích: nếu Winapp2 trỏ vào đúng thư mục đã được luật tích hợp quét trọn thì bỏ đích trùng đó
                var curatedDirs = items.Where(i => i.Level != Level.Avoid)
                    .SelectMany(i => i.Targets)
                    .Where(t => t.IsDir && t.Patterns == null && (t.Excludes == null || t.Excludes.Count == 0))
                    .Select(t => (Root: Safety.N(t.Path), t.Recurse))
                    .Where(x => x.Root != null)
                    .ToList();
                foreach (var w in wa)
                {
                    w.Targets.RemoveAll(wt =>
                    {
                        var wn = Safety.N(wt.Path);
                        return wn != null && curatedDirs.Any(c =>
                            wn.Equals(c.Root, StringComparison.OrdinalIgnoreCase) ||
                            (c.Recurse && wn.StartsWith(c.Root + "\\", StringComparison.OrdinalIgnoreCase)));
                    });
                }
                dupHidden += wa.RemoveAll(w => w.Targets.Count == 0);
                foreach (var w in wa)
                    foreach (var root in w.Targets.Select(t => AppRootOf(t.Path)).Where(r => r != null).Distinct(StringComparer.OrdinalIgnoreCase).Take(6))
                        w.Guards.Add(new ProcGuard(null, Path.GetFileName(root), root + "\\"));
                items.AddRange(wa);
                if (dupHidden > 0) r.Notes.Add($"Ẩn {dupHidden} luật Winapp2 bị trùng với luật tích hợp (để không đếm đôi dung lượng).");
                r.Notes.Add($"Winapp2 {Winapp2.Version}: {Winapp2.EntryCount} luật, {det} luật khớp phần mềm trên máy; " +
                            $"ẩn {hid} luật đụng tới dữ liệu cá nhân (cookie, lịch sử, mật khẩu, cài đặt…).");
            }
        }
        catch (Exception ex) { r.Notes.Add("Không đọc được Winapp2.ini: " + ex.Message); }

        if (BleachBitTool.Exe != null)
        {
            progress?.Report("Đang hỏi BleachBit…");
            try { items.AddRange(BleachBitTool.BuildItems(ct)); }
            catch (Exception ex) { r.Notes.Add("BleachBit lỗi: " + ex.Message); }
        }

        // Hàng rào an toàn: loại các đích bị cấm ngay từ lúc quét
        foreach (var it in items.Where(i => i.Level != Level.Avoid))
        {
            var keep = new List<Target>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in it.Targets)
            {
                if (t.IsDir && t.RemoveSelf && Safety.ParentIsContainer(t.Path)) t.RemoveSelf = false;
                if (!seen.Add(t.Describe())) continue;
                if (Safety.CanDelete(t.Path, t.IsDir, t.RemoveSelf, out _)) keep.Add(t);
                else it.BlockedTargets++;
            }
            it.Targets = keep;
        }
        items = items.Where(i => i.Level == Level.Avoid || i.Targets.Count > 0 || i.SpecialMeasure != null || i.SpecialClean != null).ToList();

        int done = 0, total = items.Count;
        Parallel.ForEach(items, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, it =>
        {
            try
            {
                if (it.SpecialMeasure != null) it.Size = it.SpecialMeasure();
                else if (it.Measure && it.Targets.Count > 0)
                {
                    foreach (var t in it.Targets) FileEngine.Measure(t, ct);
                    it.Size = it.Targets.Sum(t => t.Size);
                    it.Files = it.Targets.Sum(t => t.Files);
                }
                it.Measured = it.Measured || it.Measure || it.SpecialMeasure != null;
            }
            catch (OperationCanceledException) { throw; }
            catch { }
            var n = Interlocked.Increment(ref done);
            if (n % 5 == 0 || n == total) progress?.Report($"Đang đo dung lượng… {n}/{total} mục");
        });

        progress?.Report("Đang kiểm tra app nào đang mở…");
        var snap = ProcSnapshot.Take();
        foreach (var it in items)
        {
            var g = it.Guards.FirstOrDefault(snap.IsRunning);
            if (g != null) it.BlockReason = $"{g.Display} đang mở — đóng hẳn app rồi bấm Quét lại.";
        }

        int hiddenSmall = items.Count(i => (i.Source is "Winapp2" or "BleachBit") && i.Size < MinShowSize);
        items = items.Where(i => i.Level == Level.Avoid
                                 ? (i.Measured ? i.Size > 0 : true)
                                 : (i.Source is "Winapp2" or "BleachBit") ? i.Size >= MinShowSize : i.Size > 0).ToList();
        if (hiddenSmall > 0) r.Notes.Add($"Ẩn {hiddenSmall} mục Winapp2/BleachBit nhỏ hơn 1 MB.");

        foreach (var it in items)
            if (it.Level == Level.Safe && it.CanCheck) it.IsChecked = true;

        r.Items = items.OrderBy(i => i.LevelOrder).ThenBy(i => i.Group).ThenByDescending(i => i.Size).ToList();
        progress?.Report("Quét xong.");
        return r;
    }, ct);
}

public static class Cleaner
{
    public static long DriveFree() => new DriveInfo(Env.SystemDrive).AvailableFreeSpace;

    public static async Task<(long before, long after, DeleteStats stats)> CleanAsync(
        IReadOnlyList<CleanItem> items, Action<string> log, CancellationToken ct)
    {
        var file = AppLog.Start("don-dep");
        void L(string s) { log?.Invoke(s); AppLog.Write(file, s); }
        long before = DriveFree();
        L($"Ổ {Env.SystemDrive} trống trước khi dọn: {Fmt.Size(before)}");
        var total = new DeleteStats();
        var snap = ProcSnapshot.Take();

        foreach (var it in items)
        {
            ct.ThrowIfCancellationRequested();
            var g = it.Guards.FirstOrDefault(snap.IsRunning);
            if (g != null) { L($"⏭ Bỏ qua {it.Name}: {g.Display} đang mở."); continue; }
            L($"▶ {it.Name} (ước tính {it.SizeText})");
            try
            {
                if (it.SpecialClean != null) { await it.SpecialClean(L); continue; }

                var stopped = new List<string>();
                foreach (var s in it.Services ?? Array.Empty<string>())
                {
                    var code = await Shell.RunAsync("powershell.exe",
                        $"-NoProfile -Command \"if((Get-Service '{s}').Status -eq 'Running'){{Stop-Service '{s}' -Force; exit 0}} else {{exit 3}}\"", L, ct);
                    if (code == 0) { stopped.Add(s); L($"  Đã tạm dừng dịch vụ {s}"); }
                }
                try
                {
                    var st = new DeleteStats();
                    foreach (var t in it.Targets)
                    {
                        var one = await Task.Run(() => FileEngine.Delete(t, ct), ct);
                        st.Add(one);
                        AppLog.Write(file, $"    {t.Describe()} → xoá {one.Files} file ({Fmt.Size(one.Bytes)}), bỏ qua {one.Skipped}, chặn {one.Blocked}");
                    }
                    total.Add(st);
                    L($"  Đã xoá {st.Files:N0} file ({Fmt.Size(st.Bytes)})" +
                      (st.Skipped > 0 ? $", bỏ qua {st.Skipped:N0} file đang dùng/không có quyền" : "") +
                      (st.Blocked > 0 ? $", hàng rào an toàn chặn {st.Blocked:N0}" : ""));
                }
                finally
                {
                    foreach (var s in Enumerable.Reverse(stopped))
                        if (await Shell.ServiceAsync("start", s, L)) L($"  Đã bật lại dịch vụ {s}");
                        else L($"  ⚠ Chưa bật lại được dịch vụ {s} — khởi động lại máy sẽ tự bật.");
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { L($"  ⚠ Lỗi: {ex.Message}"); }
        }

        long after = DriveFree();
        L($"Ổ {Env.SystemDrive} trống sau khi dọn: {Fmt.Size(after)} (tăng {Fmt.Size(Math.Max(0, after - before))})");
        L($"Nhật ký: {file}");
        return (before, after, total);
    }
}
