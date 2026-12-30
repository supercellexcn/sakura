using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sakura.Core.FileOps;
using Sakura.Core.Text;

namespace Sakura.Core.Features
{
    public sealed class FolderDifference
    {
        public string Side { get; set; }        // "a" / "b"
        public string Relative { get; set; }
        public string Source { get; set; }
        public string Target { get; set; }
        public bool Folded { get; set; }
    }

    public sealed class FolderComparison
    {
        public string RootA { get; set; }
        public string RootB { get; set; }
        public List<FolderDifference> Differences { get; set; } = new List<FolderDifference>();
        public List<FolderDifference> OnlyIn(string side) => Differences.Where(d => d.Side == side).ToList();
        public List<FolderDifference> Executable() => Differences.Where(d => !d.Folded).ToList();
    }

    public sealed class TransferOutcome
    {
        public bool Ok { get; set; }
        public string Status { get; set; }
        public string Reason { get; set; }
        public string Source { get; set; }
        public string Target { get; set; }
    }

    /// <summary>文件夹对比与双向搬运（对应旧版 core/folder_compare.py，判定沿用 findNotExists.py）。</summary>
    public static class FolderCompare
    {
        public const string ModeMove = "move";
        public const string ModeCopy = "copy";

        private static string Norm(string relative)
        {
            return CaseFold.Fold((relative ?? "").Replace('/', '\\')).TrimEnd('\\');
        }

        public static List<string> ScanRelativeDirs(string root, Action<int> progress = null, Func<bool> cancelled = null)
        {
            var found = new List<string>();
            if (string.IsNullOrEmpty(root) || !Fs.DirectoryExists(root)) return found;
            string rootFull = PathUtil.NormalizeDirectory(root);
            Walk(rootFull, rootFull, found, progress, cancelled);
            return found;
        }

        private static void Walk(string rootFull, string current, List<string> found, Action<int> progress, Func<bool> cancelled)
        {
            if (cancelled != null && cancelled()) return;
            string[] subdirs;
            try { subdirs = Fs.GetDirectories(current); }
            catch (Exception) { return; }
            foreach (string sub in subdirs)
            {
                string rel = PathUtil.RelativeUnder(rootFull, sub);
                if (!string.IsNullOrEmpty(rel)) found.Add(rel);
                progress?.Invoke(found.Count);
                Walk(rootFull, sub, found, progress, cancelled);
                if (cancelled != null && cancelled()) return;
            }
        }

        private static bool HasAncestor(string item, HashSet<string> norms)
        {
            string parent = Norm(item);
            int cut = parent.LastIndexOf('\\');
            while (cut > 0)
            {
                parent = parent.Substring(0, cut);
                if (norms.Contains(parent)) return true;
                cut = parent.LastIndexOf('\\');
            }
            return false;
        }

        public static List<string> FoldNested(IEnumerable<string> relatives)
        {
            var items = relatives.ToList();
            var norms = new HashSet<string>(items.Select(Norm), StringComparer.Ordinal);
            return items.Where(item => !HasAncestor(item, norms)).OrderBy(Norm, StringComparer.Ordinal).ToList();
        }

        public static bool ValidateRoots(string rootA, string rootB, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(rootA) || string.IsNullOrWhiteSpace(rootB)) { error = "请选择两个文件夹。"; return false; }
            if (!Fs.DirectoryExists(rootA)) { error = "文件夹 A 不存在或不是目录。"; return false; }
            if (!Fs.DirectoryExists(rootB)) { error = "文件夹 B 不存在或不是目录。"; return false; }
            string a = PathUtil.NormalizeDirectory(rootA);
            string b = PathUtil.NormalizeDirectory(rootB);
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) { error = "两个文件夹不能相同。"; return false; }
            if (PathUtil.IsWithin(a, b) || PathUtil.IsWithin(b, a))
            {
                error = "两个文件夹不能互相包含，请选择两个独立的目录。";
                return false;
            }
            return true;
        }

        public static FolderComparison CompareRoots(string rootA, string rootB, Action<int> progress = null, Func<bool> cancelled = null)
        {
            string a = string.IsNullOrEmpty(rootA) ? rootA : PathUtil.FullPath(rootA);
            string b = string.IsNullOrEmpty(rootB) ? rootB : PathUtil.FullPath(rootB);
            var result = new FolderComparison { RootA = a, RootB = b };
            if (cancelled != null && cancelled()) return result;
            List<string> aDirs = ScanRelativeDirs(a, progress, cancelled);
            if (cancelled != null && cancelled()) return result;
            List<string> bDirs = ScanRelativeDirs(b, progress, cancelled);
            if (cancelled != null && cancelled()) return result;

            var aMap = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string item in aDirs) aMap[Norm(item)] = item;
            var bMap = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string item in bDirs) bMap[Norm(item)] = item;
            List<string> onlyA = aMap.Where(p => !bMap.ContainsKey(p.Key)).Select(p => p.Value).OrderBy(Norm, StringComparer.Ordinal).ToList();
            List<string> onlyB = bMap.Where(p => !aMap.ContainsKey(p.Key)).Select(p => p.Value).OrderBy(Norm, StringComparer.Ordinal).ToList();
            result.Differences = BuildDifferences(a, b, onlyA, onlyB);
            return result;
        }

        private static List<FolderDifference> BuildDifferences(string rootA, string rootB, List<string> onlyA, List<string> onlyB)
        {
            var records = new List<FolderDifference>();
            var sides = new[]
            {
                Tuple.Create("a", rootA, rootB, onlyA),
                Tuple.Create("b", rootB, rootA, onlyB)
            };
            foreach (var side in sides)
            {
                var top = new HashSet<string>(FoldNested(side.Item4).Select(Norm), StringComparer.Ordinal);
                foreach (string relative in side.Item4)
                {
                    records.Add(new FolderDifference
                    {
                        Side = side.Item1,
                        Relative = relative,
                        Source = Path.Combine(side.Item2, relative),
                        Target = Path.Combine(side.Item3, relative),
                        Folded = !top.Contains(Norm(relative))
                    });
                }
            }
            return records;
        }

        public static TransferOutcome TransferFolder(string sourceRoot, string targetRoot, string relative, string mode)
        {
            if (!PathUtil.IsSafeRelative(relative))
                return new TransferOutcome { Ok = false, Status = "失败：非法相对路径", Reason = "相对路径越界", Source = relative, Target = "" };
            if (mode != ModeMove && mode != ModeCopy)
                return new TransferOutcome { Ok = false, Status = "失败：未知搬运方式", Reason = "未知方式：" + mode, Source = relative, Target = "" };

            string source = PathUtil.FullPath(Path.Combine(sourceRoot, relative));
            string target = PathUtil.FullPath(Path.Combine(targetRoot, relative));
            if (!PathUtil.IsWithin(source, sourceRoot) || !PathUtil.IsWithin(target, targetRoot))
                return new TransferOutcome { Ok = false, Status = "失败：路径越界", Reason = "源或目标不在根目录内", Source = source, Target = target };
            if (!Fs.DirectoryExists(source))
                return new TransferOutcome { Ok = false, Status = "失败：源文件夹已不存在", Reason = "源文件夹已不存在", Source = source, Target = target };
            if (Fs.Exists(target))
                return new TransferOutcome { Ok = true, Status = "已跳过：目标已存在", Reason = "目标已存在，未覆盖", Source = source, Target = target };

            try
            {
                string parent = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(parent)) Fs.CreateDirectory(parent);
                if (mode == ModeMove)
                {
                    MoveDirectory(source, target);
                }
                else
                {
                    CopyDirectory(source, target);
                }
                return new TransferOutcome { Ok = true, Status = mode == ModeMove ? "已完成：已移动" : "已完成：已复制", Reason = "", Source = source, Target = target };
            }
            catch (Exception ex)
            {
                return new TransferOutcome { Ok = false, Status = "失败：" + ex.Message, Reason = ex.Message, Source = source, Target = target };
            }
        }

        private static void MoveDirectory(string source, string target)
        {
            try
            {
                Fs.MoveDirectory(source, target);
            }
            catch (IOException)
            {
                // 跨卷移动：先完整复制，再删除源（对应 shutil.move 的后备路径）。
                CopyDirectory(source, target);
                try { Fs.DeleteDirectory(source, true); }
                catch
                {
                    try { DeleteQuiet(target); } catch { }
                    throw;
                }
            }
        }

        private static void CopyDirectory(string source, string target)
        {
            Fs.CreateDirectory(target);
            foreach (string file in Fs.GetFiles(source))
                Fs.CopyFile(file, Path.Combine(target, Path.GetFileName(file)), false);
            foreach (string dir in Fs.GetDirectories(source))
                CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
        }

        private static void DeleteQuiet(string dir)
        {
            foreach (string file in Fs.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { Fs.SetAttributes(file, FileAttributes.Normal); } catch { }
            }
            Fs.DeleteDirectory(dir, true);
        }
    }
}
