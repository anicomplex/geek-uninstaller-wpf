using System.Text;
using System.Text.RegularExpressions;
using PureUninstaller.Core.Models;

namespace PureUninstaller.Core.Services;

public sealed record UninstallCommand(CommandLine Command, InstallerType Type, bool IsSilent);

/// <summary>识别安装包类型并生成卸载命令，静默参数只在类型明确时才追加。</summary>
public static class UninstallCommandBuilder
{
    private static readonly Regex GuidPattern = new(@"\{[0-9A-Fa-f]{8}(-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12}\}", RegexOptions.Compiled);

    private static readonly Regex InnoUninstaller = new(@"^unins\d{3}\.exe$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static InstallerType Detect(InstalledApp app)
    {
        if (app.Kind == AppKind.Store) return InstallerType.Store;
        var cmd = CommandLine.Parse(app.UninstallString) ?? CommandLine.Parse(app.QuietUninstallString);
        if (cmd is null) return app.IsMsi ? InstallerType.Msi : InstallerType.Unknown;
        if (cmd.FileIs("msiexec.exe")) return InstallerType.Msi;

        var file = Compat.FileName(cmd.FileName);
        if (InnoUninstaller.IsMatch(file) || app.KeyName.EndsWith("_is1", StringComparison.OrdinalIgnoreCase)) return InstallerType.Inno;
        if (file.Equals("Update.exe", StringComparison.OrdinalIgnoreCase)
            && cmd.Arguments.Contains("--uninstall", StringComparison.OrdinalIgnoreCase)) return InstallerType.Squirrel;
        if (cmd.FileName.Contains("InstallShield Installation Information", StringComparison.OrdinalIgnoreCase)) return InstallerType.InstallShield;
        if (cmd.FileName.Contains(@"\Package Cache\", StringComparison.OrdinalIgnoreCase)) return InstallerType.WixBurn;
        if (app.IsMsi) return InstallerType.Msi;
        return FileContains(cmd.FileName, "Nullsoft.NSIS", "NullsoftInst") ? InstallerType.Nsis : InstallerType.Unknown;
    }

    /// <summary>生成卸载命令。<paramref name="silent"/> 为 true 但不支持静默时，退回普通卸载界面。</summary>
    public static UninstallCommand? Build(InstalledApp app, bool silent)
    {
        var type = Detect(app);
        var normal = CommandLine.Parse(app.UninstallString);

        if (type == InstallerType.Msi)
        {
            var source = $"{app.UninstallString} {app.KeyName}";
            var code = GuidPattern.Match(source);
            if (code.Success)
            {
                var msiexec = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
                // 很多 MSI 写的是 /I{GUID}（打开修改界面），这里统一改为真正的卸载 /X。
                return new UninstallCommand(new CommandLine(msiexec, $"/X{code.Value}{(silent ? " /qn /norestart" : "")}"), type, silent);
            }
        }

        if (silent)
        {
            if (CommandLine.Parse(app.QuietUninstallString) is { } quiet) return new UninstallCommand(quiet, type, true);
            if (normal is not null && SilentArguments(type) is { } extra)
                return new UninstallCommand(normal with { Arguments = Append(normal.Arguments, extra) }, type, true);
        }

        normal ??= CommandLine.Parse(app.QuietUninstallString);
        return normal is null ? null : new UninstallCommand(normal, type, false);
    }

    /// <summary>自带的卸载程序是否已经丢失（或根本没有登记卸载命令）。</summary>
    public static bool IsUninstallerMissing(InstalledApp app)
    {
        if (app.Kind == AppKind.Store) return false;
        var file = Build(app, silent: false)?.Command.FileName;
        return file is null || Compat.IsPathFullyQualified(file) && !File.Exists(file);
    }

    public static bool SupportsSilent(InstalledApp app) =>
        app.Kind == AppKind.Store || Build(app, silent: true) is { IsSilent: true };

    private static string[]? SilentArguments(InstallerType type) => type switch
    {
        InstallerType.Inno => ["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART"],
        InstallerType.Nsis => ["/S"],
        InstallerType.WixBurn => ["/quiet", "/norestart"],
        InstallerType.Squirrel => ["-s"],
        _ => null,
    };

    private static string Append(string current, string[] extra)
    {
        var existing = current.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var missing = extra.Where(e => !existing.Contains(e, StringComparer.OrdinalIgnoreCase));
        return string.Join(" ", new[] { current }.Concat(missing)).Trim();
    }

    private static bool FileContains(string path, params string[] markers)
    {
        try
        {
            if (!File.Exists(path)) return false;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[(int)Math.Min(stream.Length, 4 * 1024 * 1024)];
            for (int read, at = 0; at < buffer.Length && (read = stream.Read(buffer, at, buffer.Length - at)) > 0;) at += read;
            return markers.Any(m => buffer.IndexOf(Encoding.ASCII.GetBytes(m)) >= 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
