using System.Windows.Media;

namespace CleanWindows.Core;

public enum Level { Safe = 0, Consider = 1, Avoid = 2 }

/// <summary>Một dòng trong danh sách dọn dẹp.</summary>
public sealed class CleanItem : Observable
{
    public string Id;
    public string Name { get; set; }
    public string Group { get; set; }
    public string Note { get; set; }
    public string Source { get; set; }
    public Level Level { get; set; }

    public List<Target> Targets = new();
    public List<ProcGuard> Guards = new();
    public string[] Services;                       // dừng trước khi dọn, bật lại sau
    public Func<long> SpecialMeasure;               // đo kiểu riêng (Thùng rác, Delivery Optimization...)
    public Func<Action<string>, Task> SpecialClean; // dọn kiểu riêng (không dùng FileEngine)
    public string SpecialPreview;                   // mô tả cho nút Xem trước
    public bool Measure = true;                     // mục "Không nên": có đo dung lượng không
    public int BlockedTargets;                      // số đích bị hàng rào an toàn loại

    public long Size { get; set; }
    public int Files { get; set; }
    public bool Measured { get; set; }
    public string BlockReason { get; set; }

    public string SizeText => !Measured ? "—" : Fmt.Size(Size);
    public bool ShowCheck => Level != Level.Avoid;
    public bool CanCheck => Level != Level.Avoid && BlockReason == null && Size > 0;
    public int LevelOrder => (int)Level;

    public string LevelHeader => Level switch
    {
        Level.Safe => "NÊN DỌN — an toàn, app/Windows tự tạo lại khi cần",
        Level.Consider => "CÂN NHẮC — dọn được nhưng đọc lưu ý trước",
        _ => "KHÔNG NÊN XOÁ — chỉ để bạn biết dung lượng nằm ở đâu",
    };

    public Brush LevelBrush => Level switch
    {
        Level.Safe => Brushes.SeaGreen,
        Level.Consider => new SolidColorBrush(Color.FromRgb(0xD9, 0x8E, 0x04)),
        _ => new SolidColorBrush(Color.FromRgb(0xC6, 0x28, 0x28)),
    };

    public string Detail => BlockReason == null ? Note : $"⚠ {BlockReason}\n{Note}";

    public event Action CheckedChanged;
    bool _checked;
    public bool IsChecked
    {
        get => _checked;
        set
        {
            if (value && !CanCheck) value = false;
            if (Set(ref _checked, value)) CheckedChanged?.Invoke();
        }
    }
}
