using Microsoft.Win32;

namespace CleanWindows.Core;

public sealed class Winapp2Entry
{
    public string Name, Section, LangSecRef, Warning;
    public List<string> Detect = new(), DetectFile = new(), FileKeys = new(), ExcludeKeys = new();
}

/// <summary>
/// Đọc kho luật cộng đồng Winapp2.ini (https://github.com/MoscaDotTo/Winapp2, giấy phép CC BY-SA 4.0).
/// Luật Winapp2 luôn để mức "Cân nhắc" (không tick sẵn). Luật đụng tới dữ liệu cá nhân bị ẩn hẳn.
/// </summary>
public static class Winapp2
{
    public static string Version;
    public static int EntryCount;

    // Tên luật có các từ này = dữ liệu cá nhân/cài đặt -> ẩn
    static readonly string[] PersonalWords =
    {
        "Cookie", "Password", "Session", "History", "Autofill", "Sync", "Preference", "Setting", "Bookmark", "Pinned",
        "Web Storage", "DRM", "Default App", "Login", "Credential", "Saved", "Extension", "Progressive Web", "Storage Quota",
        "Form Data", "Form History", "Recent", "MRU", "Jump List", "Most Used", "Account", "Profile", "Config", "Backup", "Save", "Wallet",
        "Key", "Certificate", "Licen", "Token", "Notes", "Mail", "Message", "Chat", "Database", "Download History",
        "Favorite", "Playlist", "Library", "Project", "Template", "Dictionary", "Workspace",
        "Unsaved", "AutoSave", "Taskbar", "Jump", "Restore", "Permission", "Burning", "Draft", "Clipboard",
        "Windows PowerShell", "Download Manager",
    };

    static readonly Dictionary<string, string> LangSec = new()
    {
        ["3021"] = "Ứng dụng", ["3022"] = "Internet", ["3023"] = "Đa phương tiện", ["3024"] = "Tiện ích", ["3025"] = "Windows",
        ["3026"] = "Firefox", ["3027"] = "Opera", ["3028"] = "Safari", ["3029"] = "Google Chrome", ["3030"] = "Thunderbird",
        ["3031"] = "Windows Store",
    };

    public static List<Winapp2Entry> Parse(string path)
    {
        var list = new List<Winapp2Entry>();
        Version = null;
        Winapp2Entry cur = null;
        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith(';'))
            {
                if (Version == null && line.StartsWith("; Version:", StringComparison.OrdinalIgnoreCase)) Version = line.Substring(10).Trim();
                continue;
            }
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                cur = new Winapp2Entry { Name = line[1..^1].Trim() };
                if (cur.Name.EndsWith(" *")) cur.Name = cur.Name[..^2].Trim();
                list.Add(cur);
                continue;
            }
            if (cur == null) continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var val = line[(eq + 1)..].Trim();
            var k = key.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
            switch (k.ToLowerInvariant())
            {
                case "detect": cur.Detect.Add(val); break;
                case "detectfile": cur.DetectFile.Add(val); break;
                case "filekey": cur.FileKeys.Add(val); break;
                case "excludekey": cur.ExcludeKeys.Add(val); break;
                case "section": cur.Section = val; break;
                case "langsecref": cur.LangSecRef = val; break;
                case "warning": cur.Warning = val; break;
            }
        }
        EntryCount = list.Count;
        return list;
    }

    static bool RegKeyExists(string spec)
    {
        var path = spec.Split('|')[0].Trim();
        int slash = path.IndexOf('\\');
        var hive = (slash < 0 ? path : path[..slash]).ToUpperInvariant();
        var sub = slash < 0 ? "" : path[(slash + 1)..];
        var hives = hive switch
        {
            "HKCU" or "HKEY_CURRENT_USER" => new[] { RegistryHive.CurrentUser },
            "HKLM" or "HKEY_LOCAL_MACHINE" => new[] { RegistryHive.LocalMachine },
            "HKCR" or "HKEY_CLASSES_ROOT" => new[] { RegistryHive.ClassesRoot },
            "HKU" or "HKEY_USERS" => new[] { RegistryHive.Users },
            _ => Array.Empty<RegistryHive>(),
        };
        foreach (var h in hives)
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var bk = RegistryKey.OpenBaseKey(h, view);
                using var key = bk.OpenSubKey(sub);
                if (key != null) return true;
            }
            catch { }
        }
        return false;
    }

    static bool IsDetected(Winapp2Entry e)
    {
        if (e.Detect.Count == 0 && e.DetectFile.Count == 0) return true;
        if (e.Detect.Any(RegKeyExists)) return true;
        foreach (var df in e.DetectFile)
            foreach (var p in Env.ExpandWinapp(df))
                if (PathGlob.Entries(p).Count > 0) return true;
        return false;
    }

    static string[] SplitPatterns(string s)
    {
        var parts = s.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0 || parts.Any(p => p == "*" || p == "*.*")) return null;
        return parts;
    }

    static List<ExcludeRule> BuildExcludes(Winapp2Entry e)
    {
        var list = new List<ExcludeRule>();
        foreach (var ex in e.ExcludeKeys)
        {
            var parts = ex.Split('|');
            if (parts.Length < 2) continue;
            var kind = parts[0].Trim().ToUpperInvariant();
            if (kind != "FILE" && kind != "PATH") continue;
            var pats = parts.Length > 2 ? SplitPatterns(parts[2]) : null;
            foreach (var exp in Env.ExpandWinapp(parts[1]))
                foreach (var d in PathGlob.Dirs(exp))
                    list.Add(new ExcludeRule { Dir = d.TrimEnd('\\'), Recursive = kind == "PATH", Patterns = pats });
        }
        return list;
    }

    public static bool IsPersonal(Winapp2Entry e) =>
        PersonalWords.Any(w => e.Name.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>Tạo các mục dọn từ Winapp2 cho những phần mềm có trên máy.</summary>
    public static List<CleanItem> Build(string iniPath, out int detected, out int hiddenPersonal)
    {
        detected = 0; hiddenPersonal = 0;
        var items = new List<CleanItem>();
        if (!File.Exists(iniPath)) return items;
        var entries = Parse(iniPath).Where(e => e.FileKeys.Count > 0).ToList();
        int det = 0, hid = 0;
        var bag = new System.Collections.Concurrent.ConcurrentBag<CleanItem>();
        Parallel.ForEach(entries, new ParallelOptions { MaxDegreeOfParallelism = 4 }, e =>
        {
            if (!IsDetected(e)) return;
            Interlocked.Increment(ref det);
            if (IsPersonal(e)) { Interlocked.Increment(ref hid); return; }
            var excludes = BuildExcludes(e);
            var item = new CleanItem
            {
                Id = "winapp2:" + e.Name,
                Name = e.Name,
                Group = "Winapp2 · " + (e.Section ?? (e.LangSecRef != null && LangSec.TryGetValue(e.LangSecRef, out var g) ? g : "Khác")),
                Level = Level.Consider,
                Source = "Winapp2",
                Note = "Luật cộng đồng Winapp2 (CCleaner/BleachBit cùng dùng). Bấm \"Xem trước\" để thấy thư mục sẽ dọn." +
                       (e.Warning != null ? $"\nLưu ý gốc: {e.Warning}" : ""),
            };
            foreach (var fk in e.FileKeys)
            {
                var parts = fk.Split('|');
                var pats = parts.Length > 1 ? SplitPatterns(parts[1]) : null;
                var flag = parts.Length > 2 ? parts[2].Trim().ToUpperInvariant() : "";
                if (flag.Contains("CHECKSUM", StringComparison.Ordinal)) continue;
                foreach (var exp in Env.ExpandWinapp(parts[0]))
                foreach (var d in PathGlob.Dirs(exp))
                {
                    item.Targets.Add(new Target
                    {
                        Path = d, IsDir = true,
                        Recurse = flag is "RECURSE" or "REMOVESELF",
                        RemoveSubdirs = flag == "REMOVESELF",
                        RemoveSelf = flag == "REMOVESELF",
                        Patterns = pats,
                        Excludes = excludes.Count > 0 ? excludes : null,
                    });
                }
            }
            if (item.Targets.Count > 0) bag.Add(item);
        });
        detected = det; hiddenPersonal = hid;
        items.AddRange(bag);
        return items;
    }
}

/// <summary>Chạy lệnh ngoài và đẩy từng dòng output ra log.</summary>
public static class Shell
{
    public static async Task<int> RunAsync(string exe, string args, Action<string> log, CancellationToken ct = default)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        using var p = new System.Diagnostics.Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log?.Invoke(e.Data.TrimEnd()); };
        p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log?.Invoke(e.Data.TrimEnd()); };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { try { p.Kill(entireProcessTree: true); } catch { } throw; }
        return p.ExitCode;
    }

    public static async Task<int> RunArgsAsync(string exe, IEnumerable<string> argList, Action<string> log, CancellationToken ct = default)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        foreach (var a in argList) psi.ArgumentList.Add(a);
        using var p = new System.Diagnostics.Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log?.Invoke(e.Data.TrimEnd()); };
        p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log?.Invoke(e.Data.TrimEnd()); };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { try { p.Kill(entireProcessTree: true); } catch { } throw; }
        return p.ExitCode;
    }

    public static async Task<string> CaptureAsync(string exe, string args, CancellationToken ct = default)
    {
        var sb = new System.Text.StringBuilder();
        await RunAsync(exe, args, l => { lock (sb) sb.AppendLine(l); }, ct);
        return sb.ToString();
    }

    public static async Task<string> CaptureArgsAsync(string exe, IEnumerable<string> argList, CancellationToken ct = default)
    {
        var sb = new System.Text.StringBuilder();
        await RunArgsAsync(exe, argList, l => { lock (sb) sb.AppendLine(l); }, ct);
        return sb.ToString();
    }

    public static async Task<bool> ServiceAsync(string action, string name, Action<string> log)
    {
        // action: stop | start
        var cmd = action == "stop"
            ? $"-NoProfile -Command \"Stop-Service -Name '{name}' -Force -ErrorAction Stop\""
            : $"-NoProfile -Command \"Start-Service -Name '{name}' -ErrorAction Stop\"";
        var code = await RunAsync("powershell.exe", cmd, log);
        return code == 0;
    }
}
