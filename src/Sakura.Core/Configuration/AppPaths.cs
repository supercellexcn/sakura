using System;
using System.IO;
using System.Text;

namespace Sakura.Core.Configuration
{
    /// <summary>应用数据目录：配置、日志、缓存全部落在 %LOCALAPPDATA%\sakura 下，不碰注册表。</summary>
    public static class AppPaths
    {
        public static string BaseDirectory
        {
            get
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(local)) local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "Local");
                return Path.Combine(local, "sakura");
            }
        }

        public static string ConfigFile => Path.Combine(BaseDirectory, "config.json");
        public static string CacheDirectory => Path.Combine(BaseDirectory, "cache");
        public static string ImageHashCacheFile => Path.Combine(CacheDirectory, "image_hashes.json");
        public static string DefaultLogDirectory => Path.Combine(BaseDirectory, "logs");
    }
}
