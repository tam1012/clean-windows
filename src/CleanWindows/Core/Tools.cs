using System.Globalization;
using System.Text.RegularExpressions;

namespace CleanWindows.Core;

/// <summary>BleachBit (GPL-3, https://www.bleachbit.org) — gọi bản dòng lệnh nếu máy đã cài.</summary>
public static class BleachBitTool
{
    public const string WingetId = "BleachBit.BleachBit";

    // App chạy quyền admin: chỉ chạy file có chữ ký số hợp lệ của tác giả BleachBit
    public static string Exe => new[]
    {
        Path.Combine(Env.Local, "BleachBit", "bleachbit_console.exe"),
        Path.Combine(Env.ProgramFiles, "BleachBit", "bleachbit_console.exe"),
        Path.Combine(Env.ProgramFilesX86 ?? "", "BleachBit", "bleachbit_console.exe"),
    }.FirstOrDefault(p => File.Exists(p) && Signature.IsValid(p, "Andrew Ziem"));

    public static string GuiExe => Exe is { } e && Path.Combine(Path.GetDirectoryName(e), "bleachbit.exe") is var g &&
                                   File.Exists(g) && Signature.IsValid(g, "Andrew Ziem") ? g : null;

    // Chỉ lấy các tuỳ chọn bổ sung, an toàn, không trùng luật của em.
    // KHÔNG dùng: system.logs (xoá cả nhật ký CSDL Windows Update), deepscan.* (quét cả ổ xoá *.bak...), system.prefetch.
    static readonly (string Option, string Name, string Note)[] Options =
    {
        ("windows_defender.backup", "Windows Defender: bản sao lưu dữ liệu nhận diện virus",
            "Bản dự phòng để Defender quay lại dữ liệu virus cũ nếu bản mới lỗi. Defender sẽ tự tạo lại ở lần cập nhật sau."),
        ("windows_defender.history", "Windows Defender: lịch sử quét", "Chỉ là lịch sử các lần quét virus."),
        ("windows_defender.logs", "Windows Defender: nhật ký", "Nhật ký hoạt động của Defender."),
        ("windows_defender.temp", "Windows Defender: file tạm", "File tạm của Defender."),
        // Cố ý KHÔNG dùng windows_defender.quarantine: xoá vĩnh viễn cả file bị Defender nhận nhầm là virus.
    };

    static readonly Regex SizeRe = new(@":\s*([\d.,]+)\s*([kKMGT]?i?B)\s*$");

    static long ParseSize(string num, string unit)
    {
        if (!double.TryParse(num.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return 0;
        var u = unit.ToUpperInvariant();
        double mul = u.Contains('I') ? 1024 : 1000; // BleachBit mặc định dùng đơn vị SI (kB = 1000 B)
        return (long)(v * (u[0] switch { 'K' => mul, 'M' => mul * mul, 'G' => mul * mul * mul, 'T' => mul * mul * mul * mul, _ => 1 }));
    }

    public static long Preview(string option)
    {
        var exe = Exe;
        if (exe == null) return 0;
        var output = Shell.CaptureAsync(exe, "--preview " + option).GetAwaiter().GetResult();
        var lines = output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        for (int i = lines.Count - 1; i >= 0 && i >= lines.Count - 4; i--)
        {
            var m = SizeRe.Match(lines[i]);
            if (m.Success) return ParseSize(m.Groups[1].Value, m.Groups[2].Value);
        }
        return 0;
    }

    public static List<CleanItem> BuildItems(CancellationToken ct)
    {
        var list = new List<CleanItem>();
        foreach (var (opt, name, note) in Options)
        {
            var o = opt;
            list.Add(new CleanItem
            {
                Id = "bleachbit:" + o, Name = name, Group = "BleachBit", Level = Level.Consider, Source = "BleachBit",
                Note = note + $"\nDo BleachBit thực hiện (tuỳ chọn {o}).",
                SpecialMeasure = () => Preview(o),
                SpecialPreview = $"BleachBit: bleachbit_console --clean {o}",
                SpecialClean = async log =>
                {
                    var code = await Shell.RunAsync(Exe, "--clean " + o, line =>
                    {
                        // chỉ đẩy dòng tổng kết ra màn hình, chi tiết ghi vào nhật ký
                        AppLog.Write("    " + line);
                        if (SizeRe.IsMatch(line)) log("  BleachBit: " + line);
                    }, ct);
                    if (code != 0) log($"  ⚠ BleachBit thoát với mã {code}");
                },
            });
        }
        return list;
    }
}

/// <summary>WizTree (miễn phí cho cá nhân, https://diskanalyzer.com) — đọc thẳng bảng MFT nên quét cả ổ trong vài giây.</summary>
public static class WizTreeTool
{
    public const string WingetId = "AntibodySoftware.WizTree";

    public static string Exe => new[]
    {
        Path.Combine(Env.ProgramFiles, "WizTree", "WizTree64.exe"),
        Path.Combine(Env.ProgramFilesX86 ?? "", "WizTree", "WizTree64.exe"),
    }.FirstOrDefault(p => File.Exists(p) && Signature.IsValid(p, "Antibody Software"));
}

/// <summary>Kiểm chữ ký số Authenticode (WinVerifyTrust) + tên người ký. Kết quả được nhớ theo đường dẫn + thời điểm sửa file.</summary>
public static class Signature
{
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsValid(string path, string signerContains)
    {
        string key;
        try { key = path + "|" + File.GetLastWriteTimeUtc(path).Ticks; } catch { return false; }
        return Cache.GetOrAdd(key, _ => Check(path, signerContains));
    }

    static bool Check(string path, string signerContains)
    {
        try
        {
            if (WinTrust.Verify(path) != 0) return false;
#pragma warning disable SYSLIB0057
            var cert = System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
            return cert.Subject.Contains(signerContains, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }
}

static class WinTrust
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    struct FileInfo { public uint cbStruct; public string pcwszFilePath; public IntPtr hFile; public IntPtr pgKnownSubject; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct Data
    {
        public uint cbStruct; public IntPtr pPolicyCallbackData; public IntPtr pSIPClientData; public uint dwUIChoice;
        public uint fdwRevocationChecks; public uint dwUnionChoice; public IntPtr pFile; public uint dwStateAction;
        public IntPtr hWVTStateData; public IntPtr pwszURLReference; public uint dwProvFlags; public uint dwUIContext; public IntPtr pSignatureSettings;
    }

    [System.Runtime.InteropServices.DllImport("wintrust.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref Data data);

    public static int Verify(string path)
    {
        var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
        var fi = new FileInfo { cbStruct = (uint)System.Runtime.InteropServices.Marshal.SizeOf<FileInfo>(), pcwszFilePath = path };
        var pFile = System.Runtime.InteropServices.Marshal.AllocHGlobal(System.Runtime.InteropServices.Marshal.SizeOf<FileInfo>());
        try
        {
            System.Runtime.InteropServices.Marshal.StructureToPtr(fi, pFile, false);
            var data = new Data
            {
                cbStruct = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Data>(),
                dwUIChoice = 2,          // WTD_UI_NONE
                fdwRevocationChecks = 0, // không tra cứu thu hồi qua mạng
                dwUnionChoice = 1,       // WTD_CHOICE_FILE
                pFile = pFile,
                dwStateAction = 0,
                dwProvFlags = 0x1000,    // WTD_CACHE_ONLY_URL_RETRIEVAL
            };
            return WinVerifyTrust(IntPtr.Zero, ref action, ref data);
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.DestroyStructure<FileInfo>(pFile);
            System.Runtime.InteropServices.Marshal.FreeHGlobal(pFile);
        }
    }
}
