using System;
using System.Diagnostics;
using System.IO;

namespace Sakura.App.Services
{
    /// <summary>在资源管理器中打开文件夹 / 定位文件；超长路径时退回打开父文件夹，避免 Shell 定位失败。</summary>
    public static class ExplorerHelper
    {
        private const int LongPathThreshold = 240;

        public static void OpenFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return;
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true });
        }

        public static void RevealPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (path.Length >= LongPathThreshold)
            {
                string parent = Path.GetDirectoryName(path.TrimEnd('\\', '/'));
                if (!string.IsNullOrEmpty(parent)) { OpenFolder(parent); return; }
            }
            Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true });
        }
    }
}
