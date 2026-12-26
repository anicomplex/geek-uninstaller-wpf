namespace PureUninstaller.Core.Services;

/// <summary>本机的关键目录。单独抽出来，便于测试时替换。</summary>
public sealed class SystemLayout
{
    public required string Windows { get; init; }
    public required string ProgramFiles { get; init; }
    public required string ProgramFilesX86 { get; init; }
    public required string ProgramData { get; init; }
    public required string UserProfile { get; init; }
    public required string Roaming { get; init; }
    public required string Local { get; init; }
    public required string UserStartMenu { get; init; }
    public required string CommonStartMenu { get; init; }
    public required string UserDesktop { get; init; }
    public required string CommonDesktop { get; init; }
    /// <summary>其他磁盘上的 Program Files，很多人把软件装在 D 盘。</summary>
    public IReadOnlyList<string> ExtraProgramFiles { get; init; } = [];
    public IReadOnlyList<string> OtherProtected { get; init; } = [];

    public string LocalLow => Path.Combine(UserProfile, "AppData", "LocalLow");
    public string LocalPrograms => Path.Combine(Local, "Programs");
    public string TasksFolder => Path.Combine(Windows, "System32", "Tasks");

    /// <summary>所有磁盘上的 Program Files 目录。</summary>
    public IEnumerable<string> ProgramRoots => new[] { ProgramFiles, ProgramFilesX86 }.Concat(ExtraProgramFiles).Distinct(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<string> StartMenus => new[] { UserStartMenu, CommonStartMenu }.Where(p => p.Length > 0);
    public IEnumerable<string> Desktops => new[] { UserDesktop, CommonDesktop }.Where(p => p.Length > 0);

    /// <summary>程序安装与数据目录的根，残留扫描只在这些目录下的前两层查找。</summary>
    public IEnumerable<string> ApplicationRoots => ProgramRoots.Concat(ProgramRoots.Select(p => Path.Combine(p, "Common Files")))
        .Concat([ProgramData, Roaming, Local, LocalLow, LocalPrograms]).Distinct(StringComparer.OrdinalIgnoreCase);

    public static SystemLayout Current { get; } = Create();

    private static SystemLayout Create()
    {
        static string F(Environment.SpecialFolder f) =>
            Environment.GetFolderPath(f, Environment.SpecialFolderOption.DoNotVerify);

        var others = new[]
        {
            Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures,
            Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyVideos,
            Environment.SpecialFolder.CommonDocuments, Environment.SpecialFolder.CommonPictures,
            Environment.SpecialFolder.CommonMusic, Environment.SpecialFolder.CommonVideos,
            Environment.SpecialFolder.Startup, Environment.SpecialFolder.CommonStartup,
            Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms,
            Environment.SpecialFolder.Favorites, Environment.SpecialFolder.SendTo,
            Environment.SpecialFolder.Recent, Environment.SpecialFolder.Templates,
            Environment.SpecialFolder.Fonts,
        }.Select(F).ToList();

        var profile = F(Environment.SpecialFolder.UserProfile);
        others.AddRange(new[] { "Downloads", "OneDrive", "Contacts", "Links", "Saved Games", "Searches", "Documents", "Pictures", "Music", "Videos", "Desktop" }
            .Select(n => Path.Combine(profile, n)));
        if (Environment.GetEnvironmentVariable("OneDrive") is { Length: > 0 } oneDrive) others.Add(oneDrive);
        if (Environment.GetEnvironmentVariable("PUBLIC") is { Length: > 0 } pub) others.Add(pub);

        var programFiles = F(Environment.SpecialFolder.ProgramFiles);
        var x86 = F(Environment.SpecialFolder.ProgramFilesX86);
        return new SystemLayout
        {
            Windows = F(Environment.SpecialFolder.Windows),
            ProgramFiles = programFiles,
            ProgramFilesX86 = x86.Length > 0 ? x86 : programFiles,
            ExtraProgramFiles = FindExtraProgramFiles(programFiles),
            ProgramData = F(Environment.SpecialFolder.CommonApplicationData),
            UserProfile = profile,
            Roaming = F(Environment.SpecialFolder.ApplicationData),
            Local = F(Environment.SpecialFolder.LocalApplicationData),
            UserStartMenu = F(Environment.SpecialFolder.StartMenu),
            CommonStartMenu = F(Environment.SpecialFolder.CommonStartMenu),
            UserDesktop = F(Environment.SpecialFolder.DesktopDirectory),
            CommonDesktop = F(Environment.SpecialFolder.CommonDesktopDirectory),
            OtherProtected = others.Where(p => p.Length > 0).Append(Path.GetTempPath()).ToList(),
        };
    }

    private static List<string> FindExtraProgramFiles(string programFiles)
    {
        var result = new List<string>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady || PathUtil.SameOrInside(programFiles, drive.Name)) continue;
                // 装着另一套 Windows 的磁盘，里面的程序属于那个系统，不能动。
                if (Directory.Exists(Path.Combine(drive.Name, "Windows", "System32"))) continue;
                result.AddRange(new[] { "Program Files", "Program Files (x86)" }.Select(n => Path.Combine(drive.Name, n)).Where(Directory.Exists));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* 读不到的磁盘跳过 */ }
        }
        return result;
    }
}
