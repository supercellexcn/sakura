using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sakura.Core.FileOps;
using Sakura.Core.Text;

namespace Sakura.Core.Features
{
    public sealed class TitleResult
    {
        public string Status { get; set; } = "";
        public string Target { get; set; } = "";
        public string Detail { get; set; } = "";
        public bool Ok => Status == WorkFolder.StatusDone || Status == WorkFolder.StatusKept;
    }

    /// <summary>作品文件夹内部的标题文件夹整理（对应旧版 core/work_folder.py）。</summary>
    public static class WorkFolder
    {
        public const string StatusDone = "done";
        public const string StatusKept = "kept";
        public const string StatusFailed = "failed";
        public const string TempName = ".__sakura_tmp__";

        public static string ResolveTarget(string parent, string name, out bool duplicated)
        {
            string target = Path.Combine(parent, name);
            if (!Exists(target))
            {
                duplicated = false;
                return target;
            }
            string candidate = Path.Combine(parent, name + Naming.DuplicateSuffix);
            int counter = 1;
            while (Exists(candidate))
            {
                candidate = Path.Combine(parent, name + Naming.DuplicateSuffix + "(" + counter + ")");
                counter++;
            }
            duplicated = true;
            return candidate;
        }

        private static bool Exists(string path) => Fs.Exists(path);

        private static string NormCase(string path) => (path ?? "").Replace('/', '\\').ToLowerInvariant();

        private static string NameOf(string path)
        {
            string trimmed = (path ?? "").TrimEnd('\\', '/');
            return Path.GetFileName(trimmed);
        }

        private static void MovePath(string source, string destination)
        {
            PathUtil.MoveFileOrDirectory(source, destination);
        }

        public static TitleResult OrganizeTitleFolder(string folder, string title)
        {
            if (!Fs.DirectoryExists(folder))
                return new TitleResult { Status = StatusFailed, Detail = "作品文件夹不存在" };

            string targetName = Naming.ToValidFilename(title);
            if (targetName.Length == 0)
                return new TitleResult { Status = StatusFailed, Detail = "标题为空，无法生成文件夹名" };

            List<string> entries;
            try
            {
                entries = Fs.GetFileSystemEntries(folder)
                    .OrderBy(path => CaseFold.Fold(NameOf(path)), StringComparer.Ordinal)
                    .ToList();
            }
            catch (Exception ex)
            {
                return new TitleResult { Status = StatusFailed, Target = targetName, Detail = "读取目录失败：" + ex.Message };
            }

            string target = Path.Combine(folder, targetName);
            if (entries.Count == 1 && Fs.DirectoryExists(entries[0]))
            {
                string source = entries[0];
                if (NameOf(source) == targetName)
                    return new TitleResult { Status = StatusKept, Target = targetName, Detail = "已是标题文件夹" };
                bool caseOnly = NormCase(source) == NormCase(target);
                if (Exists(target) && !caseOnly)
                    return new TitleResult { Status = StatusFailed, Target = targetName, Detail = "目标文件夹已存在" };
                try
                {
                    MovePath(source, target);
                }
                catch (Exception ex)
                {
                    return new TitleResult { Status = StatusFailed, Target = targetName, Detail = "重命名失败：" + ex.Message };
                }
                return new TitleResult { Status = StatusDone, Target = targetName, Detail = $"由「{NameOf(source)}」改名" };
            }

            if (entries.Count == 1 && NameOf(entries[0]) == targetName)
                return new TitleResult { Status = StatusKept, Target = targetName, Detail = "已是标题文件夹" };

            return GatherIntoTitle(folder, entries, targetName);
        }

        private static TitleResult GatherIntoTitle(string folder, List<string> entries, string targetName)
        {
            string target = Path.Combine(folder, targetName);
            string temp = Path.Combine(folder, TempName);
            int counter = 1;
            while (Exists(temp))
            {
                temp = Path.Combine(folder, TempName + counter);
                counter++;
            }
            try
            {
                Fs.CreateDirectory(temp);
            }
            catch (Exception ex)
            {
                return new TitleResult { Status = StatusFailed, Target = targetName, Detail = "无法创建文件夹：" + ex.Message };
            }

            var moved = new List<Tuple<string, string>>();
            List<string> planned = entries.Where(entry => !string.Equals(entry, temp, StringComparison.OrdinalIgnoreCase)).ToList();
            try
            {
                foreach (string entry in planned)
                {
                    string destination = Path.Combine(temp, NameOf(entry));
                    MovePath(entry, destination);
                    moved.Add(Tuple.Create(entry, destination));
                }
            }
            catch (Exception ex)
            {
                Rollback(moved);
                RemoveIfEmpty(temp);
                return new TitleResult { Status = StatusFailed, Target = targetName, Detail = "移动文件失败：" + ex.Message };
            }

            if (Exists(target))
            {
                Rollback(moved);
                RemoveIfEmpty(temp);
                return new TitleResult { Status = StatusFailed, Target = targetName, Detail = "目标文件夹已存在" };
            }

            try
            {
                MovePath(temp, target);
            }
            catch (Exception ex)
            {
                return new TitleResult { Status = StatusFailed, Target = targetName, Detail = $"改名失败（内容已收进 {NameOf(temp)}）：{ex.Message}" };
            }

            if (planned.Count == 0)
                return new TitleResult { Status = StatusDone, Target = targetName, Detail = "新建空标题文件夹" };
            return new TitleResult { Status = StatusDone, Target = targetName, Detail = $"新建并移入 {planned.Count} 项" };
        }

        private static void Rollback(List<Tuple<string, string>> moved)
        {
            for (int i = moved.Count - 1; i >= 0; i--)
            {
                try { MovePath(moved[i].Item2, moved[i].Item1); }
                catch (Exception) { }
            }
        }

        private static void RemoveIfEmpty(string path)
        {
            try { if (Fs.DirectoryExists(path)) Fs.DeleteDirectory(path, false); }
            catch (Exception) { }
        }
    }
}
