using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Sakura.Core.FileOps;
using Sakura.Core.Text;

namespace Sakura.Core.Features
{
    public sealed class FolderMatch
    {
        public string Path { get; set; }
        public string Keyword { get; set; }
        public string ContextRoot { get; set; }
        public string Relative { get; set; }
    }

    public sealed class ContextTreeNode
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public bool IsDir { get; set; }
        public string Role { get; set; } = "normal"; // normal / ancestor / target / child / hint
        public List<ContextTreeNode> Children { get; set; } = new List<ContextTreeNode>();
        public bool Truncated { get; set; }
    }

    public sealed class DeleteOutcome
    {
        public bool Ok { get; set; }
        public string Method { get; set; }  // 已移入回收站 / 已永久删除
        public string Reason { get; set; }
    }

    /// <summary>查找并清理「无音效」文件夹（对应旧版 core/no_sound_folders.py）。</summary>
    public static class NoSoundFolders
    {
        public static readonly string[] DefaultKeywords =
        {
            "SEなし", "无效果音", "効果音なし", "射精音なし", "音声のみ", "NoSE", "无SE",
            "ＳＥなし", "効果音無し", "SE無し", "無音效"
        };
        public const int MaxTreeDepth = 24;
        public const int MaxTreeNodes = 2000;

        public static List<string> ParseKeywords(string text)
        {
            var words = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string raw in (text ?? "").Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None))
            {
                string word = raw.Trim();
                if (word.Length > 0 && seen.Add(word)) words.Add(word);
            }
            return words;
        }

        public static string NormalizeKeyword(string text) => CaseFold.Fold(text ?? "");

        public static string GetRjParent(string folder)
        {
            string current = PathUtil.NormalizeDirectory(folder);
            while (!string.IsNullOrEmpty(current))
            {
                string name = Path.GetFileName(current);
                if (!string.IsNullOrEmpty(name) && name.ToUpperInvariant().StartsWith("RJ", StringComparison.Ordinal)) return current;
                string parent = Path.GetDirectoryName(current);
                if (parent == current) break;
                current = parent;
            }
            string parentDir = Path.GetDirectoryName(PathUtil.NormalizeDirectory(folder));
            return string.IsNullOrEmpty(parentDir) ? PathUtil.NormalizeDirectory(folder) : parentDir;
        }

        public static List<FolderMatch> FindMatchingFolders(string root, IEnumerable<string> keywords, Action<int> progress = null, Func<bool> cancelled = null)
        {
            var matches = new List<FolderMatch>();
            var words = (keywords ?? Enumerable.Empty<string>()).Where(w => !string.IsNullOrEmpty(w))
                .Select(w => new { Word = w, Norm = NormalizeKeyword(w) }).Where(x => x.Norm.Length > 0).ToList();
            if (words.Count == 0 || string.IsNullOrEmpty(root) || !Fs.DirectoryExists(root)) return matches;
            string rootFull = PathUtil.NormalizeDirectory(root);

            var stack = new Stack<string>();
            stack.Push(rootFull);
            while (stack.Count > 0)
            {
                if (cancelled != null && cancelled()) break;
                string dir = stack.Pop();
                string[] subdirs;
                try { subdirs = Fs.GetDirectories(dir); }
                catch (Exception) { continue; }
                // 逆序入栈保持目录枚举顺序的稳定遍历
                var descend = new List<string>();
                foreach (string sub in subdirs)
                {
                    string name = Path.GetFileName(sub);
                    string norm = NormalizeKeyword(name);
                    string hit = null;
                    foreach (var word in words)
                    {
                        if (norm.Contains(word.Norm)) { hit = word.Word; break; }
                    }
                    if (hit != null)
                    {
                        matches.Add(new FolderMatch
                        {
                            Path = sub,
                            Keyword = hit,
                            ContextRoot = GetRjParent(sub),
                            Relative = PathUtil.RelativeUnder(rootFull, sub) ?? name
                        });
                    }
                    else
                    {
                        descend.Add(sub);
                    }
                }
                for (int i = descend.Count - 1; i >= 0; i--) stack.Push(descend[i]);
                progress?.Invoke(matches.Count);
            }
            matches.Sort((a, b) => string.CompareOrdinal(CaseFold.Fold(a.Path), CaseFold.Fold(b.Path)));
            return matches;
        }

        public static ContextTreeNode BuildContextTree(string root, string target, int maxNodes = MaxTreeNodes)
        {
            string rootFull = PathUtil.NormalizeDirectory(root);
            string targetNorm = PathUtil.NormKey(PathUtil.FullPath(target));
            string targetSep = targetNorm + "\\";
            string rootNorm = PathUtil.NormKey(rootFull);

            var mustKeep = new HashSet<string>(StringComparer.Ordinal) { targetNorm };
            string ancestor = targetNorm;
            while (true)
            {
                if (ancestor == rootNorm) break;
                int cut = ancestor.LastIndexOf('\\');
                if (cut <= 0) break;
                ancestor = ancestor.Substring(0, cut);
                mustKeep.Add(ancestor);
                if (ancestor == rootNorm) break;
            }

            Func<string, string> roleOf = norm =>
                norm == targetNorm ? "target" : (norm.StartsWith(targetSep, StringComparison.Ordinal) ? "child" :
                (targetNorm.StartsWith(norm + "\\", StringComparison.Ordinal) ? "ancestor" : "normal"));

            int budget = Math.Max(1, maxNodes);
            int built = 0;
            int hardLimit = Math.Max(1, maxNodes) * 4;

            Func<string, int, string, ContextTreeNode> buildDir = null;
            buildDir = (directory, depth, role) =>
            {
                var node = new ContextTreeNode
                {
                    Name = string.IsNullOrEmpty(Path.GetFileName(directory)) ? directory : Path.GetFileName(directory),
                    Path = directory, IsDir = true, Role = role
                };
                if (depth >= MaxTreeDepth) { node.Truncated = true; return node; }
                List<string> entries;
                try
                {
                    entries = Fs.GetDirectories(directory).Concat(Fs.GetFiles(directory))
                        .OrderBy(p => Fs.DirectoryExists(p) ? 0 : 1)
                        .ThenBy(p => CaseFold.Fold(Path.GetFileName(p)), StringComparer.Ordinal)
                        .ToList();
                }
                catch (Exception)
                {
                    node.Children.Add(new ContextTreeNode { Name = "[无权限访问]", Path = "", IsDir = false, Role = "hint" });
                    return node;
                }
                int omitted = 0;
                for (int index = 0; index < entries.Count; index++)
                {
                    if (built >= hardLimit) { omitted += entries.Count - index; break; }
                    string entry = entries[index];
                    string norm = PathUtil.NormKey(entry);
                    bool critical = mustKeep.Contains(norm) || norm.StartsWith(targetSep, StringComparison.Ordinal);
                    if (budget <= 0 && !critical) { omitted++; continue; }
                    budget--; built++;
                    string childRole = roleOf(norm);
                    if (Fs.DirectoryExists(entry))
                        node.Children.Add(buildDir(entry, depth + 1, childRole));
                    else
                        node.Children.Add(new ContextTreeNode { Name = Path.GetFileName(entry), Path = entry, IsDir = false, Role = childRole });
                }
                if (omitted > 0)
                {
                    node.Children.Add(new ContextTreeNode { Name = $"… 另有 {omitted} 项未显示", Path = "", IsDir = false, Role = "hint" });
                    node.Truncated = true;
                }
                return node;
            };
            return buildDir(rootFull, 0, roleOf(rootNorm));
        }

        public static Tuple<bool, string> RemoveTreePermanently(string path)
        {
            string lastError = "";
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    DeleteRecursive(path);
                    return Tuple.Create(true, "");
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                    if (attempt < 2) Thread.Sleep(300);
                }
            }
            return Tuple.Create(false, lastError);
        }

        private static void DeleteRecursive(string path)
        {
            if (!Fs.DirectoryExists(path)) { if (Fs.FileExists(path)) { ClearReadOnly(path); Fs.DeleteFile(path); } return; }
            foreach (string file in Fs.GetFiles(path))
            {
                ClearReadOnly(file);
                Fs.DeleteFile(file);
            }
            foreach (string dir in Fs.GetDirectories(path)) DeleteRecursive(dir);
            ClearReadOnly(path);
            Fs.DeleteDirectory(path, false);
        }

        private static void ClearReadOnly(string path)
        {
            try
            {
                FileAttributes attrs = Fs.GetAttributes(path);
                if ((attrs & FileAttributes.ReadOnly) != 0) Fs.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
            }
            catch { }
        }

        /// <summary>删除一个匹配到的文件夹；扫描根目录与越界路径一律拒绝。</summary>
        public static DeleteOutcome DeleteFolder(string path, string root, Func<string, Tuple<bool, string>> trashFunc)
        {
            string target = PathUtil.FullPath(path);
            string baseDir = PathUtil.FullPath(root);
            if (string.Equals(target, baseDir, StringComparison.OrdinalIgnoreCase))
                return new DeleteOutcome { Ok = false, Method = "", Reason = "不能删除扫描根目录" };
            if (!PathUtil.IsWithin(target, baseDir))
                return new DeleteOutcome { Ok = false, Method = "", Reason = "目标不在扫描目录内" };
            if (!Fs.DirectoryExists(target))
                return new DeleteOutcome { Ok = false, Method = "", Reason = "文件夹不存在或已不是目录" };

            if (PathUtil.IsNetworkPath(target))
            {
                var permanent = RemoveTreePermanently(target);
                return new DeleteOutcome { Ok = permanent.Item1, Method = permanent.Item1 ? "已永久删除" : "", Reason = permanent.Item2 };
            }
            try
            {
                Tuple<bool, string> result = trashFunc != null ? trashFunc(target) : Tuple.Create(false, "未提供回收站实现");
                return new DeleteOutcome { Ok = result.Item1, Method = result.Item1 ? "已移入回收站" : "", Reason = result.Item2 ?? "" };
            }
            catch (Exception ex)
            {
                return new DeleteOutcome { Ok = false, Method = "", Reason = ex.Message };
            }
        }
    }
}
