using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace CleanWindows.Core;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler PropertyChanged;
    protected void Raise([CallerMemberName] string name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}

public static class Fmt
{
    public static string Size(long b)
    {
        if (b >= 1L << 30) return $"{b / 1073741824.0:0.00} GB";
        if (b >= 1L << 20) return $"{b / 1048576.0:0.0} MB";
        if (b >= 1L << 10) return $"{b / 1024.0:0} KB";
        return $"{b} B";
    }
}

/// <summary>Đường dẫn của app: thư mục gốc dự án (chứa rules/, logs/, tools/).</summary>
public static class AppPaths
{
    public static readonly string Root = FindRoot();
    public static string Rules => Path.Combine(Root, "rules");
    public static string Logs => Path.Combine(Root, "logs");
    public static string Tools => Path.Combine(Root, "tools");
    public static string Winapp2File => Path.Combine(Rules, "Winapp2.ini");

    static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "rules"))) return dir.FullName;
        return AppContext.BaseDirectory.TrimEnd('\\');
    }
}

/// <summary>Biến môi trường kiểu Winapp2 (%LocalAppData%...).</summary>
public static class Env
{
    public static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static readonly string Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    public static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static readonly string ProgramData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    public static readonly string WinDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    public static readonly string SystemDrive = Path.GetPathRoot(WinDir).TrimEnd('\\');
    public static readonly string ProgramFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    public static readonly string ProgramFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
    public static readonly string CommonPF = Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles);
    public static readonly string CommonPFX86 = Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86);
    public static readonly string Public = Environment.GetEnvironmentVariable("PUBLIC") ?? Path.Combine(SystemDrive + "\\", "Users", "Public");
    public static readonly string Temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\');
    public static readonly string LocalLow = Path.Combine(Profile, "AppData", "LocalLow");
    public static readonly string Documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    public static readonly string Downloads = Native.KnownFolder(new Guid("374DE290-123F-4565-9164-39C4925E467B")) ?? Path.Combine(Profile, "Downloads");

    public static string P(params string[] parts) => Path.Combine(parts);

    /// <summary>Mở rộng biến Winapp2. %ProgramFiles% cho ra cả 2 thư mục Program Files.</summary>
    public static List<string> ExpandWinapp(string s)
    {
        var list = new List<string> { s };
        list = Sub(list, "%ProgramFiles%", ProgramFiles, ProgramFilesX86);
        list = Sub(list, "%CommonProgramFiles%", CommonPF, CommonPFX86);
        var map = new (string, string)[]
        {
            ("%LocalAppData%", Local), ("%AppData%", Roaming), ("%UserProfile%", Profile),
            ("%ProgramData%", ProgramData), ("%AllUsersProfile%", ProgramData), ("%WinDir%", WinDir),
            ("%SystemRoot%", WinDir), ("%SystemDrive%", SystemDrive), ("%HomeDrive%", SystemDrive),
            ("%Public%", Public), ("%Temp%", Temp), ("%Tmp%", Temp), ("%LocalLowAppData%", LocalLow),
            ("%Documents%", Documents), ("%UserName%", Environment.UserName),
        };
        var result = new List<string>();
        foreach (var item in list)
        {
            var r = item;
            foreach (var (k, v) in map) r = r.Replace(k, v, StringComparison.OrdinalIgnoreCase);
            if (!r.Contains('%')) result.Add(r);
        }
        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    static List<string> Sub(List<string> src, string key, string a, string b)
    {
        var r = new List<string>();
        foreach (var s in src)
        {
            if (s.Contains(key, StringComparison.OrdinalIgnoreCase))
            {
                r.Add(s.Replace(key, a, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrEmpty(b) && !b.Equals(a, StringComparison.OrdinalIgnoreCase))
                    r.Add(s.Replace(key, b, StringComparison.OrdinalIgnoreCase));
            }
            else r.Add(s);
        }
        return r;
    }
}

/// <summary>Nhật ký ra file logs\*.log (mỗi phiên chạy ghi vào file riêng, tự giữ 50 file mới nhất).</summary>
public static class AppLog
{
    const int MaxLogFiles = 50;
    static readonly object Gate = new();
    static string _latestFile;

    public static string Start(string title)
    {
        Directory.CreateDirectory(AppPaths.Logs);
        PruneOldLogs();
        var file = Path.Combine(AppPaths.Logs, $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss}_{title}.log");
        _latestFile = file;
        Write(file, $"=== {title} — {DateTime.Now:dd/MM/yyyy HH:mm:ss} ===");
        return file;
    }

    public static void Write(string line) => Write(_latestFile, line);

    public static void Write(string file, string line)
    {
        if (file == null) return;
        lock (Gate) File.AppendAllText(file, line + Environment.NewLine, Encoding.UTF8);
    }

    static void PruneOldLogs()
    {
        try
        {
            var old = new DirectoryInfo(AppPaths.Logs).EnumerateFiles("*.log")
                .OrderByDescending(f => f.LastWriteTimeUtc).Skip(MaxLogFiles - 1).ToList();
            foreach (var f in old) try { f.Delete(); } catch { }
        }
        catch { }
    }
}

public static class Native
{
    [DllImport("shell32.dll")]
    static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint flags, IntPtr token, out IntPtr path);

    public static string KnownFolder(Guid id)
    {
        try
        {
            if (SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var p) != 0) return null;
            var s = Marshal.PtrToStringUni(p);
            Marshal.FreeCoTaskMem(p);
            return s;
        }
        catch { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHQueryRecycleBin(string root, ref SHQUERYRBINFO info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHEmptyRecycleBin(IntPtr hwnd, string root, uint flags);

    public static (long size, long count) RecycleBinInfo(string root)
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        return SHQueryRecycleBin(root, ref info) == 0 ? (info.i64Size, info.i64NumItems) : (0, 0);
    }

    public static bool EmptyRecycleBin(string root) => SHEmptyRecycleBin(IntPtr.Zero, root, 1 | 2 | 4) == 0;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetVolumeNameForVolumeMountPointW(string lpszVolumeMountPoint, StringBuilder lpszVolumeName, uint cchBufferLength);

    /// <summary>Dung lượng tối đa của Thùng rác trên ổ chứa đường dẫn (byte). 0 = ổ đang tắt Thùng rác; -1 = không rõ.</summary>
    public static long RecycleBinMaxBytes(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root) || root.Length < 2 || root[1] != ':') return -1;
            if (!root.EndsWith('\\')) root += "\\";
            var sb = new StringBuilder(128);
            if (!GetVolumeNameForVolumeMountPointW(root, sb, (uint)sb.Capacity)) return -1;
            var vol = sb.ToString();
            int a = vol.IndexOf('{'), b = vol.IndexOf('}');
            if (a < 0 || b <= a) return -1;
            var guid = vol[a..(b + 1)];
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\{guid}");
            if (key == null) return -1;
            if (key.GetValue("NukeOnDelete") is int nuke && nuke != 0) return 0;
            if (key.GetValue("MaxCapacity") is int cap) return unchecked((uint)cap) * 1024L * 1024L;
            return -1;
        }
        catch { return -1; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd; public uint wFunc; public string pFrom; public string pTo;
        public ushort fFlags; public bool fAnyOperationsAborted; public IntPtr hNameMappings; public string lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    /// <summary>Chuyển file/thư mục vào Thùng rác. Nếu không vào được Thùng rác (quá lớn) Windows sẽ hỏi lại, không xoá thẳng âm thầm.</summary>
    public static bool MoveToRecycleBin(IEnumerable<string> paths)
    {
        var from = string.Join("\0", paths) + "\0\0";
        var op = new SHFILEOPSTRUCT
        {
            wFunc = 3, // FO_DELETE
            pFrom = from,
            fFlags = 0x40 | 0x10 | 0x4000, // ALLOWUNDO | NOCONFIRMATION | WANTNUKEWARNING
        };
        return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr h);

    public static string ProcessPath(int pid)
    {
        var h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BY_HANDLE_FILE_INFORMATION
    {
        public uint Attr; public long Create, Access, Write; public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle h, out BY_HANDLE_FILE_INFORMATION info);

    /// <summary>Mã định danh vật lý của file (để nhận ra hardlink – cùng 1 file thật).</summary>
    public static string FileId(Microsoft.Win32.SafeHandles.SafeFileHandle h) =>
        GetFileInformationByHandle(h, out var i) ? $"{i.VolumeSerial:X}-{i.IndexHigh:X}-{i.IndexLow:X}" : null;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr ILCreateFromPathW(string pszPath);
    [DllImport("shell32.dll")]
    static extern void ILFree(IntPtr pidl);
    [DllImport("shell32.dll")]
    static extern int SHOpenFolderAndSelectItems(IntPtr pidlFolder, uint cidl, IntPtr apidl, uint dwFlags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr ShellExecuteW(IntPtr hwnd, string lpOperation, string lpFile, string lpParameters, string lpDirectory, int nShowCmd);

    public static void OpenFolder(string folderPath)
    {
        if (!string.IsNullOrWhiteSpace(folderPath) && Directory.Exists(folderPath))
            ShellExecuteW(IntPtr.Zero, "open", Path.GetFullPath(folderPath), null, null, 1);
    }

    public static void RevealInExplorer(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;
        var pidl = ILCreateFromPathW(Path.GetFullPath(filePath));
        if (pidl == IntPtr.Zero) return;
        try { SHOpenFolderAndSelectItems(pidl, 0, IntPtr.Zero, 0); }
        finally { ILFree(pidl); }
    }
}

/// <summary>Ảnh chụp các tiến trình đang chạy (tên + đường dẫn exe).</summary>
public sealed class ProcSnapshot
{
    public readonly List<(string Name, string Path)> Items = new();

    public static ProcSnapshot Take()
    {
        var s = new ProcSnapshot();
        foreach (var p in System.Diagnostics.Process.GetProcesses())
        {
            try { s.Items.Add((p.ProcessName, Native.ProcessPath(p.Id))); } catch { }
            p.Dispose();
        }
        return s;
    }

    public bool IsRunning(ProcGuard g) => Items.Any(i =>
        (g.Name == null || i.Name.Equals(g.Name, StringComparison.OrdinalIgnoreCase)) &&
        (g.PathHint == null || (i.Path?.Contains(g.PathHint, StringComparison.OrdinalIgnoreCase) ?? false)));
}

/// <summary>Điều kiện "app đang chạy thì không dọn".</summary>
public sealed class ProcGuard
{
    public string Name;      // tên tiến trình, không có .exe (null = bất kỳ)
    public string PathHint;  // đoạn đường dẫn exe phải chứa (null = bỏ qua)
    public string Display;   // tên hiển thị cho người dùng
    public ProcGuard(string name, string display, string pathHint = null) { Name = name; Display = display; PathHint = pathHint; }
}
