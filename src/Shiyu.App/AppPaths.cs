using System.IO;

namespace Shiyu.App;

/// <summary>本机数据路径：默认 %LOCALAPPDATA%\Shiyu，可用环境变量 SHIYU_DATA_DIR 覆盖（便于测试与便携运行）。</summary>
public static class AppPaths
{
    public static string DataDirectory
    {
        get
        {
            var custom = Environment.GetEnvironmentVariable("SHIYU_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(custom)) return custom!;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Shiyu");
        }
    }

    public static string DbPath => Path.Combine(DataDirectory, "shiyu.db");
    public static string LogDirectory => Path.Combine(DataDirectory, "logs");
    public static string BackupDirectory => Path.Combine(DataDirectory, "backups");
}
