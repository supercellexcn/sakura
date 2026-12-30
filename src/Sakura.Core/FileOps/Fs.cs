using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Sakura.Core.FileOps
{
    /// <summary>
    /// 统一的长路径文件系统入口：逻辑层只使用普通路径（C:\… 或 \\server\share\…），
    /// 这里在调用系统 API 前转换为 \\?\ / \\?\UNC\ 扩展前缀，枚举结果再还原为普通路径。
    /// </summary>
    public static class Fs
    {
        private const string ExtendedPrefix = @"\\?\";
        private const string ExtendedUncPrefix = @"\\?\UNC\";
        private const string DevicePrefix = @"\\.\";

        /// <summary>把普通绝对/相对路径转换为扩展前缀路径；已有前缀原样返回。</summary>
        public static string ToExtended(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            string p = path.Replace('/', '\\');
            if (p.StartsWith(ExtendedPrefix, StringComparison.Ordinal) || p.StartsWith(DevicePrefix, StringComparison.Ordinal))
                return p;
            if (!IsFullyQualified(p))
                p = Path.GetFullPath(p);
            if (p.StartsWith(@"\\", StringComparison.Ordinal))
            {
                // UNC：\\server\share\…  →  \\?\UNC\server\share\…
                if (p.Length <= 2) return p;
                return ExtendedUncPrefix + p.Substring(2);
            }
            return ExtendedPrefix + p;
        }

        /// <summary>传给外部进程（如 FFmpeg）的路径：接近 MAX_PATH 时才加扩展前缀，短路径保持原样。</summary>
        public static string ForProcess(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            string p = path.Replace('/', '\\');
            if (p.StartsWith(ExtendedPrefix, StringComparison.Ordinal))
                return p;
            return p.Length >= 240 ? ToExtended(p) : p;
        }

        /// <summary>去掉扩展前缀，还原为逻辑层使用的普通路径。</summary>
        public static string StripExtended(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            if (path.StartsWith(ExtendedUncPrefix, StringComparison.OrdinalIgnoreCase))
                return @"\\" + path.Substring(ExtendedUncPrefix.Length);
            if (path.StartsWith(ExtendedPrefix, StringComparison.Ordinal))
            {
                if (path.Length >= 6 && IsAsciiLetter(path[4]) && path[5] == ':')
                    return path.Substring(4);
            }
            return path;
        }

        private static bool IsAsciiLetter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

        private static bool IsFullyQualified(string p)
        {
            if (p.StartsWith(@"\\", StringComparison.Ordinal))
            {
                // \\server\share 或 \\?\... 都算已限定；仅 \\ 视为不可用，交给 GetFullPath 报错
                return p.Length > 2;
            }
            return p.Length >= 3 && IsAsciiLetter(p[0]) && p[1] == ':' && p[2] == '\\';
        }

        private static string[] StripAll(string[] items)
        {
            for (int i = 0; i < items.Length; i++) items[i] = StripExtended(items[i]);
            return items;
        }

        // ---------- 存在性 / 目录 ----------

        public static bool FileExists(string path) => string.IsNullOrEmpty(path) ? false : File.Exists(ToExtended(path));
        public static bool DirectoryExists(string path) => string.IsNullOrEmpty(path) ? false : Directory.Exists(ToExtended(path));
        public static bool Exists(string path) => FileExists(path) || DirectoryExists(path);

        public static void CreateDirectory(string path)
        {
            if (!string.IsNullOrEmpty(path)) Directory.CreateDirectory(ToExtended(path));
        }

        public static string[] GetFiles(string dir) => StripAll(Directory.GetFiles(ToExtended(dir)));
        public static string[] GetFiles(string dir, string pattern) => StripAll(Directory.GetFiles(ToExtended(dir), pattern));
        public static string[] GetFiles(string dir, string pattern, SearchOption option) => StripAll(Directory.GetFiles(ToExtended(dir), pattern, option));
        public static string[] GetDirectories(string dir) => StripAll(Directory.GetDirectories(ToExtended(dir)));
        public static string[] GetDirectories(string dir, string pattern) => StripAll(Directory.GetDirectories(ToExtended(dir), pattern));
        public static string[] GetFileSystemEntries(string dir) => StripAll(Directory.GetFileSystemEntries(ToExtended(dir)));
        public static IEnumerable<string> EnumerateFileSystemEntries(string dir) => MapLazy(Directory.EnumerateFileSystemEntries(ToExtended(dir)));
        public static IEnumerable<string> EnumerateDirectories(string dir) => MapLazy(Directory.EnumerateDirectories(ToExtended(dir)));
        public static IEnumerable<string> EnumerateFiles(string dir) => MapLazy(Directory.EnumerateFiles(ToExtended(dir)));

        private static IEnumerable<string> MapLazy(IEnumerable<string> source)
        {
            foreach (string item in source) yield return StripExtended(item);
        }

        // ---------- 删除 / 移动 / 复制 ----------

        public static void DeleteFile(string path) => File.Delete(ToExtended(path));
        public static void DeleteDirectory(string path, bool recursive) => Directory.Delete(ToExtended(path), recursive);
        public static void MoveFile(string source, string destination) => File.Move(ToExtended(source), ToExtended(destination));
        public static void MoveDirectory(string source, string destination) => Directory.Move(ToExtended(source), ToExtended(destination));
        public static void CopyFile(string source, string destination, bool overwrite) => File.Copy(ToExtended(source), ToExtended(destination), overwrite);
        public static void ReplaceFile(string source, string destination, string backup) => File.Replace(ToExtended(source), ToExtended(destination), backup == null ? null : ToExtended(backup));

        // ---------- 属性 / 时间 / 长度 ----------

        public static FileAttributes GetAttributes(string path) => File.GetAttributes(ToExtended(path));
        public static void SetAttributes(string path, FileAttributes attributes) => File.SetAttributes(ToExtended(path), attributes);

        public static DateTime GetLastWriteTimeUtc(string path) => File.GetLastWriteTimeUtc(ToExtended(path));
        public static DateTime GetLastWriteTime(string path) => File.GetLastWriteTime(ToExtended(path));
        public static DateTime GetCreationTimeUtc(string path) => File.GetCreationTimeUtc(ToExtended(path));
        public static DateTime GetCreationTime(string path) => File.GetCreationTime(ToExtended(path));
        public static void SetLastWriteTimeUtc(string path, DateTime time) => File.SetLastWriteTimeUtc(ToExtended(path), time);
        public static void SetCreationTimeUtc(string path, DateTime time) => File.SetCreationTimeUtc(ToExtended(path), time);

        public static long GetFileLength(string path) => new FileInfo(ToExtended(path)).Length;

        // ---------- 文本 / 流 ----------

        public static string ReadAllText(string path, Encoding encoding) => File.ReadAllText(ToExtended(path), encoding);
        public static byte[] ReadAllBytes(string path) => File.ReadAllBytes(ToExtended(path));
        public static void WriteAllText(string path, string contents, Encoding encoding) => File.WriteAllText(ToExtended(path), contents, encoding);
        public static void AppendAllText(string path, string contents, Encoding encoding) => File.AppendAllText(ToExtended(path), contents, encoding);

        /// <summary>只读共享打开（WIC / 缩略图用）：允许同时被其他进程写入或删除。</summary>
        public static FileStream OpenReadShared(string path)
        {
            return new FileStream(ToExtended(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }

        /// <summary>原子写用：新建临时文件并独占写入。</summary>
        public static FileStream OpenNewWrite(string path)
        {
            return new FileStream(ToExtended(path), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }
    }
}
