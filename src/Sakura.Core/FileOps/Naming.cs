using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Sakura.Core.FileOps
{
    /// <summary>Windows 文件名 / 文件夹名校验与清理（对应旧版 core/naming.py）。</summary>
    public static class Naming
    {
        public const string InvalidChars = "<>:\"/\\|?*";
        public const int MaxTitleLength = 120;
        public const string DuplicateSuffix = "+已存在同名作品";

        private static readonly HashSet<string> ReservedNames = BuildReserved();
        private static readonly Dictionary<char, char> ValidNameMap = new Dictionary<char, char>
        {
            { '/', '／' }, { '\\', '＼' }, { ':', '：' }, { '*', '＊' }, { '?', '？' },
            { '"', '＂' }, { '<', '＜' }, { '>', '＞' }, { '|', '｜' }
        };
        private static readonly Regex[] VolumeSuffixPatterns =
        {
            new Regex(@"\.part\d+\.(?:rar|zip|7z|tar|gz)$", RegexOptions.IgnoreCase),
            new Regex(@"\.(?:7z|zip|rar|tar)\.\d{3}$", RegexOptions.IgnoreCase),
            new Regex(@"\.[rz]\d{2,3}$", RegexOptions.IgnoreCase),
            new Regex(@"\.\d{3}$")
        };
        private static readonly Regex IllegalRegex = new Regex("[<>:\"/\\\\|?*\\x00-\\x1f]", RegexOptions.Compiled);

        private static HashSet<string> BuildReserved()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "CON", "PRN", "AUX", "NUL" };
            for (int i = 1; i <= 9; i++) { set.Add("COM" + i); set.Add("LPT" + i); }
            return set;
        }

        public static bool IsInvalidChar(char c) => InvalidChars.IndexOf(c) >= 0 || c < 32;

        /// <summary>返回文本里不能用于 Windows 文件名的字符（去重、排序后拼接）。</summary>
        public static string InvalidCharsIn(string text)
        {
            var bad = new SortedSet<char>();
            foreach (char c in text ?? "") if (IsInvalidChar(c)) bad.Add(c);
            return new string(bad.ToArray());
        }

        public static string ValidateSeparator(string text)
        {
            if (string.IsNullOrEmpty(text)) return "分隔符不能为空";
            string bad = InvalidCharsIn(text);
            if (bad.Length > 0) return "分隔符包含非法字符：" + bad;
            return null;
        }

        public static string ValidateFilename(string name)
        {
            if (string.IsNullOrEmpty(name)) return "名称不能为空";
            string bad = InvalidCharsIn(name);
            if (bad.Length > 0) return "名称包含非法字符：" + bad;
            if (name == "." || name == "..") return "名称不能是 . 或 ..";
            if (name != name.TrimEnd(' ', '.')) return "名称不能以空格或句点结尾";
            string baseName = name.Split('.')[0].Trim().ToUpperInvariant();
            if (ReservedNames.Contains(baseName)) return "名称是 Windows 保留名称";
            return null;
        }

        public static string ToValidFilename(string text, int maxLength = MaxTitleLength)
        {
            var sb = new StringBuilder((text ?? "").Length);
            foreach (char c in text ?? "")
            {
                if (c < 32 || c == 127) sb.Append(' ');
                else if (ValidNameMap.TryGetValue(c, out char mapped)) sb.Append(mapped);
                else sb.Append(c);
            }
            string name = Regex.Replace(sb.ToString(), @"\s+", " ").Trim(' ', '.');
            if (name.Length > maxLength) name = name.Substring(0, maxLength).TrimEnd(' ', '.');
            if (ReservedNames.Contains(name.Split('.')[0].Trim().ToUpperInvariant())) name = "_" + name;
            return name;
        }

        /// <summary>拆成（主名, 需保留的尾缀）；压缩分卷保留 .part1.rar / .r00 / .7z.001 等卷标识。</summary>
        public static void SplitFileSuffix(string name, out string stem, out string suffix)
        {
            foreach (Regex pattern in VolumeSuffixPatterns)
            {
                Match match = pattern.Match(name);
                if (match.Success && match.Index > 0)
                {
                    stem = name.Substring(0, match.Index);
                    suffix = match.Value;
                    return;
                }
            }
            int dot = name.LastIndexOf('.');
            if (dot > 0 && dot < name.Length - 1)
            {
                stem = name.Substring(0, dot);
                suffix = name.Substring(dot);
                return;
            }
            stem = name;
            suffix = "";
        }

        public static string ResolveFileTarget(string parent, string baseName, string suffix, out bool duplicate)
        {
            string target = Path.Combine(parent, baseName + suffix);
            if (!Fs.Exists(target)) { duplicate = false; return target; }
            string candidate = Path.Combine(parent, baseName + DuplicateSuffix + suffix);
            int counter = 1;
            while (Fs.Exists(candidate))
            {
                candidate = Path.Combine(parent, baseName + DuplicateSuffix + "(" + counter + ")" + suffix);
                counter++;
            }
            duplicate = true;
            return candidate;
        }

        public static string SanitizeComponent(string text, string replacement = "_")
        {
            string result = IllegalRegex.Replace(text ?? "", replacement).Trim(' ', '.');
            if (ReservedNames.Contains(result.Split('.')[0].Trim().ToUpperInvariant())) result = "_" + result;
            return result;
        }
    }
}
