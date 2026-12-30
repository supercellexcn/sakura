using System;
using System.IO;
using System.Runtime.InteropServices;
using Sakura.Core.Text;

namespace Sakura.Core.FileOps
{
    public static class PathUtil
    {
        private const uint DriveRemote = 4;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern uint GetDriveTypeW(string rootPathName);

        public static string FullPath(string path)
        {
            return Path.GetFullPath((path ?? "").Replace('/', Path.DirectorySeparatorChar));
        }

        public static string NormalizeDirectory(string path)
        {
            string full = FullPath(path);
            string root = Path.GetPathRoot(full);
            if (full.Length > (root ?? "").Length) full = full.TrimEnd('\\', '/');
            return full;
        }

        public static bool IsWithin(string path, string root, bool allowEqual = false)
        {
            string p = NormalizeDirectory(path);
            string r = NormalizeDirectory(root);
            if (string.Equals(p, r, StringComparison.OrdinalIgnoreCase)) return allowEqual;
            string prefix = r.EndsWith("\\", StringComparison.Ordinal) ? r : r + "\\";
            return p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>path 相对 root 的路径；不在 root 下返回 null。root 自身返回空串。</summary>
        public static string RelativeUnder(string root, string path)
        {
            string r = NormalizeDirectory(root);
            string p = NormalizeDirectory(path);
            if (string.Equals(r, p, StringComparison.OrdinalIgnoreCase)) return "";
            if (!IsWithin(p, r)) return null;
            return p.Substring(r.Length + 1);
        }

        /// <summary>比较用归一化：统一分隔符为反斜杠、casefold、去掉末尾分隔符。</summary>
        public static string NormKey(string path)
        {
            return CaseFold.Fold((path ?? "").Replace('/', '\\')).TrimEnd('\\');
        }

        public static bool IsNetworkPath(string path)
        {
            string text = (path ?? "").Replace('/', '\\');
            string upper = text.ToUpperInvariant();
            if (upper.StartsWith("\\\\?\\UNC\\", StringComparison.Ordinal)) return true;
            if (text.StartsWith("\\\\", StringComparison.Ordinal) && !upper.StartsWith("\\\\?\\", StringComparison.Ordinal)) return true;
            if (text.Length >= 2 && text[1] == ':')
            {
                try { return GetDriveTypeW(text.Substring(0, 3)) == DriveRemote; }
                catch { return false; }
            }
            return false;
        }

        public static bool IsSafeRelative(string relative)
        {
            if (string.IsNullOrEmpty(relative)) return false;
            if (Path.IsPathRooted(relative)) return false;
            if (relative[0] == '\\' || relative[0] == '/' || relative.IndexOf(':') >= 0) return false;
            string[] parts = relative.Replace('\\', '/').Split('/');
            if (parts.Length == 0) return false;
            foreach (string part in parts)
                if (part.Length == 0 || part == "." || part == "..") return false;
            return true;
        }

        public static string Join(string root, string relative)
        {
            return Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar));
        }

        public static string FileNameOrFallback(string path)
        {
            string name = Path.GetFileName(path.TrimEnd('\\', '/'));
            return string.IsNullOrEmpty(name) ? path : name;
        }

        /// <summary>同卷移动文件或目录；仅大小写不同时经临时名两步完成（.NET Framework 直接 Move 会拒绝）。</summary>
        public static void MoveFileOrDirectory(string source, string destination)
        {
            string fullSource = FullPath(source);
            string fullDest = FullPath(destination);
            bool caseOnly = !string.Equals(fullSource, fullDest, StringComparison.Ordinal)
                && string.Equals(fullSource, fullDest, StringComparison.OrdinalIgnoreCase);
            if (!caseOnly)
            {
                MoveRaw(fullSource, fullDest);
                return;
            }
            string dir = Path.GetDirectoryName(fullDest) ?? "";
            string temp = Path.Combine(dir, Path.GetFileName(fullDest) + ".sakura-case-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            MoveRaw(fullSource, temp);
            try
            {
                MoveRaw(temp, fullDest);
            }
            catch (Exception)
            {
                try { MoveRaw(temp, fullSource); } catch (Exception) { }
                throw;
            }
        }

        private static void MoveRaw(string source, string destination)
        {
            if (Fs.DirectoryExists(source)) Fs.MoveDirectory(source, destination);
            else Fs.MoveFile(source, destination);
        }
    }
}
