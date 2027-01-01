using System;
using System.Collections.Generic;
using System.IO;
using Sakura.Core.FileOps;
using Sakura.Core.Networking;

namespace Sakura.Core.Features
{
    public sealed class InfoCompletionOptions
    {
        public bool MarkAllAges { get; set; }
        public string VoiceSeparator { get; set; } = "-";
        public string AllAgesSeparator { get; set; } = "+";
    }

    public sealed class InfoEntryResult
    {
        public string Target { get; set; } = "—";
        public string Title { get; set; } = "—";
        public string Status { get; set; } = "";
        public bool Ok { get; set; }
    }

    /// <summary>信息补全的单条处理流程（对应旧版 pages/info_completion.py 的 _InfoWorker._process）。</summary>
    public static class InfoCompletionWorkflow
    {
        public const string Feature = "信息补全";

        /// <summary>处理一个作品文件夹或压缩包。update 在阶段变化时回调（加载网页中 / 修改中 / 已完成 / 失败）。</summary>
        public static InfoEntryResult ProcessEntry(
            string entry,
            InfoCompletionOptions options,
            Func<string, WorkInfo> fetch,
            Action<string, IList<string>> log,
            Action<InfoEntryResult> update = null)
        {
            options = options ?? new InfoCompletionOptions();
            log = log ?? ((action, items) => { });
            var result = new InfoEntryResult();

            void Update(string target, string title, string status)
            {
                result.Target = target;
                result.Title = title;
                result.Status = status;
                update?.Invoke(new InfoEntryResult { Target = target, Title = title, Status = status, Ok = result.Ok });
            }
            bool Fail(string reason)
            {
                Update("—", "—", "失败：" + reason);
                result.Ok = false;
                log("处理失败", new[] { entry + "：" + reason });
                return false;
            }

            Update("—", "—", "加载网页中");
            string fileName = Path.GetFileName(entry.TrimEnd('\\', '/'));
            string rjCode = DlsiteAudioInfo.ExtractRjCode(fileName) ?? "";

            WorkInfo info;
            try
            {
                info = fetch(rjCode);
            }
            catch (AudioInfoException ex)
            {
                Fail(ex.Message);
                return result;
            }
            catch (Exception ex)
            {
                Fail(ex.Message);
                return result;
            }
            if (info == null) { Fail("无法获取作品信息"); return result; }

            string jpCode = string.IsNullOrEmpty(info.JpCode) ? rjCode : info.JpCode;
            bool markAllAges = DlsiteAudioInfo.ShouldMarkAllAges(options.MarkAllAges, info);
            bool hasActors = info.VoiceActors != null && info.VoiceActors.Count > 0;
            string targetName = hasActors
                ? DlsiteAudioInfo.BuildFolderName(
                    jpCode,
                    info.CnCode,
                    info.VoiceActors,
                    markAllAges,
                    options.VoiceSeparator,
                    options.AllAgesSeparator)
                : null;

            string titleName = Naming.ToValidFilename(info.Title);
            string shownTitle = titleName.Length > 0 ? titleName : "—";

            if (Fs.FileExists(entry))
            {
                if (!hasActors) { Fail("页面中未找到声优"); return result; }
                if (string.IsNullOrEmpty(targetName)) { Fail("无法生成合法名称"); return result; }
                return ProcessFile(entry, targetName, shownTitle, log, Update, Fail);
            }

            return ProcessFolder(entry, info, options, jpCode, markAllAges, targetName, titleName, shownTitle, log, Update);
        }

        private static InfoEntryResult ProcessFolder(
            string entry, WorkInfo info, InfoCompletionOptions options, string jpCode, bool markAllAges,
            string targetName, string titleName, string shownTitle,
            Action<string, IList<string>> log, Action<string, string, string> update)
        {
            var result = new InfoEntryResult();
            string folder = entry;
            string current = folder;
            string currentName = Path.GetFileName(folder.TrimEnd('\\', '/'));
            bool duplicated = false;

            // 作品文件夹已经符合规范（结构校验，容忍页面缺失的成分类信息）：跳过外层改名，只整理内层标题
            bool standard = WorkFolderName.IsStandard(
                currentName, jpCode, info.CnCode, markAllAges, !markAllAges && info.AgeKnown,
                info.VoiceActors, options.VoiceSeparator, options.AllAgesSeparator);

            if (standard)
            {
                targetName = currentName;
                log("文件夹已符合规范", new[] { folder + "：跳过外层改名，只整理标题文件夹" });
            }
            else
            {
                if (info.VoiceActors == null || info.VoiceActors.Count == 0)
                    return FailFolder(folder, "页面中未找到声优", log, update);
                if (string.IsNullOrEmpty(targetName))
                    return FailFolder(folder, "无法生成合法名称", log, update);

                if (targetName != currentName)
                {
                    string parent = Path.GetDirectoryName(folder.TrimEnd('\\', '/'));
                    string targetPath = WorkFolder.ResolveTarget(parent, targetName, out duplicated);
                    string displayName = Path.GetFileName(targetPath);
                    update(displayName, shownTitle, "修改中");
                    try
                    {
                        PathUtil.MoveFileOrDirectory(folder, targetPath);
                    }
                    catch (Exception ex)
                    {
                        update(displayName, shownTitle, "失败：" + ex.Message);
                        log("处理失败", new[] { folder + "：" + ex.Message });
                        return result;
                    }
                    current = targetPath;
                    targetName = displayName;
                    log("重命名文件夹", new[]
                    {
                        folder + " -> " + targetPath + (duplicated ? "（已存在同名作品，追加标记）" : "")
                    });
                }
            }

            string duplicateMark = duplicated ? "（已存在同名作品）" : "";
            if (titleName.Length == 0)
            {
                update(targetName, "—", "已完成：页面未提供标题" + duplicateMark);
                result.Ok = true;
                result.Target = targetName;
                result.Title = "—";
                result.Status = "已完成：页面未提供标题" + duplicateMark;
                return result;
            }

            TitleResult organize = WorkFolder.OrganizeTitleFolder(current, info.Title);
            if (!organize.Ok)
            {
                update(targetName, shownTitle, "失败：" + organize.Detail);
                log("整理标题文件夹失败", new[] { current + "：" + organize.Detail });
                return result;
            }
            log("整理标题文件夹", new[] { current + " -> " + Path.Combine(current, organize.Target) + "：" + organize.Detail });
            string doneStatus = "已完成" + duplicateMark;
            update(targetName, shownTitle, doneStatus);
            result.Ok = true;
            result.Target = targetName;
            result.Title = shownTitle;
            result.Status = doneStatus;
            return result;
        }

        private static InfoEntryResult FailFolder(
            string folder, string reason,
            Action<string, IList<string>> log, Action<string, string, string> update)
        {
            update("—", "—", "失败：" + reason);
            log("处理失败", new[] { folder + "：" + reason });
            return new InfoEntryResult { Ok = false, Target = "—", Title = "—", Status = "失败：" + reason };
        }

        private static InfoEntryResult ProcessFile(
            string entry, string targetName, string shownTitle,
            Action<string, IList<string>> log, Action<string, string, string> update,
            Func<string, bool> fail)
        {
            var result = new InfoEntryResult();
            Naming.SplitFileSuffix(Path.GetFileName(entry), out string _stem, out string originalSuffix);
            string parent = Path.GetDirectoryName(entry.TrimEnd('\\', '/')) ?? "";
            string desired = Path.Combine(parent, targetName + originalSuffix);
            bool sameName = Path.GetFileName(desired) == Path.GetFileName(entry);
            bool caseOnly = !sameName && NormCase(desired) == NormCase(entry);

            bool duplicated = false;
            bool changed = false;
            string current = entry;
            if (!sameName)
            {
                string targetPath;
                if (caseOnly)
                {
                    targetPath = desired;
                }
                else
                {
                    targetPath = Naming.ResolveFileTarget(parent, targetName, originalSuffix, out duplicated);
                }
                string displayName = Path.GetFileName(targetPath);
                update(displayName, shownTitle, "修改中");
                try
                {
                    PathUtil.MoveFileOrDirectory(entry, targetPath);
                }
                catch (Exception ex)
                {
                    update(displayName, shownTitle, "失败：" + ex.Message);
                    log("处理失败", new[] { entry + "：" + ex.Message });
                    return result;
                }
                current = targetPath;
                changed = true;
                log("重命名文件", new[]
                {
                    entry + " -> " + targetPath + (duplicated ? "（已存在同名作品，追加标记）" : "")
                });
            }

            if (!changed) log("文件无需改名", new[] { entry });
            string mark = duplicated ? "（已存在同名作品）" : "";
            string doneStatus = "已完成" + mark;
            update(Path.GetFileName(current), shownTitle, doneStatus);
            result.Ok = true;
            result.Target = Path.GetFileName(current);
            result.Title = shownTitle;
            result.Status = doneStatus;
            return result;
        }

        private static string NormCase(string path) => (path ?? "").Replace('/', '\\').ToLowerInvariant();
    }
}
