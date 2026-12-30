using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Sakura.Core.FileOps;

namespace Sakura.Core.Features
{
    public sealed class GarbledRenameItem
    {
        public string Path { get; set; }
        public string Kind { get; set; }       // 文件 / 目录
        public string NewName { get; set; }
        public bool Valid { get; set; } = true;
        public string Reason { get; set; } = "";
        public string Status { get; set; } = "待处理";
    }

    /// <summary>文件名乱码恢复（GBK 被误按 Shift_JIS 显示的场景，对应旧版 core/garbled_restore.py）。</summary>
    public static class GarbledRestore
    {
        private static readonly Encoding GbkStrict = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        private static readonly Encoding ShiftJis = Encoding.GetEncoding(932);

        /// <summary>
        /// Python 'shift_jis' 的合法字节序列校验（cp932 解码器会把部分非法字节 best-fit 成 '?'，
        /// 这里先按 JIS X 0208 范围拦截：0x80 / 0xA0 / 0xF0-0xFF 非法，双字节前导 0x81-0x9F 或 0xE0-0xEA，
        /// 后继 0x40-0x7E 或 0x80-0xFC）。
        /// </summary>
        private static bool IsValidShiftJisBytes(IList<byte> bytes)
        {
            for (int i = 0; i < bytes.Count;)
            {
                byte b = bytes[i];
                if (b <= 0x7F) { i++; continue; }
                if (b >= 0xA1 && b <= 0xDF) { i++; continue; }
                bool lead = (b >= 0x81 && b <= 0x9F) || (b >= 0xE0 && b <= 0xEA);
                if (!lead) return false;
                if (i + 1 >= bytes.Count) return false;
                byte trail = bytes[i + 1];
                if (!((trail >= 0x40 && trail <= 0x7E) || (trail >= 0x80 && trail <= 0xFC))) return false;
                i += 2;
            }
            return true;
        }

        /// <summary>按原脚本逻辑恢复乱码；没有变化或无法恢复时返回 null。</summary>
        public static string FixEncoding(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            try
            {
                var bytes = new List<byte>(text.Length * 2);
                for (int i = 0; i < text.Length; i++)
                {
                    char c = text[i];
                    if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                    {
                        // 非 BMP 字符不在 GBK 内：Python errors="ignore" 丢弃，代理对整体跳过。
                        i++;
                        continue;
                    }
                    try { bytes.AddRange(GbkStrict.GetBytes(new[] { c })); }
                    catch (EncoderFallbackException) { /* errors="ignore" */ }
                }
                byte[] raw = bytes.ToArray();
                if (!IsValidShiftJisBytes(raw)) return null;
                string fixedText = ShiftJis.GetString(raw);
                if (string.IsNullOrEmpty(fixedText) || fixedText == text) return null;
                return fixedText;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void ValidateName(string text, out bool valid, out string reason)
        {
            if (text == "." || text == "..") { valid = false; reason = "名称为 . 或 .."; return; }
            string bad = Naming.InvalidCharsIn(text);
            if (bad.Length > 0) { valid = false; reason = "新名称包含非法字符：" + bad; return; }
            if (text != text.TrimEnd(' ', '.')) { valid = false; reason = "新名称以空格或句点结尾"; return; }
            valid = true; reason = "";
        }

        /// <summary>从深到浅扫描待恢复的文件和目录，不修改磁盘（同 os.walk(topdown=False)）。</summary>
        public static List<GarbledRenameItem> CollectRenames(string root)
        {
            var items = new List<GarbledRenameItem>();
            if (string.IsNullOrWhiteSpace(root) || !Fs.DirectoryExists(root)) return items;
            WalkBottomUp(root, items);
            return items;
        }

        private static void WalkBottomUp(string directory, List<GarbledRenameItem> items)
        {
            string[] files, dirs;
            try
            {
                files = Fs.GetFiles(directory);
                dirs = Fs.GetDirectories(directory);
            }
            catch (Exception)
            {
                return;
            }
            foreach (string sub in dirs) WalkBottomUp(sub, items);
            foreach (string file in files)
            {
                string name = System.IO.Path.GetFileName(file);
                string fixedName = FixEncoding(name);
                if (fixedName == null) continue;
                ValidateName(fixedName, out bool valid, out string reason);
                items.Add(new GarbledRenameItem { Path = file, Kind = "文件", NewName = fixedName, Valid = valid, Reason = reason });
            }
            foreach (string sub in dirs)
            {
                string name = System.IO.Path.GetFileName(sub);
                string fixedName = FixEncoding(name);
                if (fixedName == null) continue;
                ValidateName(fixedName, out bool valid, out string reason);
                items.Add(new GarbledRenameItem { Path = sub, Kind = "目录", NewName = fixedName, Valid = valid, Reason = reason });
            }
        }

        /// <summary>执行恢复；返回每项结果，仅修改有效且不冲突的名称。</summary>
        public static List<GarbledRenameItem> ApplyRenames(string root)
        {
            List<GarbledRenameItem> items = CollectRenames(root);
            foreach (GarbledRenameItem item in items)
            {
                if (!item.Valid) { item.Status = "跳过：" + item.Reason; continue; }
                bool isDir = item.Kind == "目录";
                if (isDir ? !Fs.DirectoryExists(item.Path) : !Fs.FileExists(item.Path)) { item.Status = "跳过：源文件不存在"; continue; }
                string parent = System.IO.Path.GetDirectoryName(item.Path);
                string target = System.IO.Path.Combine(parent ?? "", item.NewName);
                if (Fs.Exists(target)) { item.Status = "跳过：目标已存在"; continue; }
                try
                {
                    if (isDir) Fs.MoveDirectory(item.Path, target);
                    else Fs.MoveFile(item.Path, target);
                    item.Status = "成功";
                }
                catch (Exception ex)
                {
                    item.Status = "失败：" + ex.Message;
                }
            }
            return items;
        }
    }
}
