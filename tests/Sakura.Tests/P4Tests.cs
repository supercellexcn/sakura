using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Sakura.Core.Features;
using Sakura.Core.FileOps;
using Sakura.Core.Json;
using Sakura.Core.Networking;
using Sakura.Platform.Networking;

namespace Sakura.Tests
{
    internal static class P4Tests
    {
        public static void Run(string goldenDir, string tempRoot)
        {
            TestRunner.Section("P4 信息补全：DLsite 解析 / 命名 / 作品文件夹 / 抓取 / 传输");
            string goldenPath = Path.Combine(goldenDir, "p4_golden.json");
            if (!File.Exists(goldenPath)) { TestRunner.Check(false, "缺少 p4_golden.json：" + goldenPath); return; }
            JsonObject root = JsonParser.Parse(File.ReadAllText(goldenPath, Encoding.UTF8)).ObjectValue;

            RunParse(root);
            RunCodes(root);
            RunBuildNames(root);
            RunNaming(root);
            RunWorkFolder(root, tempRoot);
            RunWorkFolderName();
            RunWorkflow(tempRoot);
            RunHeaders(root);
            RunDlsiteClient();
            RunHttpAndSocks(tempRoot);
        }

        // ===================== 解析与命名 =====================
        private static void RunParse(JsonObject root)
        {
            JsonObject parse = root.GetObject("parse");
            foreach (JsonValue expectedValue in parse.GetArray("expected"))
            {
                JsonObject expected = expectedValue.ObjectValue;
                string name = expected.GetString("name");
                string html = parse.GetObject("html").GetString(name);
                WorkInfo info;
                try { info = DlsiteAudioInfo.ParseWorkInfo(html); }
                catch (Exception ex)
                {
                    TestRunner.Check(false, $"解析 {name} 抛出异常：{ex.Message}");
                    continue;
                }
                List<string> expVoices = expected.GetArray("voice_actors").Select(v => v.StringValue).ToList();
                bool ok = info.Title == expected.GetString("title")
                    && info.AllAges == expected.GetBool("all_ages")
                    && info.AgeKnown == expected.GetBool("age_known")
                    && info.JpCode == expected.GetString("jp_code")
                    && info.CnCode == expected.GetString("cn_code")
                    && info.VoiceActors.SequenceEqual(expVoices);
                if (!ok)
                    TestRunner.Info($"{name}: title={info.Title}/{expected.GetString("title")} voices=[{string.Join(",", info.VoiceActors)}]/[{string.Join(",", expVoices)}] age={info.AllAges}/{expected.GetBool("all_ages")} ageKnown={info.AgeKnown}/{expected.GetBool("age_known")} jp={info.JpCode}/{expected.GetString("jp_code")} cn={info.CnCode}/{expected.GetString("cn_code")}");
                TestRunner.Check(ok, $"解析 HTML 夹具「{name}」与 Python 完全一致");
            }
        }

        private static void RunCodes(JsonObject root)
        {
            JsonObject codes = root.GetObject("codes");
            int editionOk = 0;
            List<JsonValue> editionCases = codes.GetArray("editions");
            foreach (JsonValue caseValue in editionCases)
            {
                JsonObject c = caseValue.ObjectValue;
                Tuple<string, string> actual = DlsiteAudioInfo.CodesFromApiEditions(c["input"]);
                List<JsonValue> exp = c.GetArray("expected");
                if (actual.Item1 == exp[0].StringValue && actual.Item2 == exp[1].StringValue) editionOk++;
                else TestRunner.Info($"editions 不一致：{JsonWriter.Serialize(c["input"])} → {actual.Item1}/{actual.Item2} vs {exp[0].StringValue}/{exp[1].StringValue}");
            }
            TestRunner.Equal(editionOk, editionCases.Count, "product.json 语言版本解析与旧版一致");

            int extOk = 0;
            List<JsonValue> extCases = codes.GetArray("extract");
            foreach (JsonValue caseValue in extCases)
            {
                string input = caseValue.ArrayValue[0].StringValue;
                JsonValue expected = caseValue.ArrayValue[1];
                string actual = DlsiteAudioInfo.ExtractRjCode(input);
                bool match = expected.IsNull ? actual == null : actual == expected.StringValue;
                if (match) extOk++;
                else TestRunner.Info($"extract({input}) = {actual ?? "null"} vs {(expected.IsNull ? "null" : expected.StringValue)}");
            }
            TestRunner.Equal(extOk, extCases.Count, "作品编号提取与旧版一致");

            int statusOk = 0;
            List<JsonValue> statusCases = codes.GetArray("status");
            foreach (JsonValue caseValue in statusCases)
            {
                int status = caseValue.ArrayValue[0].AsInt();
                JsonValue expected = caseValue.ArrayValue[1];
                string actual = DlsiteAudioInfo.StatusError(status);
                bool match = expected.IsNull ? actual == null : actual == expected.StringValue;
                if (match) statusOk++;
                else TestRunner.Info($"status({status}) = {actual} vs {(expected.IsNull ? "null" : expected.StringValue)}");
            }
            TestRunner.Equal(statusOk, statusCases.Count, "HTTP 状态错误文案与旧版一致");
        }

        private static void RunBuildNames(JsonObject root)
        {
            int ok = 0;
            List<JsonValue> cases = root.GetArray("build_names");
            foreach (JsonValue caseValue in cases)
            {
                JsonObject c = caseValue.ObjectValue;
                List<string> voices = c.GetArray("voices").Select(v => v.StringValue).ToList();
                string actual = DlsiteAudioInfo.BuildFolderName(
                    c.GetString("jp"), c.GetString("cn"), voices, c.GetBool("all_ages"),
                    c.GetString("voice_sep"), c.GetString("all_ages_sep"));
                JsonValue expected = c["expected"];
                bool match = expected.IsNull ? actual == null : actual == expected.StringValue;
                if (match) ok++;
                else TestRunner.Info($"build_folder_name 不一致：实际 {actual ?? "null"} 期望 {(expected.IsNull ? "null" : expected.StringValue)}");
            }
            TestRunner.Equal(ok, cases.Count, "标准文件夹名生成与旧版一致");
            TestRunner.Check(DlsiteAudioInfo.ShouldMarkAllAges(true, new WorkInfo { AllAges = true }) && !DlsiteAudioInfo.ShouldMarkAllAges(false, new WorkInfo { AllAges = true }), "全年龄标记总开关生效");
        }

        private static void RunNaming(JsonObject root)
        {
            JsonObject naming = root.GetObject("naming");
            int splitOk = 0;
            foreach (JsonValue caseValue in naming.GetArray("split"))
            {
                string name = caseValue.ArrayValue[0].StringValue;
                Naming.SplitFileSuffix(name, out string stem, out string suffix);
                if (stem == caseValue.ArrayValue[1].StringValue && suffix == caseValue.ArrayValue[2].StringValue) splitOk++;
                else TestRunner.Info($"split_file_suffix({name}) = {stem}|{suffix} vs {caseValue.ArrayValue[1].StringValue}|{caseValue.ArrayValue[2].StringValue}");
            }
            TestRunner.Equal(splitOk, naming.GetArray("split").Count, "分卷/扩展名拆分与旧版一致");

            int validOk = 0;
            foreach (JsonValue caseValue in naming.GetArray("valid"))
            {
                string input = caseValue.ArrayValue[0].StringValue;
                string expected = caseValue.ArrayValue[1].StringValue;
                string actual = Naming.ToValidFilename(input);
                if (actual == expected) validOk++;
                else TestRunner.Info($"to_valid_filename({input.Replace("\n", "\\n")}) = {actual} vs {expected}");
            }
            TestRunner.Equal(validOk, naming.GetArray("valid").Count, "有效标题名转换与旧版一致");
        }

        // ===================== 作品文件夹 =====================
        private static void RunWorkFolder(JsonObject root, string tempRoot)
        {
            JsonObject wf = root.GetObject("work_folder");
            string sandbox = Path.Combine(tempRoot, "p4-wf");
            Directory.CreateDirectory(sandbox);
            int okCount = 0;
            List<JsonValue> scenarios = wf.GetArray("scenarios");
            foreach (JsonValue scenarioValue in scenarios)
            {
                JsonObject scenario = scenarioValue.ObjectValue;
                string name = scenario.GetString("name");
                string title = scenario.GetString("title");
                string work = Path.Combine(sandbox, name);
                Directory.CreateDirectory(work);
                foreach (KeyValuePair<string, JsonValue> entry in scenario.GetObject("entries"))
                {
                    string rel = entry.Key.Replace('/', '\\');
                    if (rel.EndsWith("\\"))
                    {
                        Directory.CreateDirectory(Path.Combine(work, rel.TrimEnd('\\')));
                    }
                    else
                    {
                        string full = Path.Combine(work, rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(full));
                        File.WriteAllText(full, entry.Value.StringValue, Encoding.UTF8);
                    }
                }
                TitleResult result;
                try { result = WorkFolder.OrganizeTitleFolder(work, title); }
                catch (Exception ex)
                {
                    TestRunner.Check(false, $"作品文件夹场景 {name} 抛出异常：{ex.Message}");
                    continue;
                }
                List<string> tree = Directory.GetFileSystemEntries(work, "*", SearchOption.AllDirectories)
                    .Select(p => pathRelative(work, p) + (Directory.Exists(p) ? "/" : ""))
                    .OrderBy(s => s, StringComparer.Ordinal).ToList();
                List<string> expTree = scenario.GetArray("tree").Select(v => v.StringValue).OrderBy(s => s, StringComparer.Ordinal).ToList();
                bool match = result.Status == scenario.GetString("status")
                    && result.Target == scenario.GetString("target")
                    && result.Detail == scenario.GetString("detail")
                    && result.Ok == scenario.GetBool("ok")
                    && tree.SequenceEqual(expTree, StringComparer.Ordinal);
                if (match) okCount++;
                else TestRunner.Info($"work_folder {name}: status={result.Status}/{scenario.GetString("status")} target={result.Target}/{scenario.GetString("target")} detail={result.Detail}/{scenario.GetString("detail")} tree=[{string.Join(",", tree)}] vs [{string.Join(",", expTree)}]");
            }
            TestRunner.Equal(okCount, scenarios.Count, "标题文件夹整理 13 个场景与旧版一致");

            string rtRoot = Path.Combine(sandbox, "resolve-target");
            Directory.CreateDirectory(rtRoot);
            int rtOk = 0;
            List<JsonValue> samples = wf.GetArray("resolve_target");
            foreach (JsonValue sampleValue in samples)
            {
                JsonObject sample = sampleValue.ObjectValue;
                string sub = Path.Combine(rtRoot, "case" + rtOk + "_" + Guid.NewGuid().ToString("N").Substring(0, 6));
                Directory.CreateDirectory(sub);
                foreach (JsonValue existing in sample.GetArray("existing"))
                {
                    string item = existing.StringValue;
                    // 同名条目可能是文件或目录，重名校验只看存在性
                    File.WriteAllText(Path.Combine(sub, item), "x");
                }
                string target = WorkFolder.ResolveTarget(sub, "Name", out bool duplicated);
                if (Path.GetFileName(target) == sample.GetString("target") && duplicated == sample.GetBool("duplicated")) rtOk++;
                else TestRunner.Info($"resolve_target 不一致：{Path.GetFileName(target)}/{duplicated} vs {sample.GetString("target")}/{sample.GetBool("duplicated")}");
            }
            TestRunner.Equal(rtOk, samples.Count, "重名追加标记与递增序号一致");
        }

        private static string pathRelative(string root, string path)
        {
            string full = Path.GetFullPath(path);
            string basePath = Path.GetFullPath(root).TrimEnd('\\');
            return full.StartsWith(basePath + "\\", StringComparison.OrdinalIgnoreCase)
                ? full.Substring(basePath.Length + 1).Replace('\\', '/')
                : full.Replace('\\', '/');
        }

        // ===================== 流程 =====================
        private static void RunWorkflow(string tempRoot)
        {
            string work = Path.Combine(tempRoot, "p4-workflow");
            Directory.CreateDirectory(work);

            // 1) 文件夹：改名 + 标题文件夹整理 + 全年龄标记 + 更新序列
            string folder = Path.Combine(work, "RJ01234567 元の名前");
            Directory.CreateDirectory(Path.Combine(folder, "audio"));
            File.WriteAllText(Path.Combine(folder, "audio", "track.wav"), "x");
            var updates = new List<string>();
            var logs = new List<Tuple<string, List<string>>>();
            WorkInfo info = new WorkInfo
            {
                VoiceActors = new List<string> { "声優A", "声優B" },
                AllAges = true, AgeKnown = true, Title = "作品: タイトル?", JpCode = "RJ01234567", CnCode = ""
            };
            InfoEntryResult result = InfoCompletionWorkflow.ProcessEntry(
                folder,
                new InfoCompletionOptions { MarkAllAges = true, VoiceSeparator = "-", AllAgesSeparator = "+" },
                rj => { if (rj != "RJ01234567") throw new Exception("RJ 提取错误：" + rj); return info; },
                (action, items) => logs.Add(Tuple.Create(action, items.ToList())),
                u => updates.Add(u.Status));
            string expectedName = "RJ01234567+全年龄-声優A-声優B";
            string expectedFolder = Path.Combine(work, expectedName, "作品： タイトル？");
            TestRunner.Check(result.Ok && result.Target == expectedName && result.Status == "已完成", "文件夹补全成功并生成标准名称");
            TestRunner.Check(Directory.Exists(expectedFolder) && File.Exists(Path.Combine(expectedFolder, "track.wav")), "标题文件夹整理并保留内部内容");
            TestRunner.Check(updates.Count >= 3 && updates[0] == "加载网页中" && updates.Contains("修改中") && updates[updates.Count - 1] == "已完成", "处理阶段更新顺序正确");
            TestRunner.Check(logs.Any(l => l.Item1 == "重命名文件夹") && logs.Any(l => l.Item1 == "整理标题文件夹"), "写入重命名文件夹与整理标题文件夹日志");

            // 2) 文件夹重名：追加 +已存在同名作品
            string dupRoot = Path.Combine(work, "dup");
            Directory.CreateDirectory(dupRoot);
            Directory.CreateDirectory(Path.Combine(dupRoot, "RJ02222222-声優A"));
            string dupSrc = Path.Combine(dupRoot, "RJ02222222 old");
            Directory.CreateDirectory(Path.Combine(dupSrc, "data"));
            File.WriteAllText(Path.Combine(dupSrc, "data", "a.txt"), "a");
            var dupLogs = new List<Tuple<string, List<string>>>();
            InfoEntryResult dupResult = InfoCompletionWorkflow.ProcessEntry(
                dupSrc,
                new InfoCompletionOptions { MarkAllAges = false, VoiceSeparator = "-", AllAgesSeparator = "+" },
                rj => new WorkInfo { VoiceActors = new List<string> { "声優A" }, Title = "タイトル", JpCode = "RJ02222222", CnCode = "", AgeKnown = true },
                (action, items) => dupLogs.Add(Tuple.Create(action, items.ToList())));
            TestRunner.Check(dupResult.Ok && dupResult.Target == "RJ02222222-声優A+已存在同名作品" && dupResult.Status == "已完成（已存在同名作品）", "文件夹重名时追加标记");
            TestRunner.Check(Directory.Exists(Path.Combine(dupRoot, "RJ02222222-声優A+已存在同名作品", "タイトル")), "追加标记后的文件夹内也整理了标题文件夹");
            TestRunner.Check(dupLogs.Any(l => l.Item1 == "重命名文件夹" && l.Item2[0].Contains("（已存在同名作品，追加标记）")), "重名日志包含追加标记说明");

            // 3) 压缩分卷文件：只改外层并保留分卷尾缀
            string partFile = Path.Combine(dupRoot, "RJ03333333 [circle] old.part1.rar");
            File.WriteAllText(partFile, "rar");
            InfoEntryResult fileResult = InfoCompletionWorkflow.ProcessEntry(
                partFile,
                new InfoCompletionOptions { VoiceSeparator = "-", AllAgesSeparator = "+" },
                rj => new WorkInfo { VoiceActors = new List<string> { "声優B" }, Title = "ファイル名", JpCode = "RJ03333333", CnCode = "RJ03333334", AgeKnown = true, AllAges = false },
                (action, items) => { });
            TestRunner.Check(fileResult.Ok && File.Exists(Path.Combine(dupRoot, "RJ03333333+中文+RJ03333334-声優B.part1.rar")) && !File.Exists(partFile), "分卷文件重命名并保留 .part1.rar");

            // 4) 无声优失败
            string noVoice = Path.Combine(work, "RNOVOICE");
            Directory.CreateDirectory(noVoice);
            var failLogs = new List<Tuple<string, List<string>>>();
            InfoEntryResult noVoiceResult = InfoCompletionWorkflow.ProcessEntry(
                noVoice, new InfoCompletionOptions(),
                rj => new WorkInfo { VoiceActors = new List<string>(), Title = "t", AgeKnown = true },
                (action, items) => failLogs.Add(Tuple.Create(action, items.ToList())));
            TestRunner.Check(!noVoiceResult.Ok && noVoiceResult.Status == "失败：页面中未找到声优" && Directory.Exists(noVoice), "页面无声优时失败且不改动目录");
            TestRunner.Check(failLogs.Any(l => l.Item1 == "处理失败" && l.Item2[0].Contains("页面中未找到声优")), "无声优失败写入日志");

            // 5) 网络异常失败
            var netLogs = new List<Tuple<string, List<string>>>();
            InfoEntryResult netResult = InfoCompletionWorkflow.ProcessEntry(
                noVoice, new InfoCompletionOptions(),
                rj => throw new AudioInfoException("网络连接失败：模拟断网"),
                (action, items) => netLogs.Add(Tuple.Create(action, items.ToList())));
            TestRunner.Check(!netResult.Ok && netResult.Status == "失败：网络连接失败：模拟断网", "抓取异常时保留原因");

            // 6) 标题为空：只改名，不整理标题文件夹
            string noTitle = Path.Combine(work, "RJ04444444 old");
            Directory.CreateDirectory(noTitle);
            File.WriteAllText(Path.Combine(noTitle, "keep.txt"), "k");
            InfoEntryResult noTitleResult = InfoCompletionWorkflow.ProcessEntry(
                noTitle, new InfoCompletionOptions { VoiceSeparator = "-", AllAgesSeparator = "+" },
                rj => new WorkInfo { VoiceActors = new List<string> { "声優C" }, Title = "   ", JpCode = "RJ04444444", AgeKnown = true },
                (action, items) => { });
            TestRunner.Check(noTitleResult.Ok && noTitleResult.Status == "已完成：页面未提供标题" && Directory.Exists(Path.Combine(work, "RJ04444444-声優C")) && !Directory.Exists(Path.Combine(work, "RJ04444444-声優C", "声優C")), "无标题时仅改名并提示页面未提供标题");

            // 7) 文件无需改名
            string sameRoot = Path.Combine(work, "same");
            Directory.CreateDirectory(sameRoot);
            string sameFile = Path.Combine(sameRoot, "RJ05555555-声優D.zip");
            File.WriteAllText(sameFile, "zip");
            var sameLogs = new List<Tuple<string, List<string>>>();
            InfoEntryResult sameResult = InfoCompletionWorkflow.ProcessEntry(
                sameFile, new InfoCompletionOptions { VoiceSeparator = "-", AllAgesSeparator = "+" },
                rj => new WorkInfo { VoiceActors = new List<string> { "声優D" }, Title = "タイトル", JpCode = "RJ05555555", AgeKnown = true },
                (action, items) => sameLogs.Add(Tuple.Create(action, items.ToList())));
            TestRunner.Check(sameResult.Ok && sameResult.Status == "已完成" && sameLogs.Any(l => l.Item1 == "文件无需改名"), "名称已匹配的文件不改名并记录日志");

            // 8) 作品文件夹已符合规范（声优顺序不同）：跳过外层改名，只整理内层标题
            string stdRoot = Path.Combine(work, "standard");
            Directory.CreateDirectory(stdRoot);
            string stdName = "RJ06666666+中文+RJ07666666+全年龄-声優B-声優A";
            string stdFolder = Path.Combine(stdRoot, stdName);
            Directory.CreateDirectory(stdFolder);
            File.WriteAllText(Path.Combine(stdFolder, "track.txt"), "x");
            var stdLogs = new List<Tuple<string, List<string>>>();
            InfoEntryResult stdResult = InfoCompletionWorkflow.ProcessEntry(
                stdFolder,
                new InfoCompletionOptions { MarkAllAges = true, VoiceSeparator = "-", AllAgesSeparator = "+" },
                rj => new WorkInfo
                {
                    VoiceActors = new List<string> { "声優A", "声優B" }, AllAges = true, AgeKnown = true,
                    Title = "標準タイトル", JpCode = "RJ06666666", CnCode = "RJ07666666"
                },
                (action, items) => stdLogs.Add(Tuple.Create(action, items.ToList())));
            TestRunner.Check(stdResult.Ok && stdResult.Status == "已完成" && stdResult.Target == stdName,
                "已规范的作品文件夹不改外层名并完成补全");
            TestRunner.Check(Directory.Exists(stdFolder) && !Directory.Exists(Path.Combine(stdRoot, "RJ06666666+中文+RJ07666666+全年龄-声優A-声優B")),
                "已规范的作品文件夹保留原名且不生成新的外层名");
            TestRunner.Check(Directory.Exists(Path.Combine(stdFolder, "標準タイトル")) && File.Exists(Path.Combine(stdFolder, "標準タイトル", "track.txt")),
                "已规范的作品文件夹内整理标题文件夹");
            TestRunner.Check(!stdLogs.Any(l => l.Item1 == "重命名文件夹") && stdLogs.Any(l => l.Item1 == "文件夹已符合规范"),
                "已规范的作品文件夹只记录跳过外层改名与整理标题日志");

            // 9) 页面无声优（下架/字段缺失）且外层已规范：不失败，只整理内层标题
            string offName = "RJ07777777-声優Z";
            string offFolder = Path.Combine(stdRoot, offName);
            Directory.CreateDirectory(offFolder);
            File.WriteAllText(Path.Combine(offFolder, "voice.wav"), "v");
            var offLogs = new List<Tuple<string, List<string>>>();
            InfoEntryResult offResult = InfoCompletionWorkflow.ProcessEntry(
                offFolder,
                new InfoCompletionOptions { MarkAllAges = true, VoiceSeparator = "-", AllAgesSeparator = "+" },
                rj => new WorkInfo { VoiceActors = new List<string>(), Title = "下架作品", JpCode = "RJ07777777", AgeKnown = false },
                (action, items) => offLogs.Add(Tuple.Create(action, items.ToList())));
            TestRunner.Check(offResult.Ok && offResult.Status == "已完成" && offResult.Target == offName,
                "页面无声优但作品文件夹已规范时只整理标题");
            TestRunner.Check(Directory.Exists(Path.Combine(offFolder, "下架作品")) && File.Exists(Path.Combine(offFolder, "下架作品", "voice.wav")),
                "无声优时标题文件夹仍被整理");
            TestRunner.Check(offLogs.Any(l => l.Item1 == "文件夹已符合规范") && !offLogs.Any(l => l.Item1 == "处理失败"),
                "无声优已规范时记录跳过外层改名而非失败");

            // 10) 外层不规范（缺声优段）：仍按生成名改名
            string fixName = "RJ08888888+全年龄";
            string fixFolder = Path.Combine(stdRoot, fixName);
            Directory.CreateDirectory(fixFolder);
            File.WriteAllText(Path.Combine(fixFolder, "a.txt"), "a");
            var fixLogs = new List<Tuple<string, List<string>>>();
            InfoEntryResult fixResult = InfoCompletionWorkflow.ProcessEntry(
                fixFolder,
                new InfoCompletionOptions { MarkAllAges = true, VoiceSeparator = "-", AllAgesSeparator = "+" },
                rj => new WorkInfo
                {
                    VoiceActors = new List<string> { "声優C", "声優D" }, AllAges = true, AgeKnown = true,
                    Title = "修正标题", JpCode = "RJ08888888", CnCode = ""
                },
                (action, items) => fixLogs.Add(Tuple.Create(action, items.ToList())));
            string fixedName = "RJ08888888+全年龄-声優C-声優D";
            TestRunner.Check(fixResult.Ok && fixResult.Target == fixedName && Directory.Exists(Path.Combine(stdRoot, fixedName, "修正标题")),
                "外层不规范（缺声优）时照常改名为规范名并整理标题");
            TestRunner.Check(fixLogs.Any(l => l.Item1 == "重命名文件夹"), "外层不规范时记录重命名文件夹日志");
        }

        // ===================== 作品文件夹规范判定 =====================
        private static void RunWorkFolderName()
        {
            var actors = new List<string> { "声優A", "声優B" };
            // 完整规范名
            TestRunner.Check(WorkFolderName.IsStandard("RJ01234567+中文+RJ07654321+全年龄-声優A-声優B", "RJ01234567", "RJ07654321", true, false, actors, "-", "+"),
                "规范判定：完整规范名通过");
            // 声优顺序不敏感 + 编号大小写不敏感
            TestRunner.Check(WorkFolderName.IsStandard("rj01234567+中文+rj07654321+全年龄-声優B-声優A", "RJ01234567", "RJ07654321", true, false, actors, "-", "+"),
                "规范判定：声优顺序与编号大小写不敏感");
            // 非全年龄：不带全年龄标记为规范，带全年龄标记且页面已确认非全年龄则不规范
            TestRunner.Check(WorkFolderName.IsStandard("RJ01234567-声優A-声優B", "RJ01234567", "", false, true, actors, "-", "+"),
                "规范判定：非全年龄不带全年龄标记通过");
            TestRunner.Check(!WorkFolderName.IsStandard("RJ01234567+全年龄-声優A-声優B", "RJ01234567", "", false, true, actors, "-", "+"),
                "规范判定：非全年龄带全年龄标记判为不规范");
            TestRunner.Check(WorkFolderName.IsStandard("RJ01234567+全年龄-声優A-声優B", "RJ01234567", "", false, false, actors, "-", "+"),
                "规范判定：年龄未知时允许保留全年龄标记");
            // 无声优信息的页面：不校验声优段
            TestRunner.Check(WorkFolderName.IsStandard("RJ01234567+中文+RJ07654321+全年龄-旧声优名", "RJ01234567", "RJ07654321", true, false, new List<string>(), "-", "+"),
                "规范判定：页面无声优时不校验声优段");
            // 页面无中文编号但文件夹保留了旧中文编号
            TestRunner.Check(WorkFolderName.IsStandard("RJ01234567+中文+RJ07654321+全年龄-声優A-声優B", "RJ01234567", "", true, false, actors, "-", "+"),
                "规范判定：页面缺中文编号时允许保留已有中文段");
            // 页面中文编号与文件夹不一致
            TestRunner.Check(!WorkFolderName.IsStandard("RJ01234567+中文+RJ07654321+全年龄-声優A-声優B", "RJ01234567", "RJ09999999", true, false, actors, "-", "+"),
                "规范判定：中文编号不一致判为不规范");
            // 声优缺失 / 多余
            TestRunner.Check(!WorkFolderName.IsStandard("RJ01234567+全年龄-声優A", "RJ01234567", "", true, false, actors, "-", "+"),
                "规范判定：缺声优判为不规范");
            TestRunner.Check(!WorkFolderName.IsStandard("RJ01234567+全年龄-声優A-声優B-声優C", "RJ01234567", "", true, false, actors, "-", "+"),
                "规范判定：多出声优判为不规范");
            // 编号开头/前缀
            TestRunner.Check(!WorkFolderName.IsStandard("RJ01234567 old", "RJ01234567", "", false, false, actors, "-", "+"),
                "规范判定：编号后接旧名判为不规范");
            TestRunner.Check(!WorkFolderName.IsStandard("RJ012345678-声優A-声優B", "RJ01234567", "", false, false, actors, "-", "+"),
                "规范判定：编号前缀截断不误判");
            // 多字符分隔符
            TestRunner.Check(WorkFolderName.IsStandard("RJ01234567+全年龄／声優A／声優B", "RJ01234567", "", true, false, actors, "／", "+"),
                "规范判定：多字符声优分隔符可解析");
            // 空值
            TestRunner.Check(!WorkFolderName.IsStandard("", "RJ01234567", "", true, false, actors, "-", "+"), "规范判定：空文件夹名不规范");
            TestRunner.Check(!WorkFolderName.IsStandard("RJ01234567+全年龄-声優A-声優B", "", "", true, false, actors, "-", "+"), "规范判定：无编号信息不规范");
        }

        private static void RunHeaders(JsonObject root)
        {
            JsonObject headers = root.GetObject("constants").GetObject("headers");
            TestRunner.Check(DlsiteHeaders.UserAgent == headers.GetString("User-Agent"), "抓取 User-Agent 与旧版一致");
            TestRunner.Check(DlsiteHeaders.Accept == headers.GetString("Accept"), "抓取 Accept 与旧版一致");
            TestRunner.Check(DlsiteHeaders.AcceptLanguage == headers.GetString("Accept-Language"), "抓取 Accept-Language 与旧版一致");
            TestRunner.Check(DlsiteHeaders.Referer == headers.GetString("Referer"), "抓取 Referer 与旧版一致");
            JsonObject constants = root.GetObject("constants");
            TestRunner.Check(DlsiteAudioInfo.TestRj == constants.GetString("test_rj"), "连通性测试编号与旧版一致");
            TestRunner.Check(DlsiteAudioInfo.ApiUrlTemplate == constants.GetString("api_url"), "API 地址模板与旧版一致");
            TestRunner.Check(DlsiteAudioInfo.PageUrlTemplate == constants.GetString("page_url"), "作品页地址模板与旧版一致");
        }

        // ===================== DlsiteClient 重试与回退（假会话） =====================
        private sealed class FakeSession : IDlsiteHttpSession
        {
            private readonly Func<string, HttpFetchResult> _handler;
            public readonly List<string> Urls = new List<string>();
            public readonly List<int> Timeouts = new List<int>();
            public bool Disposed;
            public FakeSession(Func<string, HttpFetchResult> handler) { _handler = handler; }
            public HttpFetchResult Get(string url, int timeoutSeconds, CancellationToken token = default(CancellationToken))
            {
                lock (Urls) { Urls.Add(url); Timeouts.Add(timeoutSeconds); }
                return _handler(url);
            }
            public void Dispose() { Disposed = true; }
        }

        private static HttpFetchResult Resp(int status, string body, bool failed = false, string kind = "", string message = "")
        {
            return new HttpFetchResult { StatusCode = status, Body = body, ContentType = "text/html", Failed = failed, ErrorKind = kind, ErrorMessage = message };
        }

        private static void RunDlsiteClient()
        {
            const string apiRj = "https://www.dlsite.com/maniax/api/=/product.json?workno=RJ12345678";
            const string apiCn = "https://www.dlsite.com/maniax/api/=/product.json?workno=RJ12345679";
            const string pageManiax = "https://www.dlsite.com/maniax/work/=/product_id/RJ12345678.html";
            const string pageHome = "https://www.dlsite.com/home/work/=/product_id/RJ12345678.html";

            // 1) API 中文标题 + 404 切分区 + 页面无声优字段时用 API 年龄（age_known=false）
            string apiJson = "[{\"workno\":\"RJ12345678\",\"work_name\":\"日本語API名\",\"age_category\":1,\"language_editions\":[{\"workno\":\"RJ12345678\",\"lang\":\"JPN\",\"label\":\"日本語版\"},{\"workno\":\"RJ12345679\",\"lang\":\"CHI_HANS\",\"label\":\"简体中文版\"}]}]";
            string cnJson = "[{\"workno\":\"RJ12345679\",\"work_name\":\"中文标题\"}]";
            string homeHtml = "<html><body><h1 id=\"work_name\">ページタイトル</h1><div class=\"c-productInfo__item\"><dt class=\"c-productInfo__key\">声優</dt><dd class=\"c-productInfo__value\">声優Z</dd></div></body></html>";
            FakeSession session = null;
            session = new FakeSession(url =>
            {
                if (url == apiRj) return Resp(200, apiJson);
                if (url == apiCn) return Resp(200, cnJson);
                if (url == pageManiax) return Resp(404, "");
                if (url == pageHome) return Resp(200, homeHtml);
                return Resp(500, "unexpected " + url);
            });
            var starts = new List<long>();
            var sleeps = new List<int>();
            var client = new DlsiteClient(
                new ProxyConfig { Mode = ProxyConfig.ModeDirect },
                p => session,
                (ms, token) => { sleeps.Add(ms); return Task.CompletedTask; });
            WorkInfo info = client.Fetch(" rj12345678 ", 20, 3);
            TestRunner.Check(info.Title == "中文标题", "标题优先使用简中翻译标题");
            TestRunner.Check(info.JpCode == "RJ12345678" && info.CnCode == "RJ12345679", "语言版本编号来自 product.json");
            TestRunner.Check(info.AllAges && info.AgeKnown, "页面没有年龄字段时回退 API age_category");
            TestRunner.Check(info.VoiceActors.SequenceEqual(new[] { "声優Z" }), "声优来自作品页规格表");
            TestRunner.Check(session.Urls.SequenceEqual(new[] { apiRj, apiCn, pageManiax, pageHome }), "请求顺序：主 API → 中文 API → maniax → home");
            TestRunner.Check(sleeps.Count == 0, "404 切换分区不触发重试等待");
            TestRunner.Check(session.Disposed, "抓取结束释放会话");
            TestRunner.Check(session.Timeouts.Take(2).All(t => t == 15) && session.Timeouts.Skip(2).All(t => t == 20), "API 超时 15 秒、作品页超时 20 秒");

            // 2) 403 不重试
            var session403 = new FakeSession(url => url.Contains("product.json")
                ? Resp(200, "[{\"workno\":\"RJ12345678\",\"work_name\":\"\",\"language_editions\":[]}]")
                : Resp(403, ""));
            var sleeps403 = new List<int>();
            DlsiteClient client403 = new DlsiteClient(null, p => session403, (ms, token) => { sleeps403.Add(ms); return Task.CompletedTask; });
            AudioInfoException ex403 = null;
            try { client403.Fetch("RJ12345678"); } catch (AudioInfoException ex) { ex403 = ex; }
            TestRunner.Check(ex403 != null && ex403.Message == "无法获取 DLsite 页面：HTTP 403：站点拒绝了请求，可能需要更换代理节点", "403 错误文案与旧版一致");
            TestRunner.Check(sleeps403.Count == 0 && session403.Urls.Count(u => u.Contains("/work/")) == 1, "403 不重试");

            // 3) 404 两个分区都不存在
            var session404 = new FakeSession(url => url.Contains("product.json") ? Resp(200, "[]") : Resp(404, ""));
            var sleeps404 = new List<int>();
            AudioInfoException ex404 = null;
            try
            {
                new DlsiteClient(null, p => session404, (ms, token) => { sleeps404.Add(ms); return Task.CompletedTask; })
                    .Fetch("RJ12345678");
            }
            catch (AudioInfoException ex) { ex404 = ex; }
            TestRunner.Check(ex404 != null && ex404.Message == "无法获取 DLsite 页面：HTTP 404：作品不存在或已下架" && sleeps404.Count == 0, "404 两个分区都不存在且不重试");

            // 4) 500 重试 3 次并等待 2 次（2~4 秒）
            var session500 = new FakeSession(url => url.Contains("product.json") ? Resp(200, "[]") : Resp(500, ""));
            var sleeps500 = new List<int>();
            AudioInfoException ex500 = null;
            try
            {
                new DlsiteClient(null, p => session500, (ms, token) => { sleeps500.Add(ms); return Task.CompletedTask; })
                    .Fetch("RJ12345678");
            }
            catch (AudioInfoException ex) { ex500 = ex; }
            TestRunner.Equal(session500.Urls.Count(u => u.Contains("/work/")), 3, "HTTP 500 共尝试 3 次");
            TestRunner.Check(sleeps500.Count == 2 && sleeps500.All(ms => ms >= 2000 && ms <= 4000), "重试间隔 2~4 秒且只等待 2 次");
            TestRunner.Check(ex500 != null && ex500.Message == "无法获取 DLsite 页面：HTTP 500：站点或代理网关异常", "500 耗尽文案一致");

            // 5) 传输错误映射
            var sessionTimeout = new FakeSession(url => url.Contains("product.json")
                ? Resp(200, "[]")
                : Resp(0, "", true, "timeout", "请求超时"));
            var sleepsTimeout = new List<int>();
            AudioInfoException exTimeout = null;
            try
            {
                new DlsiteClient(null, p => sessionTimeout, (ms, token) => { sleepsTimeout.Add(ms); return Task.CompletedTask; })
                    .Fetch("RJ12345678", 20, 2);
            }
            catch (AudioInfoException ex) { exTimeout = ex; }
            TestRunner.Check(exTimeout != null && exTimeout.Message == "无法获取 DLsite 页面：请求超时" && sleepsTimeout.Count == 1, "超时错误映射并重试");

            var sessionProxy = new FakeSession(url => url.Contains("product.json") ? Resp(200, "[]") : Resp(0, "", true, "proxy", "无法连接代理 1.2.3.4:1080"));
            AudioInfoException exProxy = null;
            try
            {
                new DlsiteClient(null, p => sessionProxy, (ms, token) => Task.CompletedTask).Fetch("RJ12345678", 20, 1);
            }
            catch (AudioInfoException ex) { exProxy = ex; }
            TestRunner.Check(exProxy != null && exProxy.Message == "无法获取 DLsite 页面：代理连接失败：无法连接代理 1.2.3.4:1080", "代理错误映射一致");

            // 6) API 完全失败时页面数据兜底
            string legacyHtml = "<html><head><title>旧タイトル [RJ12345678] | DLsite</title></head><body>"
                + "<div class=\"c-productInfo__item\"><dt class=\"c-productInfo__key\">声優</dt><dd class=\"c-productInfo__value\">声優Q</dd></div>"
                + "<div class=\"c-productInfo__item\"><dt class=\"c-productInfo__key\">年齢指定</dt><dd class=\"c-productInfo__value\">全年齢</dd></div>"
                + "<a class=\"c-workEdition__item\" href=\"/x/product_id/RJ88888888.html\"><span class=\"c-workEdition__itemLabel\">繁體中文版</span></a>"
                + "</body></html>";
            var sessionFallback = new FakeSession(url =>
            {
                if (url.Contains("product.json")) return Resp(500, "boom");
                return Resp(200, legacyHtml);
            });
            WorkInfo fallback = new DlsiteClient(null, p => sessionFallback, (ms, token) => Task.CompletedTask).Fetch("RJ12345678", 20, 1);
            TestRunner.Check(fallback.Title == "旧タイトル" && fallback.AllAges && fallback.JpCode == "RJ12345678" && fallback.CnCode == "RJ88888888", "API 失败时由页面解析兜底");

            // 7) 非法编号
            AudioInfoException invalid = null;
            try { new DlsiteClient(null, p => new FakeSession(u => Resp(200, "")), (ms, t) => Task.CompletedTask).Fetch("abc"); }
            catch (AudioInfoException ex) { invalid = ex; }
            TestRunner.Check(invalid != null && invalid.Message == "作品编号不合法：ABC", "非法作品编号被拒绝");
            AudioInfoException empty = null;
            try { new DlsiteClient(null, p => new FakeSession(u => Resp(200, "")), (ms, t) => Task.CompletedTask).Fetch("  "); }
            catch (AudioInfoException ex) { empty = ex; }
            TestRunner.Check(empty != null && empty.Message == "作品编号不合法：空", "空作品编号提示");

            // 8) 默认会话工厂选择
            using (IDlsiteHttpSession socks = DlsiteClient.DefaultSessionFactory(new ProxyConfig { Mode = ProxyConfig.ModeCustom, Scheme = ProxyConfig.SchemeSocks5, Host = "127.0.0.1", Port = 1 }))
                TestRunner.Check(socks is Socks5HttpSession, "SOCKS5 代理使用自实现会话");
            using (IDlsiteHttpSession http = DlsiteClient.DefaultSessionFactory(new ProxyConfig { Mode = ProxyConfig.ModeDirect }))
                TestRunner.Check(http is HttpClientSession, "直连 / HTTP 代理使用 HttpClient 会话");
        }

        // ===================== 本地 HTTP / SOCKS5 模拟 =====================
        private sealed class RequestRecord
        {
            public string RequestLine = "";
            public string Method = "";
            public string Target = "";
            public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public string Header(string name) => Headers.TryGetValue(name, out string value) ? value : "";
        }

        private sealed class MockHttpServer : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly CancellationTokenSource _cts = new CancellationTokenSource();
            private readonly List<RequestRecord> _requests = new List<RequestRecord>();
            public int Port { get; }
            public string ChunkedBody = "日本語のチャンク応答テストです。";
            public readonly List<RequestRecord> Requests = new List<RequestRecord>();

            public MockHttpServer()
            {
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                Task.Run(AcceptLoop);
            }

            private void AcceptLoop()
            {
                while (!_cts.IsCancellationRequested)
                {
                    TcpClient client;
                    try { client = _listener.AcceptTcpClient(); }
                    catch (Exception) { break; }
                    Task.Run(() => Handle(client));
                }
            }

            private void Handle(TcpClient client)
            {
                try
                {
                    using (client)
                    using (NetworkStream stream = client.GetStream())
                    {
                        var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, true);
                        string requestLine = reader.ReadLine();
                        if (string.IsNullOrEmpty(requestLine)) return;
                        var record = new RequestRecord { RequestLine = requestLine };
                        string firstLine;
                        while (!string.IsNullOrEmpty(firstLine = reader.ReadLine()))
                        {
                            int colon = firstLine.IndexOf(':');
                            if (colon <= 0) continue;
                            string name = firstLine.Substring(0, colon).Trim();
                            string value = firstLine.Substring(colon + 1).Trim();
                            record.Headers[name] = record.Headers.TryGetValue(name, out string old) ? old + "; " + value : value;
                        }
                        string[] parts = requestLine.Split(' ');
                        record.Method = parts[0];
                        record.Target = parts.Length > 1 ? parts[1] : "/";
                        lock (_requests) _requests.Add(record);
                        string route = record.Target;
                        if (Uri.TryCreate(route, UriKind.Absolute, out Uri absolute)) route = absolute.PathAndQuery;

                        if (route.StartsWith("/slow", StringComparison.Ordinal))
                        {
                            Thread.Sleep(2500);
                            WriteResponse(stream, 200, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("late"));
                        }
                        else if (route.StartsWith("/redirect", StringComparison.Ordinal))
                        {
                            byte[] body = Encoding.UTF8.GetBytes("go");
                            WriteRaw(stream, "HTTP/1.1 302 Found\r\nLocation: /final\r\nContent-Type: text/plain\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n", body);
                        }
                        else if (route.StartsWith("/setcookie", StringComparison.Ordinal))
                        {
                            byte[] body = Encoding.UTF8.GetBytes("cookie set");
                            WriteRaw(stream, "HTTP/1.1 200 OK\r\nSet-Cookie: session=abc; Path=/\r\nContent-Type: text/plain\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n", body);
                        }
                        else if (route.StartsWith("/chunked", StringComparison.Ordinal))
                        {
                            byte[] data = Encoding.UTF8.GetBytes(ChunkedBody);
                            using (var ms = new MemoryStream())
                            {
                                byte[] header = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n");
                                ms.Write(header, 0, header.Length);
                                int pos = 0;
                                while (pos < data.Length)
                                {
                                    int take = Math.Min(7, data.Length - pos);
                                    byte[] sizeLine = Encoding.ASCII.GetBytes(take.ToString("x", CultureInfo.InvariantCulture) + "\r\n");
                                    ms.Write(sizeLine, 0, sizeLine.Length);
                                    ms.Write(data, pos, take);
                                    ms.Write(new byte[] { (byte)'\r', (byte)'\n' }, 0, 2);
                                    pos += take;
                                }
                                byte[] tail = Encoding.ASCII.GetBytes("0\r\nX-Trailer: 1\r\n\r\n");
                                ms.Write(tail, 0, tail.Length);
                                byte[] bytes = ms.ToArray();
                                stream.Write(bytes, 0, bytes.Length);
                            }
                        }
                        else if (route.StartsWith("/notfound", StringComparison.Ordinal))
                        {
                            WriteResponse(stream, 404, "text/plain", Encoding.UTF8.GetBytes("nf"));
                        }
                        else if (route.StartsWith("/err500", StringComparison.Ordinal))
                        {
                            WriteResponse(stream, 500, "text/plain", Encoding.UTF8.GetBytes("err"));
                        }
                        else if (route.StartsWith("/final", StringComparison.Ordinal))
                        {
                            WriteResponse(stream, 200, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("final"));
                        }
                        else if (route.StartsWith("/gbk", StringComparison.Ordinal))
                        {
                            byte[] body = Encoding.GetEncoding(936).GetBytes("中文编码");
                            WriteRaw(stream, "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=gbk\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n", body);
                        }
                        else
                        {
                            WriteResponse(stream, 200, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("ok:" + route));
                        }
                    }
                }
                catch (Exception) { }
            }

            private static void WriteRaw(Stream stream, string head, byte[] body)
            {
                byte[] headBytes = Encoding.UTF8.GetBytes(head);
                stream.Write(headBytes, 0, headBytes.Length);
                if (body != null && body.Length > 0) stream.Write(body, 0, body.Length);
                stream.Flush();
            }

            private static void WriteResponse(Stream stream, int status, string contentType, byte[] body)
            {
                string reason = status == 200 ? "OK" : status == 404 ? "Not Found" : status == 500 ? "Internal Server Error" : "Status";
                string head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
                WriteRaw(stream, head, body);
            }

            public List<RequestRecord> Snapshot()
            {
                lock (_requests) return _requests.ToList();
            }

            public void Dispose()
            {
                _cts.Cancel();
                try { _listener.Stop(); } catch (Exception) { }
            }
        }

        private sealed class MockSocks5Server : IDisposable
        {
            public enum AuthMode { NoAuth, RequireAuth, NoAcceptable }
            private readonly TcpListener _listener;
            private readonly CancellationTokenSource _cts = new CancellationTokenSource();
            public int Port { get; }
            public AuthMode Mode = AuthMode.NoAuth;
            public string ExpectedUser = "";
            public string ExpectedPass = "";
            public string LastUser = "";
            public string LastPass = "";
            public string LastTargetHost = "";
            public int LastTargetPort;
            public bool SawAuthMethod;
            private readonly object _lock = new object();

            public MockSocks5Server()
            {
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                Task.Run(AcceptLoop);
            }

            private void AcceptLoop()
            {
                while (!_cts.IsCancellationRequested)
                {
                    TcpClient client;
                    try { client = _listener.AcceptTcpClient(); }
                    catch (Exception) { break; }
                    Task.Run(() => Handle(client));
                }
            }

            private static byte[] ReadExact(Stream stream, int count)
            {
                byte[] buffer = new byte[count];
                int offset = 0;
                while (offset < count)
                {
                    int read = stream.Read(buffer, offset, count - offset);
                    if (read <= 0) throw new IOException("closed");
                    offset += read;
                }
                return buffer;
            }

            private void Handle(TcpClient client)
            {
                TcpClient upstream = null;
                try
                {
                    using (client)
                    using (NetworkStream stream = client.GetStream())
                    {
                        stream.ReadTimeout = 5000;
                        byte[] head = ReadExact(stream, 2);
                        int methodCount = head[1];
                        byte[] methods = ReadExact(stream, methodCount);
                        bool hasAuth = methods.Contains((byte)2);
                        bool hasNone = methods.Contains((byte)0);
                        if (Mode == AuthMode.NoAcceptable)
                        {
                            stream.Write(new byte[] { 5, 0xFF }, 0, 2);
                            return;
                        }
                        if (Mode == AuthMode.RequireAuth && hasAuth)
                        {
                            lock (_lock) SawAuthMethod = true;
                            stream.Write(new byte[] { 5, 2 }, 0, 2);
                            byte[] authHead = ReadExact(stream, 2);
                            string user = Encoding.UTF8.GetString(ReadExact(stream, authHead[1]));
                            string pass = Encoding.UTF8.GetString(ReadExact(stream, ReadExact(stream, 1)[0]));
                            lock (_lock) { LastUser = user; LastPass = pass; }
                            bool ok = user == ExpectedUser && pass == ExpectedPass;
                            stream.Write(new byte[] { 1, (byte)(ok ? 0 : 1) }, 0, 2);
                            if (!ok) return;
                        }
                        else
                        {
                            if (!hasNone && !hasAuth)
                            {
                                stream.Write(new byte[] { 5, 0xFF }, 0, 2);
                                return;
                            }
                            stream.Write(new byte[] { 5, 0 }, 0, 2);
                        }

                        byte[] request = ReadExact(stream, 4);
                        if (request[1] != 1)
                        {
                            stream.Write(new byte[] { 5, 7, 0, 1, 0, 0, 0, 0, 0, 0 }, 0, 10);
                            return;
                        }
                        string targetHost;
                        if (request[3] == 1)
                        {
                            targetHost = new IPAddress(ReadExact(stream, 4)).ToString();
                        }
                        else if (request[3] == 3)
                        {
                            int length = ReadExact(stream, 1)[0];
                            targetHost = Encoding.UTF8.GetString(ReadExact(stream, length));
                        }
                        else
                        {
                            targetHost = new IPAddress(ReadExact(stream, 16)).ToString();
                        }
                        byte[] portBytes = ReadExact(stream, 2);
                        int targetPort = (portBytes[0] << 8) | portBytes[1];
                        lock (_lock) { LastTargetHost = targetHost; LastTargetPort = targetPort; }

                        upstream = new TcpClient();
                        upstream.Connect(targetHost, targetPort);
                        stream.Write(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 0, 0 }, 0, 10);
                        stream.Flush();

                        NetworkStream upStream = upstream.GetStream();
                        var t1 = Task.Run(() => Pump(stream, upStream, upstream.Client));
                        var t2 = Task.Run(() => Pump(upStream, stream, client.Client));
                        Task.WaitAll(new[] { t1, t2 }, 8000);
                    }
                }
                catch (Exception) { }
                finally
                {
                    try { upstream?.Close(); } catch (Exception) { }
                }
            }

            private static void Pump(Stream from, Stream to, Socket toSocket)
            {
                try
                {
                    byte[] buffer = new byte[8192];
                    int read;
                    while ((read = from.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        to.Write(buffer, 0, read);
                        to.Flush();
                    }
                    try { toSocket.Shutdown(SocketShutdown.Send); } catch (Exception) { }
                }
                catch (Exception) { }
            }

            public void Dispose()
            {
                _cts.Cancel();
                try { _listener.Stop(); } catch (Exception) { }
            }
        }

        private static void RunHttpAndSocks(string tempRoot)
        {
            using (var origin = new MockHttpServer())
            {
                string baseUrl = "http://127.0.0.1:" + origin.Port;

                // ---------- 直连（HttpClient 会话）----------
                using (var direct = new HttpClientSession(new ProxyConfig { Mode = ProxyConfig.ModeDirect }))
                {
                    HttpFetchResult ok = direct.Get(baseUrl + "/chunked", 5);
                    TestRunner.Check(!ok.Failed && ok.StatusCode == 200 && ok.Body == origin.ChunkedBody, "直连读取 chunked 响应并正确解码 UTF-8");
                    RequestRecord first = origin.Snapshot().Last();
                    TestRunner.Check(first.Header("User-Agent") == DlsiteHeaders.UserAgent, "直连请求携带旧版 User-Agent");
                    TestRunner.Check(first.Header("Referer") == DlsiteHeaders.Referer, "直连请求携带 Referer");

                    HttpFetchResult redirect = direct.Get(baseUrl + "/redirect", 5);
                    TestRunner.Check(!redirect.Failed && redirect.StatusCode == 200 && redirect.Body == "final", "直连自动跟随 302 重定向");

                    HttpFetchResult cookie = direct.Get(baseUrl + "/setcookie", 5);
                    HttpFetchResult afterCookie = direct.Get(baseUrl + "/echo", 5);
                    RequestRecord echo = origin.Snapshot().Last();
                    TestRunner.Check(!cookie.Failed && !afterCookie.Failed && echo.Header("Cookie").Contains("session=abc"), "会话保留服务器下发的 Cookie");

                    HttpFetchResult gbk = direct.Get(baseUrl + "/gbk", 5);
                    TestRunner.Check(!gbk.Failed && gbk.Body == "中文编码", "非 UTF-8 的 charset 正确解码");

                    HttpFetchResult notFound = direct.Get(baseUrl + "/notfound", 5);
                    TestRunner.Check(!notFound.Failed && notFound.StatusCode == 404, "直连返回 404 状态");

                    HttpFetchResult timeout = direct.Get(baseUrl + "/slow", 1);
                    TestRunner.Check(timeout.Failed && timeout.ErrorKind == "timeout" && timeout.ErrorMessage == "请求超时", "直连请求超时归类为 timeout");
                }

                // ---------- 自定义 HTTP 代理（模拟代理直接应答）----------
                using (var proxy = new MockHttpServer())
                {
                    var cfg = new ProxyConfig
                    {
                        Mode = ProxyConfig.ModeCustom, Scheme = ProxyConfig.SchemeHttp,
                        Host = "127.0.0.1", Port = proxy.Port, Username = "u", Password = "p"
                    };
                    using (var viaProxy = new HttpClientSession(cfg))
                    {
                        HttpFetchResult proxied = viaProxy.Get("http://example.invalid/hello", 5);
                        TestRunner.Check(!proxied.Failed && proxied.StatusCode == 200 && proxied.Body == "ok:/hello", "自定义 HTTP 代理请求经由代理返回");
                        RequestRecord record = proxy.Snapshot().FirstOrDefault();
                        TestRunner.Check(record != null && record.Target == "http://example.invalid/hello", "HTTP 代理收到绝对 URI 请求");
                        string expectedAuth = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("u:p"));
                        TestRunner.Check(record != null && record.Header("Proxy-Authorization") == expectedAuth, "HTTP 代理预发 Basic 认证头");
                    }
                }

                // ---------- 自实现 SOCKS5（无认证）----------
                using (var socks = new MockSocks5Server { Mode = MockSocks5Server.AuthMode.NoAuth })
                {
                    var cfg = new ProxyConfig
                    {
                        Mode = ProxyConfig.ModeCustom, Scheme = ProxyConfig.SchemeSocks5,
                        Host = "127.0.0.1", Port = socks.Port
                    };
                    using (var session = new Socks5HttpSession(cfg))
                    {
                        HttpFetchResult ok = session.Get(baseUrl + "/chunked", 5);
                        TestRunner.Check(!ok.Failed && ok.StatusCode == 200 && ok.Body == origin.ChunkedBody, "SOCKS5 链路读取 chunked 响应");
                        TestRunner.Check(socks.LastTargetHost == "127.0.0.1" && socks.LastTargetPort == origin.Port, "SOCKS5 CONNECT 目标正确");
                        TestRunner.Check(!socks.SawAuthMethod, "无认证代理不触发用户密码协商");

                        HttpFetchResult redirect = session.Get(baseUrl + "/redirect", 5);
                        TestRunner.Check(!redirect.Failed && redirect.StatusCode == 200 && redirect.Body == "final", "SOCKS5 链路跟随 302 重定向");

                        session.Get(baseUrl + "/setcookie", 5);
                        HttpFetchResult echo = session.Get(baseUrl + "/echo", 5);
                        RequestRecord last = origin.Snapshot().Last();
                        TestRunner.Check(!echo.Failed && last.Header("Cookie").Contains("session=abc") && last.Header("Cookie").Contains("adultchecked=1"), "SOCKS5 链路回带服务器 Cookie 与初始 Cookie");
                        TestRunner.Check(last.Header("User-Agent") == DlsiteHeaders.UserAgent && last.Header("Referer") == DlsiteHeaders.Referer, "SOCKS5 链路携带旧版请求头");

                        HttpFetchResult gbk = session.Get(baseUrl + "/gbk", 5);
                        TestRunner.Check(!gbk.Failed && gbk.Body == "中文编码", "SOCKS5 链路按 charset 解码");

                        HttpFetchResult nf = session.Get(baseUrl + "/notfound", 5);
                        HttpFetchResult err = session.Get(baseUrl + "/err500", 5);
                        TestRunner.Check(!nf.Failed && nf.StatusCode == 404 && !err.Failed && err.StatusCode == 500, "SOCKS5 链路返回 404/500 状态");

                        HttpFetchResult timeout = session.Get(baseUrl + "/slow", 1);
                        TestRunner.Check(timeout.Failed && timeout.ErrorKind == "timeout" && timeout.ErrorMessage == "请求超时", "SOCKS5 链路超时归类为 timeout");
                    }
                }

                // ---------- 自实现 SOCKS5（用户名密码认证）----------
                using (var socks = new MockSocks5Server
                {
                    Mode = MockSocks5Server.AuthMode.RequireAuth,
                    ExpectedUser = "user", ExpectedPass = "p@ss 词"
                })
                {
                    var cfg = new ProxyConfig
                    {
                        Mode = ProxyConfig.ModeCustom, Scheme = ProxyConfig.SchemeSocks5,
                        Host = "127.0.0.1", Port = socks.Port, Username = "user", Password = "p@ss 词"
                    };
                    using (var session = new Socks5HttpSession(cfg))
                    {
                        HttpFetchResult ok = session.Get(baseUrl + "/final", 5);
                        TestRunner.Check(!ok.Failed && ok.Body == "final", "SOCKS5 用户名密码认证成功");
                        TestRunner.Check(socks.SawAuthMethod && socks.LastUser == "user" && socks.LastPass == "p@ss 词", "SOCKS5 RFC 1929 凭据与编码一致");
                    }
                    var badCfg = new ProxyConfig
                    {
                        Mode = ProxyConfig.ModeCustom, Scheme = ProxyConfig.SchemeSocks5,
                        Host = "127.0.0.1", Port = socks.Port, Username = "user", Password = "wrong"
                    };
                    using (var badSession = new Socks5HttpSession(badCfg))
                    {
                        HttpFetchResult bad = badSession.Get(baseUrl + "/final", 5);
                        TestRunner.Check(bad.Failed && bad.ErrorKind == "proxy" && bad.ErrorMessage.Contains("认证失败"), "SOCKS5 认证失败归类为 proxy");
                    }
                }

                // ---------- 代理不可达 ----------
                var tmpListener = new TcpListener(IPAddress.Loopback, 0);
                tmpListener.Start();
                int closedPort = ((IPEndPoint)tmpListener.LocalEndpoint).Port;
                tmpListener.Stop();
                var closedCfg = new ProxyConfig
                {
                    Mode = ProxyConfig.ModeCustom, Scheme = ProxyConfig.SchemeSocks5,
                    Host = "127.0.0.1", Port = closedPort
                };
                using (var refused = new Socks5HttpSession(closedCfg))
                {
                    HttpFetchResult fail = refused.Get(baseUrl + "/final", 8);
                    TestRunner.Check(fail.Failed && fail.ErrorKind == "proxy" && fail.ErrorMessage.Contains("无法连接代理"),
                        "SOCKS5 代理不可达归类为 proxy" + (fail.Failed ? $"（实际 {fail.ErrorKind}：{fail.ErrorMessage}）" : "（未失败）"));
                }
            }
        }
    }
}
