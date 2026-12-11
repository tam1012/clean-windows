namespace CleanWindows.Core;

/// <summary>
/// Hàng rào an toàn cuối cùng: dù luật nào yêu cầu, các vùng ở đây KHÔNG bao giờ bị xoá.
/// </summary>
public static class Safety
{
    static readonly StringComparison OIC = StringComparison.OrdinalIgnoreCase;

    // Cấm xoá bất cứ thứ gì nằm trong các cây thư mục này
    static readonly List<string> BlockedTrees = new();
    // Cấm xoá chính thư mục này (và cấm xoá cả cụm thư mục cha chứa nó)
    static readonly HashSet<string> BlockedExact = new(StringComparer.OrdinalIgnoreCase);
    // Thư mục "chứa app": không xoá nguyên một thư mục con trực tiếp (chỉ xoá nội dung bên trong)
    static readonly HashSet<string> Containers = new(StringComparer.OrdinalIgnoreCase);
    // Trong C:\Windows chỉ được đụng các chỗ này
    static readonly List<string> WinAllow = new();

    // Dữ liệu trình duyệt quan trọng (nằm sau thư mục "User Data")
    static readonly HashSet<string> BrowserCritical = new(StringComparer.OrdinalIgnoreCase)
    {
        "Login Data", "Login Data-journal", "Login Data For Account", "Login Data For Account-journal",
        "Cookies", "Cookies-journal", "Web Data", "Web Data-journal", "Account Web Data", "Bookmarks", "Bookmarks.bak",
        "History", "History-journal", "Preferences", "Secure Preferences", "Local State", "Local Storage",
        "IndexedDB", "Session Storage", "Sessions", "Extension State", "Extensions", "Extension Rules",
        "Extension Scripts", "Local Extension Settings", "Sync Extension Settings", "Sync Data", "Favicons",
        "Top Sites", "Network", "databases", "WebStorage", "Affiliation Database", "Trust Tokens", "Wallet",
        "Visited Links", "Shortcuts", "Login Data For Account", "Extension Cookies", "Safe Browsing Cookies",
    };

    // Tên file quan trọng ở bất cứ đâu
    static readonly HashSet<string> CriticalFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "logins.json", "key4.db", "key3.db", "places.sqlite", "cookies.sqlite", "formhistory.sqlite",
        "cert9.db", "prefs.js", "sessionstore.jsonlz4", "NTUSER.DAT", "UsrClass.dat", "pagefile.sys",
        "hiberfil.sys", "swapfile.sys",
    };

    static Safety()
    {
        string sd = Env.SystemDrive + "\\";
        void Tree(string p) { if (!string.IsNullOrEmpty(p)) BlockedTrees.Add(N(p)); }
        void Exact(string p) { if (!string.IsNullOrEmpty(p)) BlockedExact.Add(N(p)); }

        foreach (var f in new[] { Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments,
                     Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos,
                     Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.Favorites,
                     Environment.SpecialFolder.CommonDesktopDirectory, Environment.SpecialFolder.CommonDocuments,
                     Environment.SpecialFolder.StartMenu, Environment.SpecialFolder.CommonStartMenu })
            Tree(Environment.GetFolderPath(f));
        Tree(Env.Downloads);
        foreach (var n in new[] { "Desktop", "Documents", "Downloads", "Pictures", "Videos", "Music", "Favorites",
                     "Saved Games", "Contacts", "Links", "Searches", "3D Objects", ".ssh", ".gnupg", ".aws",
                     ".azure", ".kube", ".docker", ".git", ".gitconfig" })
            Tree(Path.Combine(Env.Profile, n));
        try
        {
            foreach (var d in Directory.EnumerateDirectories(Env.Profile, "OneDrive*")) Tree(d);
        }
        catch { }
        Tree(Path.Combine(Env.Roaming, "Microsoft", "Credentials"));
        Tree(Path.Combine(Env.Roaming, "Microsoft", "Protect"));
        Tree(Path.Combine(Env.Roaming, "Microsoft", "SystemCertificates"));
        Tree(Path.Combine(Env.Roaming, "Microsoft", "Crypto"));
        Tree(Path.Combine(Env.Local, "Microsoft", "Credentials"));
        Tree(Path.Combine(Env.Local, "Microsoft", "Vault"));
        Tree(Path.Combine(Env.ProgramFiles, "WindowsApps"));
        Tree(Path.Combine(Env.ProgramData, "Package Cache"));
        Tree(Path.Combine(Env.ProgramData, "Microsoft", "Crypto"));
        Tree(Path.Combine(Env.ProgramData, "Microsoft", "Search"));
        Tree(Path.Combine(Env.ProgramData, "Microsoft", "Windows Defender"));
        Tree(Path.Combine(Env.ProgramData, "Kaspersky Lab"));
        // Bản nháp chưa lưu / dữ liệu làm việc của các app (luật Winapp2 có đụng tới)
        foreach (var p in new[]
                 {
                     Path.Combine(Env.Roaming, "Microsoft", "Windows", "PowerShell", "PSReadLine"),
                     Path.Combine(Env.Roaming, "Microsoft", "Windows", "Recent"),
                     Path.Combine(Env.Roaming, "Microsoft", "Word"), Path.Combine(Env.Roaming, "Microsoft", "Excel"),
                     Path.Combine(Env.Roaming, "Microsoft", "PowerPoint"), Path.Combine(Env.Roaming, "Microsoft", "Templates"),
                     Path.Combine(Env.Roaming, "Microsoft", "Signatures"), Path.Combine(Env.Roaming, "Microsoft", "Sticky Notes"),
                     Path.Combine(Env.Roaming, "Microsoft", "Office", "UnsavedFiles"),
                     Path.Combine(Env.Local, "Microsoft", "Office", "UnsavedFiles"),
                     Path.Combine(Env.Local, "Microsoft", "Windows", "INetCookies"),
                     Path.Combine(Env.Local, "Microsoft", "Windows", "WebCache"),
                     Path.Combine(Env.Roaming, "Notepad++", "backup"), Path.Combine(Env.Roaming, "IDM", "DwnlData"),
                 })
            Tree(p);
        foreach (var g in new[] { Path.Combine(Env.Local, "Microsoft_Corporation", "PowerShell_ISE.exe_*"),
                     Path.Combine(Env.Local, "Packages", "Microsoft.MicrosoftStickyNotes_*") })
            foreach (var d in PathGlob.Dirs(g)) Tree(d);
        Tree(Path.Combine(sd, "System Volume Information"));
        Tree(Path.Combine(sd, "$Recycle.Bin"));
        Tree(Path.Combine(sd, "Recovery"));
        Tree(Path.Combine(sd, "Boot"));
        Tree(AppPaths.Root);

        foreach (var p in new[] { sd, Env.WinDir, Path.Combine(sd, "Users"), Env.Profile, Path.Combine(Env.Profile, "AppData"),
                     Env.Local, Env.Roaming, Env.LocalLow, Env.ProgramData, Path.Combine(Env.ProgramData, "Microsoft"),
                     Path.Combine(Env.ProgramData, "Microsoft", "Windows"), Env.ProgramFiles, Env.ProgramFilesX86,
                     Env.CommonPF, Env.CommonPFX86, Env.Public, Path.Combine(Env.Local, "Microsoft"),
                     Path.Combine(Env.Roaming, "Microsoft"), Path.Combine(Env.Local, "Microsoft", "Windows"),
                     Path.Combine(Env.Roaming, "Microsoft", "Windows"), Path.Combine(Env.Local, "Programs"),
                     Path.Combine(Env.Local, "Packages"), Env.Temp, Path.Combine(Env.WinDir, "Temp") })
            Exact(p);

        foreach (var p in new[] { sd, Env.Profile, Env.Local, Env.Roaming, Env.LocalLow, Env.ProgramData,
                     Env.ProgramFiles, Env.ProgramFilesX86, Env.CommonPF, Env.CommonPFX86, Env.Public,
                     Path.Combine(Env.Local, "Programs"), Path.Combine(Env.Local, "Packages") })
            if (!string.IsNullOrEmpty(p)) Containers.Add(N(p));

        foreach (var n in new[] { "Temp", @"SoftwareDistribution\Download", "Logs", "Minidump", "MEMORY.DMP",
                     "LiveKernelReports", "Debug" })
            WinAllow.Add(N(Path.Combine(Env.WinDir, n)));
    }

    public static string N(string p)
    {
        try { return Path.GetFullPath(p).TrimEnd('\\'); } catch { return null; }
    }

    static bool Under(string p, string root) =>
        p.Equals(root, OIC) || p.StartsWith(root + "\\", OIC);

    static bool StrictlyUnder(string p, string root) => p.StartsWith(root + "\\", OIC);

    /// <summary>Trong thư mục Temp, file mới (dưới 24 giờ) luôn được giữ, bất kể luật nào.</summary>
    public static bool InTemp(string path)
    {
        var n = N(path);
        return n != null && (Under(n, N(Env.Temp)) || Under(n, N(Path.Combine(Env.WinDir, "Temp"))));
    }

    /// <summary>Thư mục cha có phải "thư mục chứa app" không (để hạ cấp xoá cả thư mục thành chỉ xoá nội dung).</summary>
    public static bool ParentIsContainer(string path)
    {
        var n = N(path);
        var parent = n == null ? null : Path.GetDirectoryName(n);
        return parent != null && Containers.Contains(parent.TrimEnd('\\'));
    }

    /// <summary>Có được phép xoá đường dẫn này không. isDir+removeSelf = xoá cả thư mục.</summary>
    public static bool CanDelete(string path, bool isDir, bool removeSelf, out string reason)
    {
        reason = null;
        var n = N(path);
        if (n == null || n.Length <= 3 || !Path.IsPathRooted(n)) { reason = "đường dẫn không hợp lệ"; return false; }
        int depth = n.Substring(3).Split('\\', StringSplitOptions.RemoveEmptyEntries).Length;
        if (depth < 2) { reason = "quá gần gốc ổ đĩa"; return false; }
        if (IsCriticalName(n)) { reason = "dữ liệu đăng nhập/cài đặt hoặc file hệ thống quan trọng"; return false; }
        if (Under(n, Env.WinDir) && !WinAllow.Any(a => Under(n, a))) { reason = "thư mục lõi Windows"; return false; }
        foreach (var t in BlockedTrees)
            if (Under(n, t)) { reason = "thư mục cá nhân/hệ thống được bảo vệ"; return false; }
        if (isDir)
        {
            if (removeSelf && BlockedExact.Contains(n)) { reason = "thư mục hệ thống quan trọng"; return false; }
            foreach (var t in BlockedTrees)
                if (StrictlyUnder(t, n)) { reason = "bên trong có thư mục được bảo vệ"; return false; }
            foreach (var t in BlockedExact)
                if (StrictlyUnder(t, n)) { reason = "bên trong có thư mục hệ thống quan trọng"; return false; }
            if (removeSelf && ParentIsContainer(n)) { reason = "không xoá nguyên thư mục của một ứng dụng"; return false; }
        }
        return true;
    }

    /// <summary>Tên file/thư mục quan trọng (mật khẩu, cookie, bookmark, .git...). Dùng cả khi đang duyệt đệ quy.</summary>
    public static bool IsCriticalName(string fullPath)
    {
        var segs = fullPath.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Length == 0) return false;
        if (CriticalFiles.Contains(segs[^1])) return true;
        bool afterUserData = false;
        for (int i = 0; i < segs.Length; i++)
        {
            var s = segs[i];
            if (s.Equals(".git", OIC)) return true;
            if (afterUserData && BrowserCritical.Contains(s)) return true;
            if (s.Equals("User Data", OIC) || s.Equals("antigravity-browser-profile", OIC) || s.Equals("EBWebView", OIC)) afterUserData = true;
            // Profile Chromium/WebView2 ở chỗ bất kỳ: thư mục cha có Preferences hoặc Local State
            if (i > 0 && (BrowserCritical.Contains(s) || s.EndsWith("-journal", OIC)) && LooksLikeChromiumProfile(segs, i))
                return true;
        }
        return false;
    }

    static bool LooksLikeChromiumProfile(string[] segs, int childIndex)
    {
        var parent = string.Join("\\", segs, 0, childIndex);
        if (parent.EndsWith(':')) return false;
        try
        {
            return File.Exists(parent + "\\Preferences") || File.Exists(parent + "\\Local State");
        }
        catch { return false; }
    }

    /// <summary>Cho phép chuyển vào Thùng rác (dùng cho tab Thư mục lớn / File trùng lặp).</summary>
    public static bool CanRecycle(string path, out string reason)
    {
        reason = null;
        var n = N(path);
        if (n == null || n.Length <= 3) { reason = "gốc ổ đĩa"; return false; }
        int depth = n.Substring(3).Split('\\', StringSplitOptions.RemoveEmptyEntries).Length;
        if (depth < 2) { reason = "quá gần gốc ổ đĩa"; return false; }
        if (CriticalFiles.Contains(Path.GetFileName(n))) { reason = "file hệ thống"; return false; }
        foreach (var root in new[] { Env.WinDir, Env.ProgramFiles, Env.ProgramFilesX86, Env.ProgramData,
                     Path.Combine(Env.SystemDrive + "\\", "System Volume Information"),
                     Path.Combine(Env.SystemDrive + "\\", "$Recycle.Bin"), Path.Combine(Env.SystemDrive + "\\", "Recovery"),
                     AppPaths.Root })
            if (!string.IsNullOrEmpty(root) && Under(n, N(root))) { reason = "thư mục hệ thống/phần mềm — hãy gỡ phần mềm đúng cách"; return false; }
        if (BlockedExact.Contains(n)) { reason = "thư mục quan trọng"; return false; }
        foreach (var t in BlockedTrees)
            if (n.Equals(t, OIC)) { reason = "thư mục cá nhân gốc"; return false; }
        foreach (var t in BlockedExact.Concat(BlockedTrees))
            if (StrictlyUnder(t, n)) { reason = "bên trong có thư mục quan trọng"; return false; }
        return true;
    }

    static readonly string[] PersonalDirs = { "Desktop", "Documents", "Pictures", "Music", "Videos" };
    static readonly string[] CloudPrefixes = { "OneDrive", "Dropbox", "Google Drive", "iCloudDrive", "iCloud Drive" };

    /// <summary>Cảnh báo ngữ cảnh trước khi xoá tay (vẫn cho phép nhưng nhắc rõ rủi ro).</summary>
    public static string ManualDeleteWarning(string path)
    {
        var n = N(path);
        if (n == null) return null;
        var name = Path.GetFileName(n);
        if (name.Equals(".git", OIC) || (Directory.Exists(n) && Directory.Exists(Path.Combine(n, ".git"))))
            return "Kho mã nguồn (.git): xoá sẽ mất code và lịch sử chưa đẩy lên Git.";
        if (IsCriticalName(n) ||
            name.Equals("User Data", OIC) || name.Equals("antigravity-browser-profile", OIC) ||
            (Directory.Exists(n) && (File.Exists(Path.Combine(n, "Preferences")) || File.Exists(Path.Combine(n, "Local State")))))
            return "Hồ sơ trình duyệt: có thể mất mật khẩu, cookie, dấu trang, lịch sử.";

        var prof = N(Env.Profile);
        if (prof != null && StrictlyUnder(n, prof))
        {
            var rel = n.Substring(prof.Length + 1);
            var top = rel.Split('\\', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            if (CloudPrefixes.Any(c => top.StartsWith(c, OIC)))
                return "Thư mục đồng bộ đám mây: xoá ở đây có thể xoá luôn bản trên mây.";
            if (PersonalDirs.Any(d => top.Equals(d, OIC)))
                return "Dữ liệu cá nhân (tài liệu, ảnh, video…). Hãy kiểm tra kỹ trước khi xoá.";
        }
        else if (prof != null)
        {
            var usersDir = Path.GetDirectoryName(prof);
            if (!string.IsNullOrEmpty(usersDir) && StrictlyUnder(n, usersDir))
                return "Dữ liệu của tài khoản Windows khác trên máy.";
        }

        foreach (var appRoot in new[] { Env.Local, Env.Roaming, Env.LocalLow })
        {
            var an = N(appRoot);
            if (an != null && StrictlyUnder(n, an))
                return "Dữ liệu ứng dụng trong AppData: app liên quan có thể mất cài đặt, đăng nhập hoặc báo lỗi.";
        }
        return null;
    }
}
