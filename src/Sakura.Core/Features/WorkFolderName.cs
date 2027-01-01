using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Sakura.Core.FileOps;

namespace Sakura.Core.Features
{
    /// <summary>
    /// 作品文件夹「已符合规范」的结构校验（信息补全用）。
    /// 规范结构：日文编号 [+中文+中文编号] [+全年龄] [声优分隔符 + 声优...]。
    /// 只要求页面确实提供的成分：非全年龄 / 无中文版（页面没给出中文编号）时对应段可缺省，
    /// 页面无声优（下架或字段缺失）时不校验声优段并保留现有内容；
    /// 声优顺序、编号大小写不敏感，文件夹里保留页面未提供的旧中文编号也视为合规。
    /// </summary>
    public static class WorkFolderName
    {
        private const string CnMarker = "+中文+";
        private const string AllAgesLabel = "全年龄";
        private static readonly Regex LeadingCode = new Regex("^(?:RJ|RE|VJ|BJ)\\d{6,8}", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <param name="folderName">现有作品文件夹名（不含父目录）。</param>
        /// <param name="jpCode">页面给出的日文编号（缺省时由调用方回退为文件夹提取的编号）。</param>
        /// <param name="cnCode">页面给出的中文版编号，可为空。</param>
        /// <param name="requireAllAges">本次生成规范名时是否要求带「全年龄」标记。</param>
        /// <param name="forbidAllAges">页面已确认不是全年龄且本次不标记时，带「全年龄」视为不规范。</param>
        /// <param name="voiceActors">页面声优列表；为空时不校验声优段。</param>
        /// <param name="voiceSeparator">声优分隔符。</param>
        /// <param name="allAgesSeparator">全年龄分隔符。</param>
        public static bool IsStandard(
            string folderName,
            string jpCode,
            string cnCode,
            bool requireAllAges,
            bool forbidAllAges,
            IEnumerable<string> voiceActors,
            string voiceSeparator,
            string allAgesSeparator)
        {
            string name = (folderName ?? "").Trim();
            string code = (jpCode ?? "").Trim();
            if (name.Length == 0 || code.Length == 0) return false;
            if (!StartsWithCode(name, code)) return false;

            string rest = name.Substring(code.Length);

            // 1) 可选中文段：+中文+中文编号
            if (rest.StartsWith(CnMarker, StringComparison.Ordinal))
            {
                string afterCn = rest.Substring(CnMarker.Length);
                Match cnMatch = LeadingCode.Match(afterCn);
                if (!cnMatch.Success) return false;
                string folderCn = cnMatch.Value;
                string pageCn = (cnCode ?? "").Trim();
                // 页面给出中文编号时必须一致；页面没给出时允许保留文件夹里已有的中文版本
                if (pageCn.Length > 0 && !string.Equals(folderCn, pageCn, StringComparison.OrdinalIgnoreCase)) return false;
                rest = afterCn.Substring(folderCn.Length);
            }

            // 2) 可选全年龄段：全年龄分隔符 + 全年龄
            string allAgesToken = (allAgesSeparator ?? "") + AllAgesLabel;
            bool hasAllAges = false;
            if (allAgesToken.Length > AllAgesLabel.Length && rest.StartsWith(allAgesToken, StringComparison.Ordinal))
            {
                hasAllAges = true;
                rest = rest.Substring(allAgesToken.Length);
            }
            if (requireAllAges && !hasAllAges) return false;
            if (forbidAllAges && hasAllAges) return false;

            // 3) 声优段
            List<string> actors = (voiceActors ?? Enumerable.Empty<string>())
                .Select(actor => Naming.SanitizeComponent(actor))
                .Where(actor => actor.Length > 0)
                .ToList();
            if (actors.Count == 0) return true;

            string sep = voiceSeparator ?? "";
            if (sep.Length == 0)
                return string.Equals(rest, string.Join("", actors), StringComparison.OrdinalIgnoreCase);
            if (!rest.StartsWith(sep, StringComparison.Ordinal)) return false;

            string voicePart = rest.Substring(sep.Length);
            List<string> folderVoices = voicePart.Split(new[] { sep }, StringSplitOptions.None)
                .Select(voice => voice.Trim())
                .ToList();
            if (folderVoices.Count != actors.Count) return false;
            folderVoices.Sort(StringComparer.OrdinalIgnoreCase);
            actors.Sort(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < actors.Count; i++)
                if (!string.Equals(folderVoices[i], actors[i], StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        private static bool StartsWithCode(string name, string code)
        {
            if (name.Length < code.Length) return false;
            if (!string.Equals(name.Substring(0, code.Length), code, StringComparison.OrdinalIgnoreCase)) return false;
            // 避免 RJ0123456 误配 RJ01234567 这类前缀截断
            return name.Length == code.Length || !char.IsDigit(name[code.Length]);
        }
    }
}
