using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using CleanWindows.Core;
using Microsoft.Win32;

namespace CleanWindows;

public partial class MainWindow : Window
{
    List<CleanItem> _items = new();
    CancellationTokenSource _cts;

    public MainWindow()
    {
        InitializeComponent();
        // Vừa với màn hình laptop (vd 1280x720 khi phóng to 150%)
        var wa = SystemParameters.WorkArea;
        Width = Math.Min(1280, wa.Width * 0.96);
        Height = Math.Min(860, wa.Height * 0.96);
        MinWidth = Math.Min(MinWidth, wa.Width);
        MinHeight = Math.Min(MinHeight, wa.Height);
        Loaded += (_, _) =>
        {
            RefreshDrive();
            _ = RefreshDiskHealthAsync();
            RefreshWinInfo();
            RefreshTools();
            foreach (var d in new[] { Env.Downloads, Environment.GetFolderPath(Environment.SpecialFolder.Desktop), Env.Documents,
                         Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), Environment.GetFolderPath(Environment.SpecialFolder.MyVideos) })
                if (Directory.Exists(d) && !DupRoots.Items.Contains(d)) DupRoots.Items.Add(d);
        };
    }

    // ===================== CHUNG =====================
    bool _healthBusy;

    void RefreshDrive()
    {
        try
        {
            var vols = DiskHealth.GetVolumes();
            TopVolumes.ItemsSource = vols.Take(3).ToList();
            HealthVolumesList.ItemsSource = vols;
            BigQuickDrives.ItemsSource = vols;
        }
        catch { }
    }

    async Task RefreshDiskHealthAsync()
    {
        if (_healthBusy) return;
        _healthBusy = true;
        try
        {
            var disks = await DiskHealth.GetPhysicalDisksAsync();
            HealthDisksList.ItemsSource = disks;
            if (disks.Count > 0)
            {
                DiskHealthTopText.Text = string.Join("   |   ", disks.Select(d => d.ShortBadge));
                DiskHealthTopText.Foreground = disks.Any(d => d.Verdict().Level == HealthLevel.Bad)
                    ? new SolidColorBrush(Color.FromRgb(0xC6, 0x28, 0x28))
                    : disks.Any(d => d.Verdict().Level == HealthLevel.Warn)
                        ? new SolidColorBrush(Color.FromRgb(0xD9, 0x8E, 0x04))
                        : Brushes.SeaGreen;
                HealthStatusText.Text = $"Phát hiện {disks.Count} ổ cứng vật lý (đọc trực tiếp từ Windows Storage).";
            }
            else
            {
                DiskHealthTopText.Text = "Không đọc được thông số SMART của ổ cứng.";
                DiskHealthTopText.Foreground = (Brush)FindResource("Muted");
                HealthStatusText.Text = "Windows không trả về thông tin ổ cứng vật lý.";
            }
        }
        catch
        {
            DiskHealthTopText.Text = "";
        }
        finally { _healthBusy = false; }
    }

    void RefreshDrive_Click(object s, RoutedEventArgs e)
    {
        RefreshDrive();
        _ = RefreshDiskHealthAsync();
        RefreshWinInfo();
        RefreshTools();
    }

    static string BuildRecycleWarnings(IEnumerable<(string Path, long Size)> items, bool includeContextWarnings = true)
    {
        var list = items.ToList();
        var warns = new List<string>();
        if (includeContextWarnings)
        {
            foreach (var w in list.Select(x => Safety.ManualDeleteWarning(x.Path)).Where(w => w != null).Distinct().Take(3))
                warns.Add("⚠ " + w);
        }
        foreach (var grp in list.GroupBy(x => Path.GetPathRoot(Path.GetFullPath(x.Path)) ?? "", StringComparer.OrdinalIgnoreCase))
        {
            var first = grp.First().Path;
            long maxBin = Native.RecycleBinMaxBytes(first);
            long sum = grp.Sum(x => x.Size);
            var drv = grp.Key.TrimEnd('\\');
            if (maxBin == 0)
                warns.Add($"⚠ Ổ {drv} đang TẮT Thùng rác — Windows sẽ XOÁ VĨNH VIỄN, không khôi phục được!");
            else if (maxBin > 0 && sum > maxBin)
                warns.Add($"⚠ Tổng dung lượng chọn ({Fmt.Size(sum)}) lớn hơn sức chứa Thùng rác ổ {drv} ({Fmt.Size(maxBin)}) — Windows có thể hỏi xoá vĩnh viễn!");
        }
        return warns.Count == 0 ? "" : "\n\n" + string.Join("\n", warns);
    }

    static bool Confirm(string text, string title = "Xác nhận") =>
        MessageBox.Show(text, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    static void Info(string text) => MessageBox.Show(text, "Clean Windows", MessageBoxButton.OK, MessageBoxImage.Information);

    void ShowText(string title, string text)
    {
        var w = new Window
        {
            Title = title, Width = 1000, Height = 650, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new TextBox
            {
                Text = text, IsReadOnly = true, FontFamily = new FontFamily("Consolas"), FontSize = 12,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(8),
            },
        };
        w.ShowDialog();
    }

    // ===================== TAB DỌN DẸP =====================
    void SetBusy(bool busy, string status = null)
    {
        ScanBtn.IsEnabled = !busy;
        CleanBtn.IsEnabled = !busy && _items.Any(i => i.IsChecked);
        CancelBtn.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ScanProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (status != null) StatusText.Text = status;
    }

    void Log(string line) => Dispatcher.Invoke(() =>
    {
        CleanLog.AppendText(line + Environment.NewLine);
        CleanLog.ScrollToEnd();
    });

    async void Scan_Click(object s, RoutedEventArgs e) => await ScanAsync();

    async Task ScanAsync()
    {
        _cts = new CancellationTokenSource();
        SetBusy(true, "Đang quét…");
        CleanGrid.ItemsSource = null;
        try
        {
            var sw = Stopwatch.StartNew();
            var progress = new Progress<string>(t => StatusText.Text = t);
            var r = await Scanner.ScanAsync(progress, _cts.Token);
            _items = r.Items;
            foreach (var it in _items) it.CheckedChanged += UpdateSelection;
            var view = new ListCollectionView(_items);
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(CleanItem.LevelHeader)));
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(CleanItem.Group)));
            CleanGrid.ItemsSource = view;
            NotesText.Text = string.Join("\n", r.Notes);
            var locked = _items.Count(i => i.BlockReason != null);
            StatusText.Text = $"Quét xong sau {sw.Elapsed.TotalSeconds:0}s: {_items.Count} mục." +
                              (locked > 0 ? $" {locked} mục bị khoá vì app đang mở (đóng app rồi Quét lại)." : "");
        }
        catch (OperationCanceledException) { StatusText.Text = "Đã dừng quét."; }
        catch (Exception ex) { StatusText.Text = "Lỗi khi quét: " + ex.Message; }
        finally { SetBusy(false); UpdateSelection(); RefreshDrive(); }
    }

    void UpdateSelection()
    {
        var sel = _items.Where(i => i.IsChecked).ToList();
        SelText.Text = sel.Count == 0 ? "Chưa chọn mục nào" : $"Đã chọn {sel.Count} mục · ước tính {Fmt.Size(sel.Sum(i => i.Size))}";
        CleanBtn.IsEnabled = sel.Count > 0 && ScanBtn.IsEnabled;
    }

    void SelectSafe_Click(object s, RoutedEventArgs e)
    {
        foreach (var it in _items) it.IsChecked = it.Level == Level.Safe && it.CanCheck;
    }

    void SelectNone_Click(object s, RoutedEventArgs e)
    {
        foreach (var it in _items) it.IsChecked = false;
    }

    void Preview_Click(object s, RoutedEventArgs e)
    {
        var sel = _items.Where(i => i.IsChecked).ToList();
        if (sel.Count == 0) { Info("Chưa chọn mục nào. Tick vào ô bên trái các mục muốn dọn."); return; }
        var sb = new StringBuilder();
        sb.AppendLine($"SẼ DỌN {sel.Count} MỤC — ước tính {Fmt.Size(sel.Sum(i => i.Size))}");
        sb.AppendLine("(Ước tính có thể cao hơn thực tế nếu nhiều mục cùng trỏ vào một thư mục. Số chính xác là số GB ổ C tăng lên sau khi dọn.)\n");
        foreach (var it in sel)
        {
            sb.AppendLine($"■ {it.Name} — {it.SizeText}  [{it.Source}]");
            if (it.SpecialPreview != null) sb.AppendLine("     " + it.SpecialPreview);
            if (it.Services != null) sb.AppendLine($"     (tạm dừng dịch vụ {string.Join(", ", it.Services)} rồi bật lại)");
            foreach (var t in it.Targets.OrderByDescending(t => t.Size).Take(40))
                sb.AppendLine($"     {Fmt.Size(t.Size),10}  {t.Describe()}");
            if (it.Targets.Count > 40) sb.AppendLine($"     … và {it.Targets.Count - 40} thư mục nhỏ hơn");
            sb.AppendLine();
        }
        ShowText("Xem trước — những gì sẽ bị xoá", sb.ToString());
    }

    async void Clean_Click(object s, RoutedEventArgs e)
    {
        var sel = _items.Where(i => i.IsChecked).ToList();
        if (sel.Count == 0) return;
        var consider = sel.Where(i => i.Level == Level.Consider).ToList();
        var msg = $"Dọn {sel.Count} mục, ước tính {Fmt.Size(sel.Sum(i => i.Size))}?\n\n";
        if (consider.Count > 0)
            msg += "Trong đó có các mục CÂN NHẮC:\n" + string.Join("\n", consider.Take(12).Select(i => "  • " + i.Name)) +
                   (consider.Count > 12 ? $"\n  … và {consider.Count - 12} mục khác" : "") + "\n\n";
        msg += "File đang được dùng sẽ tự bỏ qua. Mọi thao tác được ghi vào nhật ký.";
        if (!Confirm(msg, "Xác nhận dọn dẹp")) return;

        _cts = new CancellationTokenSource();
        SetBusy(true, "Đang dọn…");
        CleanLog.Clear();
        try
        {
            var (before, after, _) = await Cleaner.CleanAsync(sel, Log, _cts.Token);
            RefreshDrive();
            Info($"Dọn xong.\n\nỔ {Env.SystemDrive} trống: {Fmt.Size(before)} → {Fmt.Size(after)}\nTăng thêm: {Fmt.Size(Math.Max(0, after - before))}\n\n" +
                 "Mở This PC để đối chiếu số GB trống. App sẽ quét lại để cập nhật danh sách.");
        }
        catch (OperationCanceledException) { Log("Đã dừng theo yêu cầu."); }
        catch (Exception ex) { Log("Lỗi: " + ex.Message); }
        finally { SetBusy(false); }
        await ScanAsync();
    }

    void Cancel_Click(object s, RoutedEventArgs e) => _cts?.Cancel();

    // ===================== TAB THƯ MỤC LỚN =====================
    CancellationTokenSource _bigCts;
    DiskScanResult _bigResult;
    ObservableCollection<BigFile> _bigFiles;
    ObservableCollection<ProjectJunk> _bigJunks;

    void BigQuickRoot_Click(object s, RoutedEventArgs e)
    {
        if (s is Button { Tag: string path }) BigRoot.Text = path;
    }

    void BigPick_Click(object s, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Chọn ổ hoặc thư mục để quét" };
        if (dlg.ShowDialog(this) == true) BigRoot.Text = dlg.FolderName;
    }

    void UpdateBigJunkHeader()
    {
        int total = _bigJunks?.Count ?? 0;
        int stale = _bigJunks?.Count(j => j.IsStale) ?? 0;
        BigJunksTab.Header = stale > 0 ? $"Rác dự án ({total} · {stale} cũ)" : $"Rác dự án ({total})";
    }

    void SyncBigViewsAfterRemove()
    {
        if (_bigResult == null) return;
        if (_bigFiles != null)
        {
            var keepFiles = new HashSet<string>(_bigResult.TopFiles.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
            for (int i = _bigFiles.Count - 1; i >= 0; i--)
                if (!keepFiles.Contains(_bigFiles[i].Path)) _bigFiles.RemoveAt(i);
        }
        if (_bigJunks != null)
        {
            var keepJunks = new HashSet<string>(_bigResult.ProjectJunks.Select(j => j.Path), StringComparer.OrdinalIgnoreCase);
            for (int i = _bigJunks.Count - 1; i >= 0; i--)
                if (!keepJunks.Contains(_bigJunks[i].Path)) _bigJunks.RemoveAt(i);
        }
        UpdateBigJunkHeader();
        BigStatus.Text = $"{_bigResult.Root.FullPath}: {_bigResult.Root.SizeText} (đã cập nhật cây sau khi xoá).";
    }

    async void BigScan_Click(object s, RoutedEventArgs e)
    {
        var root = BigRoot.Text.Trim();
        if (!Directory.Exists(root)) { Info("Thư mục không tồn tại."); return; }
        _bigCts = new CancellationTokenSource();
        BigScanBtn.IsEnabled = false;
        BigCancelBtn.Visibility = Visibility.Visible;
        BigTree.ItemsSource = null;
        BigFiles.ItemsSource = null;
        BigJunks.ItemsSource = null;
        _bigResult = null;
        _bigFiles = null;
        _bigJunks = null;
        UpdateBigJunkHeader();
        try
        {
            var sw = Stopwatch.StartNew();
            var r = await DiskTree.ScanAsync(root, new Progress<string>(t => BigStatus.Text = t), _bigCts.Token);
            _bigResult = r;
            _bigFiles = new ObservableCollection<BigFile>(r.TopFiles);
            _bigJunks = new ObservableCollection<ProjectJunk>(r.ProjectJunks);
            BigTree.ItemsSource = r.Root.Children;
            BigFiles.ItemsSource = _bigFiles;
            BigJunks.ItemsSource = _bigJunks;
            UpdateBigJunkHeader();

            var staleList = r.ProjectJunks.Where(j => j.IsStale).ToList();
            var junkNote = staleList.Count > 0
                ? $" Phát hiện {staleList.Count} thư mục rác dự án cũ (>30 ngày), tổng {Fmt.Size(staleList.Sum(j => j.Size))} — xem tab \"Rác dự án\" bên phải."
                : r.ProjectJunks.Count > 0
                    ? $" Tìm thấy {r.ProjectJunks.Count} thư mục build/thư viện (đều là dự án mới làm gần đây)."
                    : "";
            BigStatus.Text = $"{r.Root.FullPath}: {r.Root.SizeText} — quét bằng {r.Method}, mất {sw.Elapsed.TotalSeconds:0}s.{junkNote}";
        }
        catch (OperationCanceledException) { BigStatus.Text = "Đã dừng quét."; }
        catch (Exception ex) { BigStatus.Text = "Lỗi: " + ex.Message; }
        finally { BigScanBtn.IsEnabled = true; BigCancelBtn.Visibility = Visibility.Collapsed; }
    }

    void BigCancel_Click(object s, RoutedEventArgs e) => _bigCts?.Cancel();

    void BigOpenFolder_Click(object s, RoutedEventArgs e)
    {
        if (BigTree.SelectedItem is DirNode { IsSummary: false } n) Native.OpenFolder(n.FullPath);
    }

    void BigRecycleFolder_Click(object s, RoutedEventArgs e)
    {
        if (BigTree.SelectedItem is not DirNode { IsSummary: false } n) { Info("Chọn một thư mục trong cây trước."); return; }
        if (!Safety.CanRecycle(n.FullPath, out var why)) { Info($"Không cho phép: {why}."); return; }
        var extra = BuildRecycleWarnings(new[] { (n.FullPath, n.Size) });
        if (!Confirm($"Chuyển thư mục này vào Thùng rác?\n\n{n.FullPath}\n{n.SizeText}{extra}\n\nLấy lại được trong Thùng rác (trừ khi vượt sức chứa). Nếu là phần mềm đã cài thì nên gỡ đúng cách.")) return;
        if (Native.MoveToRecycleBin(new[] { n.FullPath }) && !Directory.Exists(n.FullPath))
        {
            _bigResult?.RemoveDirectory(n.FullPath);
            SyncBigViewsAfterRemove();
        }
        RefreshDrive();
    }

    void BigOpenFile_Click(object s, RoutedEventArgs e)
    {
        if (BigFiles.SelectedItem is BigFile f) Native.RevealInExplorer(f.Path);
    }

    void BigRecycleFile_Click(object s, RoutedEventArgs e)
    {
        var sel = BigFiles.SelectedItems.Cast<BigFile>().ToList();
        if (sel.Count == 0) { Info("Chọn file trong danh sách trước (giữ Ctrl để chọn nhiều)."); return; }
        var bad = sel.Where(f => !Safety.CanRecycle(f.Path, out _)).ToList();
        if (bad.Count > 0) { Info("Không cho phép xoá file hệ thống/phần mềm:\n" + string.Join("\n", bad.Take(10).Select(f => f.Path))); return; }
        var extra = BuildRecycleWarnings(sel.Select(f => (f.Path, f.Size)));
        if (!Confirm($"Chuyển {sel.Count} file ({Fmt.Size(sel.Sum(f => f.Size))}) vào Thùng rác?\n\n" +
                     string.Join("\n", sel.Take(10).Select(f => f.Path)) +
                     (sel.Count > 10 ? $"\n… và {sel.Count - 10} file khác" : "") + extra)) return;
        if (Native.MoveToRecycleBin(sel.Select(f => f.Path)))
        {
            foreach (var f in sel.Where(f => !File.Exists(f.Path)))
                _bigResult?.RemoveFile(f.Path, f.Size);
            SyncBigViewsAfterRemove();
        }
        RefreshDrive();
    }

    void BigJunkSelectStale_Click(object s, RoutedEventArgs e)
    {
        if (_bigJunks == null) return;
        foreach (var j in _bigJunks) j.IsChecked = j.IsStale;
    }

    void BigJunkSelectNone_Click(object s, RoutedEventArgs e)
    {
        if (_bigJunks == null) return;
        foreach (var j in _bigJunks) j.IsChecked = false;
    }

    void BigJunkOpen_Click(object s, RoutedEventArgs e)
    {
        if (BigJunks.SelectedItem is ProjectJunk j) Native.OpenFolder(j.Path);
    }

    void BigJunkRecycle_Click(object s, RoutedEventArgs e)
    {
        if (_bigJunks == null) return;
        var sel = _bigJunks.Where(j => j.IsChecked).ToList();
        if (sel.Count == 0) { Info("Chưa chọn thư mục nào. Bấm \"Chọn dự án cũ (>30 ngày)\" hoặc tick tay."); return; }
        var bad = sel.Where(j => !Safety.CanRecycle(j.Path, out _)).ToList();
        if (bad.Count > 0) { Info("Không cho phép xoá:\n" + string.Join("\n", bad.Take(10).Select(j => j.Path))); return; }

        var recent = sel.Where(j => !j.IsStale).ToList();
        var recentWarn = recent.Count > 0
            ? $"\n\n⚠ Lưu ý: có {recent.Count} mục thuộc dự án MỚI LÀM gần đây (xoá sẽ cần cài/build lại)."
            : "";
        var binWarn = BuildRecycleWarnings(sel.Select(j => (j.Path, j.Size)), includeContextWarnings: false);
        if (!Confirm($"Chuyển {sel.Count} thư mục build/thư viện ({Fmt.Size(sel.Sum(j => j.Size))}) vào Thùng rác?\n\n" +
                     string.Join("\n", sel.Take(10).Select(j => $"  • {j.SizeText,9}  {j.Path}")) +
                     (sel.Count > 10 ? $"\n  … và {sel.Count - 10} thư mục khác" : "") + recentWarn + binWarn +
                     "\n\nMã nguồn và lịch sử Git giữ nguyên.")) return;

        if (Native.MoveToRecycleBin(sel.Select(j => j.Path)))
        {
            foreach (var j in sel.Where(j => !Directory.Exists(j.Path)))
                _bigResult?.RemoveDirectory(j.Path);
            SyncBigViewsAfterRemove();
        }
        RefreshDrive();
    }

    // ===================== TAB FILE TRÙNG LẶP =====================
    List<DupGroup> _dups = new();
    CancellationTokenSource _dupCts;

    void DupAdd_Click(object s, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Thêm thư mục để tìm file trùng" };
        if (dlg.ShowDialog(this) == true && !DupRoots.Items.Contains(dlg.FolderName)) DupRoots.Items.Add(dlg.FolderName);
    }

    void DupRemove_Click(object s, RoutedEventArgs e)
    {
        if (DupRoots.SelectedItem != null) DupRoots.Items.Remove(DupRoots.SelectedItem);
    }

    async void DupFind_Click(object s, RoutedEventArgs e)
    {
        var roots = DupRoots.Items.Cast<string>().ToList();
        if (roots.Count == 0) { Info("Thêm ít nhất 1 thư mục."); return; }
        long min = long.Parse((string)((ComboBoxItem)DupMin.SelectedItem).Tag);
        _dupCts = new CancellationTokenSource();
        DupFindBtn.IsEnabled = false;
        DupCancelBtn.Visibility = Visibility.Visible;
        DupList.ItemsSource = null;
        try
        {
            _dups = await DupFinder.FindAsync(roots, min, new Progress<string>(t => DupStatus.Text = t), _dupCts.Token);
            ShowDups();
        }
        catch (OperationCanceledException) { DupStatus.Text = "Đã dừng tìm kiếm."; }
        catch (Exception ex) { DupStatus.Text = "Lỗi: " + ex.Message; }
        finally { DupFindBtn.IsEnabled = true; DupCancelBtn.Visibility = Visibility.Collapsed; }
    }

    void DupCancel_Click(object s, RoutedEventArgs e) => _dupCts?.Cancel();

    void ShowDups()
    {
        _dups = _dups.Where(g => g.Files.Count > 1).ToList();
        var flat = _dups.SelectMany(g => g.Files).ToList();
        var view = new ListCollectionView(flat);
        view.GroupDescriptions.Add(new PropertyGroupDescription("Group.Header"));
        DupList.ItemsSource = view;
        UpdateDupStatus();
    }

    void UpdateDupStatus()
    {
        var sel = _dups.SelectMany(g => g.Files.Where(f => f.IsChecked).Select(f => g.Size)).ToList();
        DupStatus.Text = _dups.Count == 0 ? "Không tìm thấy file trùng lặp nào. 👍"
            : $"{_dups.Count} nhóm trùng · lãng phí tổng {Fmt.Size(_dups.Sum(g => g.Wasted))} · đã chọn {sel.Count} file ({Fmt.Size(sel.Sum())}).";
    }

    void DupCheck_Click(object s, RoutedEventArgs e)
    {
        if ((s as CheckBox)?.DataContext is DupFile f && f.Group.Files.All(x => x.IsChecked))
        {
            f.IsChecked = false;
            Info("Mỗi nhóm phải giữ lại ít nhất 1 bản.");
        }
        UpdateDupStatus();
    }

    void DupAuto_Click(object s, RoutedEventArgs e)
    {
        DupFinder.SelectSmart(_dups);
        UpdateDupStatus();
    }

    void DupNone_Click(object s, RoutedEventArgs e)
    {
        foreach (var f in _dups.SelectMany(g => g.Files)) f.IsChecked = false;
        UpdateDupStatus();
    }

    void DupOpen_Click(object s, RoutedEventArgs e)
    {
        if (DupList.SelectedItem is DupFile f) Native.RevealInExplorer(f.Path);
    }

    async void DupRecycle_Click(object s, RoutedEventArgs e)
    {
        var sel = _dups.SelectMany(g => g.Files).Where(f => f.IsChecked).ToList();
        if (sel.Count == 0) { Info("Chưa chọn file nào. Bấm \"Tự chọn thông minh\" hoặc tick tay."); return; }
        if (_dups.Any(g => g.Files.All(f => f.IsChecked))) { Info("Có nhóm đang bị chọn hết — mỗi nhóm phải giữ ít nhất 1 bản."); return; }
        var bad = sel.Where(f => !Safety.CanRecycle(f.Path, out _)).ToList();
        if (bad.Count > 0) { Info("Có file nằm trong thư mục hệ thống/phần mềm, bỏ chọn chúng trước:\n" + string.Join("\n", bad.Take(10).Select(f => f.Path))); return; }

        long size = sel.Sum(f => f.Group.Size);
        var binWarn = BuildRecycleWarnings(sel.Select(f => (f.Path, f.Group.Size)), includeContextWarnings: false);
        if (!Confirm($"Chuyển {sel.Count} file ({Fmt.Size(size)}) vào Thùng rác?{binWarn}\n\nApp sẽ so lại từng byte với bản giữ trước khi xoá để bảo đảm file chưa bị chỉnh sửa.")) return;

        DupStatus.Text = "Đang so lại từng byte với bản giữ trước khi xoá…";
        var verified = new List<DupFile>();
        var changed = new List<DupFile>();
        await Task.Run(() =>
        {
            foreach (var f in sel)
            {
                var keep = f.Group.Files.FirstOrDefault(x => !x.IsChecked);
                if (keep != null && DupFinder.VerifyStillIdentical(f.Path, keep.Path)) verified.Add(f);
                else changed.Add(f);
            }
        });

        if (verified.Count == 0)
        {
            ShowDups();
            Info("Không chuyển file nào vì các file đã chọn vừa bị thay đổi hoặc không còn khớp bản giữ.");
            return;
        }

        Native.MoveToRecycleBin(verified.Select(f => f.Path));
        foreach (var f in verified.Where(f => !File.Exists(f.Path))) f.Group.Files.Remove(f);
        ShowDups();
        var note = changed.Count > 0 ? $"\n\nĐã tự bỏ qua {changed.Count} file vì nội dung thay đổi kể từ lúc quét." : "";
        Info($"Đã chuyển {verified.Count} file vào Thùng rác. Kiểm tra xong thì làm trống Thùng rác để giải phóng ổ đĩa.{note}");
        RefreshDrive();
    }

    // ===================== TAB WINDOWS SÂU =====================
    bool _winBusy;
    static readonly string SearchDir = Path.Combine(Env.ProgramData, "Microsoft", "Search", "Data", "Applications", "Windows");

    void WinLogLine(string line) => Dispatcher.Invoke(() =>
    {
        WinLog.AppendText(line + Environment.NewLine);
        WinLog.ScrollToEnd();
    });

    void RefreshWinInfo()
    {
        long idx = 0;
        foreach (var f in new[] { "Windows.edb", "Windows.db" })
            try { var fi = new FileInfo(Path.Combine(SearchDir, f)); if (fi.Exists) idx += fi.Length; } catch { }
        SearchText.Text = idx > 0 ? $"File chỉ mục hiện nặng {Fmt.Size(idx)}"
                                  : "Không thấy file chỉ mục ở ổ C (đang tắt hoặc đã chuyển sang ổ khác).";
        try
        {
            using var doKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization");
            bool p2pOff = doKey?.GetValue("DODownloadMode") is int mode && mode == 0;
            DoText.Text = p2pOff
                ? "Đang TẮT giữ gói chia sẻ LAN (chỉ tải trực tiếp từ Microsoft — tiết kiệm ổ C)."
                : "Đang BẬT chia sẻ LAN mặc định (Windows có thể giữ 1–2 GB gói cập nhật tạm).";
        }
        catch { DoText.Text = ""; }
        try
        {
            var hib = new DirectoryInfo(Env.SystemDrive + "\\").EnumerateFiles("hiberfil.sys", new EnumerationOptions { AttributesToSkip = 0 }).FirstOrDefault();
            HibText.Text = hib != null ? $"Ngủ đông đang BẬT — hiberfil.sys nặng {Fmt.Size(hib.Length)}" : "Ngủ đông đang TẮT (không có hiberfil.sys).";
        }
        catch { HibText.Text = ""; }
    }

    Task RunWin(string title, string exe, string args) =>
        RunWinTask(title, log => Shell.RunAsync(exe, args, log));

    async Task RunWinTask(string title, Func<Action<string>, Task<int>> work)
    {
        if (_winBusy) { Info("Đang chạy một tác vụ khác, đợi xong đã."); return; }
        _winBusy = true;
        var logFile = AppLog.Start("windows-sau");
        WinLogLine($"===== {title} — {DateTime.Now:HH:mm:ss} =====");
        long before = Cleaner.DriveFree();
        try
        {
            var code = await work(l =>
            {
                if (l.StartsWith('[') && l.Contains('%')) return; // bỏ thanh tiến trình của DISM
                WinLogLine(l);
                AppLog.Write(logFile, l);
            });
            long after = Cleaner.DriveFree();
            var end = $"Xong (mã {code}). Ổ {Env.SystemDrive} trống: {Fmt.Size(before)} → {Fmt.Size(after)}";
            WinLogLine(end);
            AppLog.Write(logFile, end);
        }
        catch (Exception ex) { WinLogLine("Lỗi: " + ex.Message); }
        finally { _winBusy = false; RefreshDrive(); RefreshWinInfo(); }
    }

    static async Task StopWSearchAsync(Action<string> log)
    {
        await Shell.ServiceAsync("stop", "WSearch", log);
        for (int i = 0; i < 15; i++)
        {
            var procs = Process.GetProcessesByName("SearchIndexer");
            foreach (var p in procs) p.Dispose();
            if (procs.Length == 0) break;
            await Task.Delay(1000);
        }
    }

    async void DismAnalyze_Click(object s, RoutedEventArgs e) =>
        await RunWin("Phân tích WinSxS (vài phút)", "dism.exe", "/Online /Cleanup-Image /AnalyzeComponentStore");

    async void DismClean_Click(object s, RoutedEventArgs e)
    {
        if (!Confirm("Dọn kho thành phần Windows bằng DISM (StartComponentCleanup)?\nAn toàn, có thể mất 5–15 phút. Đừng tắt máy khi đang chạy.")) return;
        await RunWin("Dọn WinSxS an toàn", "dism.exe", "/Online /Cleanup-Image /StartComponentCleanup");
    }

    async void DismReset_Click(object s, RoutedEventArgs e)
    {
        if (!Confirm("Dọn triệt để (ResetBase)?\n\nSau khi chạy, bạn sẽ KHÔNG gỡ được các bản cập nhật Windows đã cài.\nChỉ nên làm khi máy đang chạy ổn định.", "Cảnh báo")) return;
        await RunWin("Dọn WinSxS triệt để", "dism.exe", "/Online /Cleanup-Image /StartComponentCleanup /ResetBase");
    }

    async void SearchCompact_Click(object s, RoutedEventArgs e)
    {
        var edb = Path.Combine(SearchDir, "Windows.edb");
        if (!File.Exists(edb)) { Info("Không tìm thấy file Windows.edb ở vị trí mặc định để thu gọn."); return; }
        if (!Confirm("Thu gọn chỉ mục tìm kiếm (esentutl /d)?\n\nApp sẽ tạm dừng Windows Search khoảng 30 giây để ép bỏ khoảng rỗng trong Windows.edb rồi bật lại.\nGiữ nguyên toàn bộ mục lục tìm kiếm Start và email Outlook.")) return;

        // Ưu tiên đặt file tạm trên ổ phụ trống nhiều hơn để tránh thiếu chỗ tạm trên ổ C khi thu gọn file lớn
        long edbSize = new FileInfo(edb).Length;
        var extraDrive = DiskHealth.GetVolumes()
            .Where(v => !v.Root.StartsWith(Env.SystemDrive, StringComparison.OrdinalIgnoreCase) && v.Free > edbSize * 2)
            .OrderByDescending(v => v.Free)
            .FirstOrDefault();
        var tmpDir = extraDrive != null ? Path.Combine(extraDrive.Root, "CleanWindows_Temp") : Path.Combine(Env.WinDir, "Temp");
        var tmpFile = Path.Combine(tmpDir, "cw_wsearch_defrag.edb");
        bool createdExtraDir = false;

        await RunWinTask("Thu gọn chỉ mục tìm kiếm", async log =>
        {
            await StopWSearchAsync(log);
            try
            {
                if (extraDrive != null && !Directory.Exists(tmpDir)) { Directory.CreateDirectory(tmpDir); createdExtraDir = true; }
                if (File.Exists(tmpFile)) File.Delete(tmpFile);
                return await Shell.RunArgsAsync("esentutl.exe", new[] { "/d", edb, "/t" + tmpFile }, log);
            }
            finally
            {
                try { if (File.Exists(tmpFile)) File.Delete(tmpFile); } catch { }
                if (createdExtraDir) try { Directory.Delete(tmpDir, false); } catch { }
                await Shell.ServiceAsync("start", "WSearch", log);
            }
        });
    }

    async void SearchRebuild_Click(object s, RoutedEventArgs e)
    {
        if (!Confirm("Làm lại chỉ mục tìm kiếm từ đầu?\n\nApp sẽ dừng dịch vụ Windows Search, xoá file mục lục cũ, rồi bật lại để Windows lập mục lục mới (vẫn giữ danh sách thư mục loại trừ).\nVài giờ đầu tìm kiếm trên Start và Outlook có thể thiếu kết quả.")) return;
        await RunWinTask("Làm lại chỉ mục tìm kiếm", async log =>
        {
            await StopWSearchAsync(log);
            try
            {
                foreach (var f in new[] { "Windows.edb", "Windows.db" })
                {
                    var p = Path.Combine(SearchDir, f);
                    if (File.Exists(p)) { File.Delete(p); log("Đã xoá " + p); }
                }
                return 0;
            }
            finally
            {
                await Shell.ServiceAsync("start", "WSearch", log);
            }
        });
    }

    void SearchOptions_Click(object s, RoutedEventArgs e) =>
        _ = Shell.RunArgsAsync("control.exe", new[] { "srchadmin.dll" }, null);

    async void DoOff_Click(object s, RoutedEventArgs e)
    {
        await RunWinTask("Tắt giữ gói chia sẻ LAN (Delivery Optimization)", log =>
        {
            using var k = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization");
            k.SetValue("DODownloadMode", 0, RegistryValueKind.DWord);
            log("Đã tắt giữ gói chia sẻ LAN. Nếu còn gói cũ trên đĩa, bấm Quét ở tab Dọn dẹp để xoá sạch.");
            return Task.FromResult(0);
        });
    }

    async void DoDefault_Click(object s, RoutedEventArgs e)
    {
        await RunWinTask("Trả Delivery Optimization về mặc định", log =>
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", writable: true);
            k?.DeleteValue("DODownloadMode", throwOnMissingValue: false);
            log("Đã trả Delivery Optimization về mặc định của Windows.");
            return Task.FromResult(0);
        });
    }

    async void HibOff_Click(object s, RoutedEventArgs e)
    {
        if (!Confirm("Tắt ngủ đông?\nMáy vẫn Sleep bình thường, chỉ mất Hibernate và Fast Startup. Bật lại được bất cứ lúc nào.")) return;
        await RunWin("Tắt ngủ đông", "powercfg.exe", "/h off");
    }

    async void HibOn_Click(object s, RoutedEventArgs e) => await RunWin("Bật ngủ đông", "powercfg.exe", "/h on");

    void DiskCleanup_Click(object s, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("cleanmgr.exe", "/d " + Env.SystemDrive) { UseShellExecute = true });

    // ===================== TAB CÔNG CỤ =====================
    void RefreshTools()
    {
        BbText.Text = BleachBitTool.Exe is { } bb ? $"Đã cài: {Path.GetDirectoryName(bb)}" : "Chưa cài";
        BbInstall.IsEnabled = BleachBitTool.Exe == null;
        WtText.Text = WizTreeTool.Exe is { } wt ? $"Đã cài: {Path.GetDirectoryName(wt)}" : "Chưa cài — tab Thư mục lớn sẽ dùng bộ quét riêng (chậm hơn)";
        WtInstall.IsEnabled = WizTreeTool.Exe == null;
        try
        {
            var head = File.ReadLines(AppPaths.Winapp2File).Take(3).ToList();
            string Get(string k) => head.FirstOrDefault(l => l.StartsWith(k, StringComparison.OrdinalIgnoreCase))?.Substring(k.Length).Trim();
            WaText.Text = $"Phiên bản {Get("; Version:")} · {Get("; # of entries:")} luật · cập nhật file lúc {File.GetLastWriteTime(AppPaths.Winapp2File):dd/MM/yyyy}";
        }
        catch { WaText.Text = "Chưa có file Winapp2.ini — bấm Cập nhật."; }
        PathsText.Text = $"Thư mục app: {AppPaths.Root}\nNhật ký mỗi lần dọn: {AppPaths.Logs}";
    }

    async Task Winget(string id, Button btn)
    {
        btn.IsEnabled = false;
        try
        {
            using var p = Process.Start(new ProcessStartInfo("winget.exe",
                $"install --id {id} -e --accept-source-agreements --accept-package-agreements") { UseShellExecute = true });
            await p.WaitForExitAsync();
        }
        catch (Exception ex) { Info("Không chạy được winget: " + ex.Message); }
        RefreshTools();
    }

    async void BbInstall_Click(object s, RoutedEventArgs e) => await Winget(BleachBitTool.WingetId, BbInstall);
    async void WtInstall_Click(object s, RoutedEventArgs e) => await Winget(WizTreeTool.WingetId, WtInstall);

    void BbOpen_Click(object s, RoutedEventArgs e)
    {
        if (BleachBitTool.GuiExe is { } g && File.Exists(g)) Process.Start(new ProcessStartInfo(g) { UseShellExecute = true });
        else Info("Chưa cài BleachBit.");
    }

    void WtOpen_Click(object s, RoutedEventArgs e)
    {
        if (WizTreeTool.Exe is { } w) Process.Start(new ProcessStartInfo(w) { UseShellExecute = true });
        else Info("Chưa cài WizTree.");
    }

    async void WaUpdate_Click(object s, RoutedEventArgs e)
    {
        WaUpdate.IsEnabled = false;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            var text = await http.GetStringAsync("https://raw.githubusercontent.com/MoscaDotTo/Winapp2/master/Non-CCleaner/Winapp2.ini");
            int entries = text.Split('\n').Count(l => l.StartsWith('['));
            if (!text.TrimStart('\uFEFF').StartsWith("; Version:") || entries < 1000)
                throw new Exception($"file tải về không hợp lệ ({entries} luật)");
            Directory.CreateDirectory(AppPaths.Rules);
            if (File.Exists(AppPaths.Winapp2File)) File.Copy(AppPaths.Winapp2File, AppPaths.Winapp2File + ".bak", true);
            await File.WriteAllTextAsync(AppPaths.Winapp2File, text);
            RefreshTools();
            Info($"Đã cập nhật Winapp2 ({entries} luật). Bản cũ lưu ở Winapp2.ini.bak. Bấm Quét lại ở tab Dọn dẹp.");
        }
        catch (Exception ex) { Info("Cập nhật thất bại: " + ex.Message); }
        finally { WaUpdate.IsEnabled = true; }
    }

    void OpenLogs_Click(object s, RoutedEventArgs e) { Directory.CreateDirectory(AppPaths.Logs); Native.OpenFolder(AppPaths.Logs); }
    void OpenRoot_Click(object s, RoutedEventArgs e) => Native.OpenFolder(AppPaths.Root);
}
