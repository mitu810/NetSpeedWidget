using System;
using System.IO;

namespace NetSpeedWidget.Services;

public static class AppPaths
{
    /// <summary>获取用户实际启动的 EXE 目录，单文件依赖解压目录不作为配置位置。</summary>
    public static string ExecutableDirectory => Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;

    /// <summary>安装版与便携版默认使用实际 EXE 目录；若安装到受保护目录（如 Program Files），回退到 LocalAppData。</summary>
    public static string DataDirectory
    {
        get
        {
            var executableDir = ExecutableDirectory;
            if (File.Exists(Path.Combine(executableDir, "installed.marker")))
            {
                var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                if ((!string.IsNullOrEmpty(programFiles) && executableDir.StartsWith(programFiles, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrEmpty(programFilesX86) && executableDir.StartsWith(programFilesX86, StringComparison.OrdinalIgnoreCase)))
                {
                    return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetSpeedWidget");
                }
            }
            return executableDir;
        }
    }
    public static string CacheDirectory => Path.Combine(DataDirectory, "cache");

    /// <summary>仅在新位置没有配置时复制旧安装版配置，保留原件供回退。</summary>
    public static void MigrateLegacySettings(string target, string legacy)
    {
        var destination = Path.Combine(target, "settings.json");
        var source = Path.Combine(legacy, "settings.json");
        if (!File.Exists(destination) && File.Exists(source)) File.Copy(source, destination, false);
    }
}
