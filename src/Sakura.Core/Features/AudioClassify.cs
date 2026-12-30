using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sakura.Core.FileOps;

namespace Sakura.Core.Features
{
    /// <summary>按声优优先级归类作品文件夹（对应旧版 core/audio_classify.py）。</summary>
    public static class AudioClassify
    {
        public static readonly string[] CvPriority =
        {
            "柚木つばめ", "秋野かえで", "逢坂成美", "浅木式", "みもりあいの", "大山チロル", "小花衣こっこ",
            "分倍河原シホ", "高梨はなみ", "涼花みなせ", "御崎ひより", "兎月りりむ", "御子柴泉", "涼貴涼",
            "餅梨あむ", "陽向葵ゅか", "浪実みお", "天知遥", "御苑生メイ", "山田じぇみ子", "乙倉ゅい", "丹下桜"
        };

        public const string VoiceSeparator = "-";
        public const string UnknownFolder = "未知";
        public const string CooperationSuffix = "+合作";
        public const string DuplicateSuffix = "+同名";

        public static int PriorityRank(string voiceActor)
        {
            int index = Array.IndexOf(CvPriority, voiceActor);
            return index >= 0 ? index : CvPriority.Length;
        }

        public static string ClassifyFolderName(string folderName)
        {
            string[] parts = (folderName ?? "").Split(new[] { VoiceSeparator }, StringSplitOptions.None)
                .Select(p => p.Trim()).ToArray();
            if (parts.Length < 2) return UnknownFolder;
            var voiceActors = parts.Skip(1).Where(p => p.Length > 0).ToList();
            if (voiceActors.Count == 0) return UnknownFolder;
            // 稳定排序：优先级相同的声优保持名称中出现的先后顺序。
            var sorted = voiceActors.Select((name, idx) => new { name, idx, rank = PriorityRank(name) })
                .OrderBy(x => x.rank).ThenBy(x => x.idx).Select(x => x.name).ToList();
            string folder = sorted[0];
            if (sorted.Count > 1) folder += CooperationSuffix;
            return folder;
        }

        public static string UniqueTargetPath(string parent, string name)
        {
            string candidate = Path.Combine(parent, name);
            if (!Exists(candidate)) return candidate;
            candidate = Path.Combine(parent, name + DuplicateSuffix);
            int index = 1;
            while (Exists(candidate))
            {
                candidate = Path.Combine(parent, name + DuplicateSuffix + "(" + index + ")");
                index++;
            }
            return candidate;
        }

        private static bool Exists(string path) => Fs.Exists(path);
    }
}
