using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Sakura.Core.FileOps;

namespace Sakura.Core.Imaging
{
    /// <summary>图片查重用到的文件与格式化工具（对应旧版 image_duplicate.py 的辅助函数）。</summary>
    public static class DuplicateFileTools
    {
        public const string DefaultExtensionsText = ".jpg .jpeg .png .bmp .webp .tiff";
        public const int DefaultCacheLimit = 200000;
        public const int CacheVersion = 1;
        public const int MaxBucketPairs = 500000;
        public const int MaxWarnings = 200;
        public const int MaxHashTolerance = 7;

        public static readonly string[] DefaultExtensions = { ".jpg", ".jpeg", ".png", ".bmp", ".webp", ".tiff" };

        /// <summary>把界面输入解析成扩展名集合；空输入回退到默认集合。</summary>
        public static HashSet<string> ParseExtensions(string text)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in System.Text.RegularExpressions.Regex.Split((text ?? "").Trim(), "[,;\\s]+"))
            {
                string token = raw.Trim().ToLowerInvariant();
                if (token.Length == 0) continue;
                if (!token.StartsWith(".", StringComparison.Ordinal)) token = "." + token;
                result.Add(token);
            }
            if (result.Count == 0)
                foreach (string ext in DefaultExtensions) result.Add(ext);
            return result;
        }

        /// <summary>旧版查重页的大小格式：整数 B 带空格，例如 "1.2 MB"。</summary>
        public static string FormatSize(long size)
        {
            double value = Math.Max(0, size);
            string[] units = { "B", "KB", "MB", "GB" };
            foreach (string unit in units)
            {
                if (value < 1024 || unit == "GB")
                {
                    if (unit == "B") return ((long)value).ToString(CultureInfo.InvariantCulture) + " B";
                    return value.ToString("F1", CultureInfo.InvariantCulture) + " " + unit;
                }
                value /= 1024;
            }
            return value.ToString("F1", CultureInfo.InvariantCulture) + " GB";
        }

        /// <summary>Python os.path.normcase(os.path.abspath(path)) 在 Windows 上的等价结果。</summary>
        public static string NormPath(string path)
        {
            return Path.GetFullPath((path ?? "").Replace('/', '\\')).Replace('/', '\\').ToLowerInvariant();
        }

        public static string DirectoryNameOrSelf(string path)
        {
            string dir = Path.GetDirectoryName(path);
            return string.IsNullOrEmpty(dir) ? path : dir;
        }

        /// <summary>永久删除单个文件（网络位置专用）：失败时去只读属性重试，共 3 次。</summary>
        public static Tuple<bool, string> DeletePermanently(string path)
        {
            string lastError = "";
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    Fs.DeleteFile(path);
                    return Tuple.Create(true, "");
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                    try
                    {
                        FileAttributes attrs = Fs.GetAttributes(path);
                        if ((attrs & FileAttributes.ReadOnly) != 0)
                            Fs.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
                    }
                    catch { }
                    if (attempt < 2) Thread.Sleep(300);
                }
            }
            return Tuple.Create(false, lastError);
        }

        /// <summary>删除因清理而变空的目录（不越过扫描根目录）；返回被删除的目录列表。</summary>
        public static List<string> RemoveEmptyDirs(IList<string> paths, IList<string> roots)
        {
            var removed = new List<string>();
            if (paths == null) return removed;
            var stops = new HashSet<string>(StringComparer.Ordinal);
            if (roots != null)
            {
                foreach (string root in roots)
                {
                    if (string.IsNullOrWhiteSpace(root)) continue;
                    stops.Add(NormPath(root));
                }
            }
            if (stops.Count == 0) return removed;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string path in paths)
            {
                string folder = DirectoryNameOrSelf(Path.GetFullPath(path));
                while (true)
                {
                    string key = folder.Replace('/', '\\').ToLowerInvariant();
                    if (stops.Contains(key) || seen.Contains(key)) break;
                    seen.Add(key);
                    if (!Fs.DirectoryExists(folder) || !IsReallyEmpty(folder)) break;
                    try
                    {
                        Fs.DeleteDirectory(folder, false);
                    }
                    catch (Exception)
                    {
                        break;
                    }
                    removed.Add(folder);
                    string parent = Path.GetDirectoryName(folder);
                    if (string.IsNullOrEmpty(parent) || parent == folder) break;
                    folder = parent;
                }
            }
            return removed;
        }

        private static bool IsReallyEmpty(string folder)
        {
            try
            {
                foreach (string _ in Fs.EnumerateFileSystemEntries(folder)) return false;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>递归或单层收集图片文件（与旧版 collect_images 一致）。</summary>
        public static List<string> CollectImages(string root, bool recursive, ISet<string> extensions)
        {
            var files = new List<string>();
            if (string.IsNullOrWhiteSpace(root)) return files;
            string baseDir = root;
            if (recursive) WalkRecursive(baseDir, extensions, files, new HashSet<string>(StringComparer.Ordinal));
            else WalkFlat(baseDir, extensions, files);
            return files;
        }

        private static void WalkFlat(string dir, ISet<string> extensions, List<string> files)
        {
            IEnumerable<string> entries;
            try { entries = Fs.EnumerateFileSystemEntries(dir); }
            catch (Exception) { return; }
            foreach (string entry in entries)
            {
                try
                {
                    if (!Fs.FileExists(entry)) continue;
                    if (!extensions.Contains(Path.GetExtension(entry))) continue;
                    files.Add(entry);
                }
                catch (Exception) { }
            }
        }

        private static void WalkRecursive(string dir, ISet<string> extensions, List<string> files, HashSet<string> visited)
        {
            string key = NormPath(dir);
            if (!visited.Add(key)) return;
            WalkFlat(dir, extensions, files);
            IEnumerable<string> subs;
            try { subs = Fs.EnumerateDirectories(dir); }
            catch (Exception) { return; }
            foreach (string sub in subs)
            {
                try
                {
                    // 跳过重解析点，避免目录联接导致循环或越界
                    FileAttributes attrs = Fs.GetAttributes(sub);
                    if ((attrs & FileAttributes.ReparsePoint) != 0) continue;
                }
                catch (Exception) { continue; }
                WalkRecursive(sub, extensions, files, visited);
            }
        }
    }
}
