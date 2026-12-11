using System.Text.Json;
using System.Windows.Media;

namespace CleanWindows.Core;

public sealed class VolumeInfo
{
    public string Root { get; set; }
    public string Label { get; set; }
    public string ShortName => "Ổ " + Root.TrimEnd('\\');
    public long Total { get; set; }
    public long Free { get; set; }
    public double UsedPercent => Total > 0 ? 100.0 * (Total - Free) / Total : 0;
    public bool IsLow => Free < (10L << 30) || (Total > 0 && Free * 10 < Total);
    public string SummaryText => $"Ổ {Root.TrimEnd('\\')} trống {Fmt.Size(Free)} / {Fmt.Size(Total)}" +
                                 (IsLow && Total > 0 ? $" (còn {Free * 100 / Total}%)" : "");
    public Brush BarBrush => IsLow ? Brushes.IndianRed : new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB));
}

public enum HealthLevel { Ok, Warn, Bad, Unknown }

public sealed class PhysicalDiskInfo
{
    public string Name { get; set; }
    public string MediaType { get; set; }
    public string BusType { get; set; }
    public long Size { get; set; }
    public string HealthStatus { get; set; }
    public int? Temperature { get; set; }
    public int? TemperatureMax { get; set; }
    public int? Wear { get; set; }
    public long? PowerOnHours { get; set; }
    public long? ReadErrors { get; set; }
    public long? WriteErrors { get; set; }

    public int? HealthPercent => Wear.HasValue ? Math.Max(0, 100 - Wear.Value) : null;
    public long TotalErrors => (ReadErrors ?? 0) + (WriteErrors ?? 0);
    public bool HasSmart => Temperature.HasValue || Wear.HasValue || PowerOnHours.HasValue;

    public (HealthLevel Level, List<string> Issues) Verdict()
    {
        var issues = new List<string>();
        var h = HealthStatus ?? "";
        if (!string.IsNullOrEmpty(h) && !h.Equals("Healthy", StringComparison.OrdinalIgnoreCase))
        {
            var vi = h.Equals("Warning", StringComparison.OrdinalIgnoreCase) ? "Cảnh báo"
                   : h.Equals("Unhealthy", StringComparison.OrdinalIgnoreCase) ? "Hỏng" : h;
            issues.Add($"Windows báo: {vi}");
        }
        if (Wear.HasValue && Wear.Value >= 80)
            issues.Add($"sức khoẻ còn {HealthPercent}%, nên sao lưu và tính thay ổ");
        if (Temperature.HasValue && Temperature.Value >= 70)
            issues.Add($"nhiệt độ cao ({Temperature}°C)");
        if (TotalErrors > 0)
            issues.Add($"{TotalErrors:N0} lỗi đọc/ghi");

        bool bad = h.Equals("Unhealthy", StringComparison.OrdinalIgnoreCase) || (Wear ?? 0) >= 90;
        if (string.IsNullOrEmpty(h) && issues.Count == 0) return (HealthLevel.Unknown, issues);
        return (bad ? HealthLevel.Bad : issues.Count > 0 ? HealthLevel.Warn : HealthLevel.Ok, issues);
    }

    public string BadgeText
    {
        get
        {
            var (lv, _) = Verdict();
            var label = lv switch { HealthLevel.Ok => "Tốt", HealthLevel.Warn => "Cảnh báo", HealthLevel.Bad => "Nên thay ổ", _ => "Không rõ" };
            return HealthPercent.HasValue ? $"{label} {HealthPercent}%" : label;
        }
    }

    public Brush BadgeBrush => Verdict().Level switch
    {
        HealthLevel.Ok => Brushes.SeaGreen,
        HealthLevel.Warn => new SolidColorBrush(Color.FromRgb(0xD9, 0x8E, 0x04)),
        HealthLevel.Bad => new SolidColorBrush(Color.FromRgb(0xC6, 0x28, 0x28)),
        _ => Brushes.SlateGray,
    };

    public string SpecLine
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(MediaType) && !MediaType.Equals("Unspecified", StringComparison.OrdinalIgnoreCase)) parts.Add(MediaType);
            if (!string.IsNullOrEmpty(BusType) && !BusType.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) parts.Add(BusType);
            if (Size > 0) parts.Add(Fmt.Size(Size));
            return string.Join(" · ", parts);
        }
    }

    public string MetricsLine
    {
        get
        {
            var parts = new List<string>();
            if (HealthPercent.HasValue) parts.Add($"Sức khoẻ: {HealthPercent}%");
            if (Temperature.HasValue)
                parts.Add(TemperatureMax is > 0 ? $"Nhiệt độ: {Temperature}°C (cao nhất {TemperatureMax}°C)" : $"Nhiệt độ: {Temperature}°C");
            if (PowerOnHours.HasValue) parts.Add($"Giờ chạy: {PowerOnHours:N0} giờ");
            if (ReadErrors.HasValue || WriteErrors.HasValue) parts.Add($"Lỗi đọc/ghi: {TotalErrors:N0}");
            var (_, issues) = Verdict();
            if (issues.Count > 0) parts.Add("⚠ " + string.Join("; ", issues));
            return parts.Count > 0 ? string.Join("  ·  ", parts) : "Ổ cứng không báo thêm chỉ số SMART chi tiết.";
        }
    }

    public string ShortBadge
    {
        get
        {
            var kind = !string.IsNullOrEmpty(BusType) ? $"{MediaType} {BusType}".Trim() : (MediaType ?? "Ổ cứng");
            var temp = Temperature.HasValue ? $" · {Temperature}°C" : "";
            return $"{kind}: {BadgeText}{temp}";
        }
    }
}

/// <summary>Đọc dung lượng tất cả ổ đĩa cố định và sức khoẻ SMART của ổ cứng vật lý qua Windows Storage.</summary>
public static class DiskHealth
{
    static readonly HashSet<string> ValidFs = new(StringComparer.OrdinalIgnoreCase) { "NTFS", "ReFS", "exFAT" };

    const string PsScript = """
        [Console]::OutputEncoding = [Text.Encoding]::UTF8
        $d = Get-PhysicalDisk | ForEach-Object {
          $r = $null; try { $r = $_ | Get-StorageReliabilityCounter -ErrorAction Stop } catch {}
          [pscustomobject]@{
            name=$_.FriendlyName; media=[string]$_.MediaType; bus=[string]$_.BusType; size=$_.Size;
            health=[string]$_.HealthStatus; temp=$r.Temperature; temp_max=$r.TemperatureMax; wear=$r.Wear;
            hours=$r.PowerOnHours; read_err=$r.ReadErrorsTotal; write_err=$r.WriteErrorsTotal
          }
        }
        ConvertTo-Json @($d) -Compress
        """;

    public static List<VolumeInfo> GetVolumes()
    {
        var list = new List<VolumeInfo>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                if (!ValidFs.Contains(d.DriveFormat)) continue;
                list.Add(new VolumeInfo
                {
                    Root = d.Name,
                    Label = d.VolumeLabel,
                    Total = d.TotalSize,
                    Free = d.AvailableFreeSpace,
                });
            }
            catch { }
        }
        return list;
    }

    public static async Task<List<PhysicalDiskInfo>> GetPhysicalDisksAsync(CancellationToken ct = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            var json = await Shell.CaptureArgsAsync("powershell.exe", new[] { "-NoProfile", "-Command", PsScript }, cts.Token);
            return ParseSmartJson(json);
        }
        catch { return new List<PhysicalDiskInfo>(); }
    }

    internal static List<PhysicalDiskInfo> ParseSmartJson(string json)
    {
        var list = new List<PhysicalDiskInfo>();
        if (string.IsNullOrWhiteSpace(json)) return list;
        var trimmed = json.Trim();
        int start = trimmed.IndexOfAny(new[] { '[', '{' });
        if (start < 0) return list;
        trimmed = trimmed[start..];
        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in doc.RootElement.EnumerateArray())
                    if (ReadDisk(el) is { } d) list.Add(d);
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (ReadDisk(doc.RootElement) is { } d) list.Add(d);
            }
        }
        catch { }
        return list;
    }

    static PhysicalDiskInfo ReadDisk(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        string Str(string k) => el.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        int? Int(string k) => el.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;
        long? Lng(string k) => el.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;
        return new PhysicalDiskInfo
        {
            Name = Str("name") ?? "Ổ cứng",
            MediaType = Str("media"),
            BusType = Str("bus"),
            Size = Lng("size") ?? 0,
            HealthStatus = Str("health"),
            Temperature = Int("temp"),
            TemperatureMax = Int("temp_max"),
            Wear = Int("wear"),
            PowerOnHours = Lng("hours"),
            ReadErrors = Lng("read_err"),
            WriteErrors = Lng("write_err"),
        };
    }
}
