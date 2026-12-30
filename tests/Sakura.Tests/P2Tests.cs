using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Sakura.Core.Features;
using Sakura.Core.FileOps;
using Sakura.Core.Json;

namespace Sakura.Tests
{
    internal static class P2Tests
    {
        private static string Rel(string root, string path) => PathUtil.RelativeUnder(root, path) ?? path;
        private static string Slash(string text) => (text ?? "").Replace('\\', '/');

        public static void Run(string goldenDir, string tempRoot)
        {
            string path = Path.Combine(goldenDir, "p2_golden.json");
            if (!File.Exists(path)) { TestRunner.Check(false, "缺少 p2_golden.json：" + path); return; }
            JsonObject root = JsonParser.Parse(File.ReadAllText(path, Encoding.UTF8)).ObjectValue;

            RunGarbled(root.GetObject("garbled"), Path.Combine(tempRoot, "p2-garbled"));
            RunClassify(root.GetObject("classify"));
            RunFolderCompare(root.GetObject("folder_compare"), Path.Combine(tempRoot, "p2-cmp"));
            RunNoSound(root.GetObject("no_sound"), Path.Combine(tempRoot, "p2-nosound"));
            RunBatch(root.GetObject("batch"), Path.Combine(tempRoot, "p2-batch"));
            RunFlac(root.GetObject("flac"), Path.Combine(tempRoot, "p2-flac"));
        }

        // ===================== 乱码恢复 =====================
        private static void RunGarbled(JsonObject golden, string work)
        {
            TestRunner.Section("P2 乱码恢复：FixEncoding / 收集 / 执行");
            int funcOk = 0;
            foreach (JsonValue value in golden.GetArray("func_cases"))
            {
                JsonObject c = value.ObjectValue;
                string input = c.GetString("input");
                string expected = c["expected"].IsNull ? null : c.GetString("expected");
                string got = GarbledRestore.FixEncoding(input);
                if (got == expected) funcOk++;
                else TestRunner.Info($"FixEncoding('{input}') 期望 {(expected ?? "null")}，实际 {(got ?? "null")}");
            }
            TestRunner.Check(funcOk == golden.GetArray("func_cases").Count, $"乱码恢复函数与 Python 一致（{funcOk}/{golden.GetArray("func_cases").Count}）");

            Directory.CreateDirectory(work);
            foreach (JsonValue value in golden.GetArray("collect"))
            {
                string full = Path.Combine(work, value.ObjectValue.GetString("rel"));
                Directory.CreateDirectory(Path.GetDirectoryName(full));
                File.WriteAllText(full, "x");
            }
            List<GarbledRenameItem> collected = GarbledRestore.CollectRenames(work);
            var expectedCollect = golden.GetArray("collect").Select(v => v.ObjectValue).ToList();
            TestRunner.Equal(collected.Count, expectedCollect.Count, "收集待恢复项数量");
            var byRel = collected.ToDictionary(i => Rel(work, i.Path), StringComparer.Ordinal);
            int mismatches = 0;
            foreach (JsonObject exp in expectedCollect)
            {
                string rel = exp.GetString("rel");
                if (!byRel.TryGetValue(rel, out GarbledRenameItem got)) { mismatches++; continue; }
                if (got.Kind != exp.GetString("kind") || got.NewName != exp.GetString("new_name") ||
                    got.Valid != exp.GetBool("valid") || got.Reason != exp.GetString("reason")) mismatches++;
            }
            TestRunner.Equal(mismatches, 0, "收集结果（类型/新名/有效/原因）与 Python 一致");

            List<GarbledRenameItem> applied = GarbledRestore.ApplyRenames(work);
            var statusByRel = applied.ToDictionary(i => Rel(work, i.Path), i => i.Status, StringComparer.Ordinal);
            int statusBad = 0;
            foreach (JsonValue v in golden.GetArray("apply"))
                if (!statusByRel.TryGetValue(v.ObjectValue.GetString("rel"), out string st) || st != v.ObjectValue.GetString("status")) statusBad++;
            TestRunner.Equal(statusBad, 0, "执行状态与 Python 一致");

            var finalTree = new List<string>();
            foreach (string entry in Directory.GetFileSystemEntries(work, "*", SearchOption.AllDirectories)) finalTree.Add(Rel(work, entry));
            finalTree.Sort((a, b) => string.CompareOrdinal(Slash(a), Slash(b)));
            var expectedTree = golden.GetArray("final_tree").Select(v => Slash(v.AsString())).OrderBy(x => x, StringComparer.Ordinal).ToList();
            TestRunner.Check(finalTree.Select(Slash).SequenceEqual(expectedTree), "恢复后的磁盘目录树与 Python 一致");
        }

        // ===================== 声优归类 =====================
        private static void RunClassify(JsonObject golden)
        {
            TestRunner.Section("P2 声优归类：固定优先级与命名规则");
            int bad = 0;
            foreach (JsonValue value in golden.GetArray("cases"))
            {
                JsonObject c = value.ObjectValue;
                string got = AudioClassify.ClassifyFolderName(c.GetString("name"));
                string exp = c.GetString("expected");
                if (got != exp) { bad++; TestRunner.Info($"归类 '{c.GetString("name")}' 期望 {exp}，实际 {got}"); }
            }
            TestRunner.Equal(bad, 0, "归类结果与 Python 一致");
            TestRunner.Equal(AudioClassify.CvPriority.Length, 22, "优先级表 22 人");
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sakura-classify-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(System.IO.Path.Combine(dir, "声优"), "x");
                string first = AudioClassify.UniqueTargetPath(dir, "声优");
                TestRunner.Equal(System.IO.Path.GetFileName(first), "声优+同名", "重名追加 +同名");
                File.WriteAllText(first, "x");
                string second = AudioClassify.UniqueTargetPath(dir, "声优");
                TestRunner.Equal(System.IO.Path.GetFileName(second), "声优+同名(1)", "再次重名追加 +同名(1)");
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        // ===================== 文件夹对比 =====================
        private static void RunFolderCompare(JsonObject golden, string work)
        {
            TestRunner.Section("P2 文件夹对比：双向差集、折叠、校验与搬运");
            string a = System.IO.Path.Combine(work, "a"), b = System.IO.Path.Combine(work, "b");
            foreach (string d in new[] { "common/child", "only_a/x/y", "only_a/z", "only_b", "CaseDir/inside" }) Directory.CreateDirectory(System.IO.Path.Combine(a, d));
            foreach (string d in new[] { "common/other", "only_b/q", "casedir/inside" }) Directory.CreateDirectory(System.IO.Path.Combine(b, d));
            File.WriteAllText(System.IO.Path.Combine(a, "only_a", "f.txt"), "a");
            File.WriteAllText(System.IO.Path.Combine(b, "only_b", "q", "g.txt"), "b");

            FolderComparison cmp = FolderCompare.CompareRoots(a, b);
            var expected = golden.GetArray("differences").Select(v => v.ObjectValue).ToList();
            TestRunner.Equal(cmp.Differences.Count, expected.Count, "差异总数");
            int bad = 0;
            for (int i = 0; i < Math.Min(cmp.Differences.Count, expected.Count); i++)
            {
                FolderDifference got = cmp.Differences[i];
                JsonObject exp = expected[i];
                string expectedRel = Slash(exp.GetString("relative")), gotRel = Slash(got.Relative);
                string expectedSource = Slash(exp.GetString("source_rel")), gotSource = Slash(Rel(got.Side == "a" ? a : b, got.Source));
                string expectedTarget = Slash(exp.GetString("target_rel")), gotTarget = Slash(Rel(got.Side == "a" ? b : a, got.Target));
                if (got.Side != exp.GetString("side") || expectedRel != gotRel || expectedSource != gotSource ||
                    expectedTarget != gotTarget || got.Folded != exp.GetBool("folded"))
                {
                    bad++;
                    TestRunner.Info($"差异[{i}] 期望 {exp.GetString("side")}:{expectedRel} folded={exp.GetBool("folded")}，实际 {got.Side}:{gotRel} folded={got.Folded}");
                }
            }
            TestRunner.Equal(bad, 0, "差异条目顺序与字段与 Python 一致");
            TestRunner.Equal(cmp.Executable().Count, 4, "折叠后真正需要搬运 4 项");
            TestRunner.Equal(cmp.OnlyIn("a").Count, 5, "A 独有 5 项（含折叠子项）");
            TestRunner.Equal(cmp.OnlyIn("b").Count, 2, "B 独有 2 项");
            TestRunner.Check(FolderCompare.FoldNested(new[] { "x", "x/y", "x/y/z", "z", "a/b" }).SequenceEqual(new[] { "a/b", "x", "z" }), "嵌套折叠保留最上层并按归一化路径排序");

            TestRunner.Equal(FolderCompare.ValidateRoots(a, b, out string err), true, "两个独立目录校验通过");
            FolderCompare.ValidateRoots(a, a, out err); TestRunner.Equal(err, "两个文件夹不能相同。", "相同目录被拒绝");
            FolderCompare.ValidateRoots(a, System.IO.Path.Combine(a, "only_a"), out err); TestRunner.Equal(err, "两个文件夹不能互相包含，请选择两个独立的目录。", "互相包含被拒绝");
            FolderCompare.ValidateRoots("", b, out err); TestRunner.Equal(err, "请选择两个文件夹。", "空目录被拒绝");

            TransferOutcome copy = FolderCompare.TransferFolder(a, b, System.IO.Path.Combine("only_a"), FolderCompare.ModeCopy);
            TestRunner.Check(copy.Ok && copy.Status == "已完成：已复制", "复制 A 独有文件夹成功");
            TestRunner.Check(Directory.Exists(System.IO.Path.Combine(b, "only_a", "x", "y")) && Directory.Exists(System.IO.Path.Combine(a, "only_a", "x", "y")), "复制后两端都有嵌套目录");
            TransferOutcome skip = FolderCompare.TransferFolder(a, b, "only_a", FolderCompare.ModeCopy);
            TestRunner.Check(skip.Ok && skip.Status == "已跳过：目标已存在", "目标已存在时跳过");
            TransferOutcome move = FolderCompare.TransferFolder(b, a, "only_b/q", FolderCompare.ModeMove);
            TestRunner.Check(move.Ok && move.Status == "已完成：已移动", "移动 B 独有文件夹成功");
            TestRunner.Check(Directory.Exists(System.IO.Path.Combine(a, "only_b", "q")) && !Directory.Exists(System.IO.Path.Combine(b, "only_b", "q")), "移动后源端不再保留");
            TransferOutcome badRel = FolderCompare.TransferFolder(a, b, "../escape", FolderCompare.ModeCopy);
            TestRunner.Check(!badRel.Ok && badRel.Status == "失败：非法相对路径", "越界相对路径被拒绝");
            TransferOutcome missing = FolderCompare.TransferFolder(a, b, "not-exists", FolderCompare.ModeCopy);
            TestRunner.Check(!missing.Ok && missing.Status == "失败：源文件夹已不存在", "源不存在返回失败");
        }

        // ===================== 无音效文件夹 =====================
        private static void RunNoSound(JsonObject golden, string work)
        {
            TestRunner.Section("P2 删除无音效：匹配、剪枝、上下文树与删除守卫");
            string root = System.IO.Path.Combine(work, "root");
            foreach (string d in new[]
            {
                "RJ001/作品A/SEなし", "RJ001/作品A/SEなし/嵌套命中/無音效", "RJ001/作品B/普通文件夹/NoSE",
                "RJ001/作品B/普通文件夹/sub/効果音なし", "RJ001/作品C/ＮｏＳＥ", "RJ002/nose_lower",
                "RJ002/作品D/其他", "RJ003/無音效"
            }) Directory.CreateDirectory(System.IO.Path.Combine(root, d));

            int normBad = 0;
            foreach (JsonValue v in golden.GetArray("normalize"))
                if (NoSoundFolders.NormalizeKeyword(v.ObjectValue.GetString("input")) != v.ObjectValue.GetString("expected")) normBad++;
            TestRunner.Equal(normBad, 0, "关键词 NFKC + casefold 归一化与 Python 一致");
            TestRunner.Check(NoSoundFolders.ParseKeywords(" A \n\nB\nA\nC ").SequenceEqual(new[] { "A", "B", "C" }), "关键词解析去空行去重保序");
            TestRunner.Check(NoSoundFolders.DefaultKeywords.SequenceEqual(golden.GetArray("default_keywords").Select(v => v.AsString())), "11 个默认关键词一致");

            List<FolderMatch> matches = NoSoundFolders.FindMatchingFolders(root, NoSoundFolders.DefaultKeywords);
            var expected = golden.GetArray("matches").Select(v => v.ObjectValue).ToList();
            TestRunner.Equal(matches.Count, expected.Count, "命中文件夹数量");
            int bad = 0;
            for (int i = 0; i < Math.Min(matches.Count, expected.Count); i++)
            {
                JsonObject exp = expected[i];
                if (Slash(Rel(root, matches[i].Path)) != Slash(exp.GetString("rel")) || matches[i].Keyword != exp.GetString("keyword") ||
                    Slash(Rel(root, matches[i].ContextRoot)) != Slash(exp.GetString("context_rel")))
                {
                    bad++;
                    TestRunner.Info($"命中[{i}] 期望 {exp.GetString("rel")} / {exp.GetString("keyword")}，实际 {Rel(root, matches[i].Path)} / {matches[i].Keyword}");
                }
            }
            TestRunner.Equal(bad, 0, "命中路径/关键词/上下文根与 Python 一致（含命中后剪枝）");

            string rjRoot = System.IO.Path.Combine(root, "RJ001");
            string target = System.IO.Path.Combine(rjRoot, "作品A", "SEなし");
            ContextTreeNode tree = NoSoundFolders.BuildContextTree(rjRoot, target);
            JsonObject expectedTree = golden.GetObject("tree");
            int treeBad = 0;
            CompareTree(tree, expectedTree, rjRoot, ref treeBad);
            TestRunner.Equal(treeBad, 0, "上下文树（名称/角色/路径/裁剪）与 Python 一致");
            TestRunner.Check(tree.Role == "ancestor", "上下文树根节点角色为 ancestor");
            ContextTreeNode smallTree = NoSoundFolders.BuildContextTree(rjRoot, target, maxNodes: 2);
            TestRunner.Check(smallTree.Truncated || smallTree.Children.Any(c => c.Truncated), "节点预算受限时产生截断标记");

            // 删除守卫
            DeleteOutcome rootDelete = NoSoundFolders.DeleteFolder(root, root, p => Tuple.Create(true, ""));
            TestRunner.Check(!rootDelete.Ok && rootDelete.Reason == "不能删除扫描根目录", "拒绝删除扫描根目录");
            DeleteOutcome outside = NoSoundFolders.DeleteFolder(work, root, p => Tuple.Create(true, ""));
            TestRunner.Check(!outside.Ok && outside.Reason == "目标不在扫描目录内", "拒绝删除扫描目录外路径");
            DeleteOutcome missing = NoSoundFolders.DeleteFolder(System.IO.Path.Combine(root, "not-there"), root, p => Tuple.Create(true, ""));
            TestRunner.Check(!missing.Ok && missing.Reason == "文件夹不存在或已不是目录", "目标不存在时拒绝");

            string trashDir = System.IO.Path.Combine(work, "trash");
            Directory.CreateDirectory(trashDir);
            string victim = System.IO.Path.Combine(root, "RJ002", "nose_lower");
            DeleteOutcome trashed = NoSoundFolders.DeleteFolder(victim, root, p =>
            {
                string dest = System.IO.Path.Combine(trashDir, System.IO.Path.GetFileName(p));
                Directory.Move(p, dest);
                return Tuple.Create(true, "");
            });
            TestRunner.Check(trashed.Ok && trashed.Method == "已移入回收站" && !Directory.Exists(victim) && Directory.Exists(System.IO.Path.Combine(trashDir, "nose_lower")), "本地目录交给回收站实现并记录已移入回收站");
            DeleteOutcome failedTrash = NoSoundFolders.DeleteFolder(System.IO.Path.Combine(root, "RJ003", "無音效"), root, p => Tuple.Create(false, "被占用"));
            TestRunner.Check(!failedTrash.Ok && failedTrash.Reason == "被占用", "回收站失败时返回原因");

            string perm = System.IO.Path.Combine(work, "perm");
            Directory.CreateDirectory(System.IO.Path.Combine(perm, "sub"));
            string roFile = System.IO.Path.Combine(perm, "sub", "ro.txt");
            File.WriteAllText(roFile, "x");
            File.SetAttributes(roFile, FileAttributes.ReadOnly);
            Tuple<bool, string> removed = NoSoundFolders.RemoveTreePermanently(perm);
            TestRunner.Check(removed.Item1 && !Directory.Exists(perm), "永久删除可清理只读文件");
        }

        private static void CompareTree(ContextTreeNode node, JsonObject expected, string rjRoot, ref int bad)
        {
            if (node.Name != expected.GetString("name") || node.Role != expected.GetString("role") ||
                node.IsDir != expected.GetBool("is_dir") || node.Truncated != expected.GetBool("truncated"))
            {
                bad++;
                if (bad <= 6) TestRunner.Info($"树节点不一致：期望 {expected.GetString("name")}/{expected.GetString("role")}，实际 {node.Name}/{node.Role}");
                return;
            }
            string pathRel = string.IsNullOrEmpty(node.Path) ? "" : Slash(Rel(rjRoot, node.Path));
            string expPathRel = Slash(expected.GetString("path_rel"));
            if (expPathRel == ".") expPathRel = "";
            if (pathRel != expPathRel) bad++;
            List<JsonValue> expChildren = expected.GetArray("children");
            if (node.Children.Count != expChildren.Count) { bad++; return; }
            for (int i = 0; i < node.Children.Count; i++) CompareTree(node.Children[i], expChildren[i].ObjectValue, rjRoot, ref bad);
        }

        // ===================== 批量重命名 =====================
        private static void RunBatch(JsonObject golden, string work)
        {
            TestRunner.Section("P2 批量重命名：24 个规则/冲突/排序场景与 Python 计划一致");
            Directory.CreateDirectory(work);
            DateTime fixedTime = DateTimeOffset.FromUnixTimeSeconds(1700000000).UtcDateTime;
            string csvPath = System.IO.Path.Combine(work, "names.csv");
            File.WriteAllText(csvPath, "名称,备注\n甲,a\n乙,b\n丙,c\n", new UTF8Encoding(false));

            // 每个场景只建一棵与 Python 夹具同名的基准树，避免 {parent}/{folder:1} 与文件大小不一致。
            var plans = golden.GetArray("plans").Select(v => v.ObjectValue).ToList();
            var scenarioPlans = plans.ToDictionary(p => p.GetString("name"), p => p, StringComparer.Ordinal);
            var trees = new Dictionary<string, string>(StringComparer.Ordinal);
            string ScenarioOf(string planName)
            {
                if (planName.StartsWith("replace_regex", StringComparison.Ordinal)) return "regex";
                if (planName.StartsWith("list_mapping", StringComparison.Ordinal)) return "listing";
                if (planName.StartsWith("sort_", StringComparison.Ordinal)) return "sorting";
                return "basic";
            }
            var templateNames = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                { "basic", "preset_audio_norm" }, { "regex", "replace_regex_groups" },
                { "listing", "list_mapping" }, { "sorting", "sort_name" }
            };
            foreach (string scenario in new[] { "basic", "regex", "listing", "sorting" })
            {
                string folder = System.IO.Path.Combine(work, scenario);
                trees[scenario] = folder;
                Directory.CreateDirectory(folder);
                foreach (JsonObject exp in scenarioPlans[templateNames[scenario]].GetArray("items").Select(v => v.ObjectValue).Where(i => i.GetBool("is_dir")))
                    Directory.CreateDirectory(System.IO.Path.Combine(folder, exp.GetString("source_rel")));
                foreach (JsonObject exp in scenarioPlans[templateNames[scenario]].GetArray("items").Select(v => v.ObjectValue).Where(i => !i.GetBool("is_dir")))
                {
                    string rel = exp.GetString("source_rel");
                    string full = System.IO.Path.Combine(folder, rel);
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full));
                    File.WriteAllText(full, rel); // Python make_tree 写入内容即相对路径/文件名
                }
                foreach (string entry in Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories))
                {
                    if (Directory.Exists(entry)) Directory.SetLastWriteTimeUtc(entry, fixedTime);
                    else File.SetLastWriteTimeUtc(entry, fixedTime);
                }
                Directory.SetLastWriteTimeUtc(folder, fixedTime);
            }

            int scenariosOk = 0, itemCount = 0;
            foreach (JsonObject plan in plans)
            {
                string name = plan.GetString("name");
                string folder = trees[ScenarioOf(name)];
                List<JsonObject> expItems = plan.GetArray("items").Select(v => v.ObjectValue).ToList();

                RenameOptions options = ReadOptions(plan.GetObject("options"), csvPath, name.StartsWith("list_mapping", StringComparison.Ordinal));
                List<Rule> rules = BatchRename.RulesFromJson(JsonWriter.Serialize(JsonValue.From(plan.GetArray("rules"))));
                List<RenameItem> items;
                try { items = BatchRename.BuildPlan(folder, rules, options); }
                catch (Exception ex) { TestRunner.Check(false, $"场景 {name} 抛出异常：{ex.Message}"); continue; }

                int diffs = 0;
                if (items.Count != expItems.Count)
                {
                    diffs++;
                    TestRunner.Info($"场景 {name} 数量不同：期望 {expItems.Count}，实际 {items.Count}");
                }
                for (int i = 0; i < Math.Min(items.Count, expItems.Count); i++)
                {
                    itemCount++;
                    RenameItem got = items[i];
                    JsonObject exp = expItems[i];
                    string gotRel = Slash(Rel(folder, got.Source));
                    bool same = gotRel == Slash(exp.GetString("source_rel")) &&
                                got.OriginalName == exp.GetString("original") &&
                                got.TargetName == exp.GetString("target") &&
                                got.Status == exp.GetString("status") &&
                                got.Reason == exp.GetString("reason") &&
                                got.Selected == exp.GetBool("selected") &&
                                got.Index == exp.GetInt("index") &&
                                got.GroupIndex == exp.GetInt("group_index");
                    if (!same)
                    {
                        diffs++;
                        if (diffs <= 3)
                            TestRunner.Info($"场景 {name} 第 {i} 项不同：\n    期望 {exp.GetString("original")} -> {exp.GetString("target")} [{exp.GetString("status")}] {exp.GetString("reason")}\n    实际 {got.OriginalName} -> {got.TargetName} [{got.Status}] {got.Reason}");
                    }
                }
                if (diffs == 0) scenariosOk++;
            }
            TestRunner.Equal(scenariosOk, plans.Count, $"全部 {plans.Count} 个重命名计划场景与 Python 一致（共 {itemCount} 条）");

            // 规则 JSON 往返
            var presets = BatchRename.BuiltinPresets();
            TestRunner.Equal(presets.Count, 5, "内置 5 个预设");
            string json = BatchRename.RulesToJson(presets["音声规范化"]);
            TestRunner.Equal(BatchRename.RulesFromJson(json).Count, 3, "规则 JSON 往返数量");

            // 执行 / 快照 / 清单 / 撤销
            string applyDir = System.IO.Path.Combine(work, "apply-test");
            Directory.CreateDirectory(applyDir);
            File.WriteAllText(System.IO.Path.Combine(applyDir, "x.txt"), "x");
            File.WriteAllText(System.IO.Path.Combine(applyDir, "y.txt"), "y");
            var rules2 = new List<Rule> { BatchRename.NewRule("template", "template", "{num:3}{ext}") };
            var opts2 = new RenameOptions();
            List<RenameItem> plan2 = BatchRename.BuildPlan(applyDir, rules2, opts2);
            TestRunner.Check(plan2.All(i => i.Status == BatchRename.StatusOk && i.TargetName != i.OriginalName), "模板编号计划全部可执行");
            // 修改一个文件后快照校验应报告问题
            System.Threading.Thread.Sleep(20);
            File.SetLastWriteTimeUtc(System.IO.Path.Combine(applyDir, "x.txt"), DateTime.UtcNow.AddMinutes(1));
            TestRunner.Check(BatchRename.VerifySnapshot(plan2).Count == 1, "预览后文件变化会被快照校验发现");
            plan2 = BatchRename.BuildPlan(applyDir, rules2, opts2);
            ApplyResult applied = BatchRename.ApplyPlan(plan2, opts2);
            TestRunner.Check(applied.Ok && applied.Applied.Count == 2, "两步临时名执行成功");
            TestRunner.Check(File.Exists(System.IO.Path.Combine(applyDir, "001.txt")) && File.Exists(System.IO.Path.Combine(applyDir, "002.txt")) && !File.Exists(System.IO.Path.Combine(applyDir, "x.txt")), "执行后磁盘为目标文件名");
            string manifest = System.IO.Path.Combine(work, "manifest.json");
            BatchRename.ExportManifest(manifest, applied.Applied, applyDir, rules2, opts2);
            List<RenameItem> loaded = BatchRename.LoadManifest(manifest);
            TestRunner.Equal(loaded.Count, 2, "撤销清单加载 2 条");
            ApplyResult undone = BatchRename.UndoManifest(loaded);
            TestRunner.Check(undone.Ok && File.Exists(System.IO.Path.Combine(applyDir, "x.txt")) && File.Exists(System.IO.Path.Combine(applyDir, "y.txt")) && !File.Exists(System.IO.Path.Combine(applyDir, "001.txt")), "跨会话清单撤销恢复原名");

            // 冲突策略与取消回滚
            string conflictDir = System.IO.Path.Combine(work, "conflict-test");
            Directory.CreateDirectory(conflictDir);
            File.WriteAllText(System.IO.Path.Combine(conflictDir, "a.txt"), "a");
            File.WriteAllText(System.IO.Path.Combine(conflictDir, "b.txt"), "b");
            var rep = new List<Rule> { BatchRename.NewRule("replace", "find", "a", "replace", "b") };
            List<RenameItem> cplan = BatchRename.BuildPlan(conflictDir, rep, new RenameOptions { ConflictPolicy = "suffix" });
            TestRunner.Equal(cplan.First(i => i.OriginalName == "a.txt").TargetName, "b (1).txt", "冲突自动追加序号");
            var cancelFlag = false;
            var rules3 = new List<Rule> { BatchRename.NewRule("template", "template", "{num:3}{ext}") };
            string cancelDir = System.IO.Path.Combine(work, "cancel-test");
            Directory.CreateDirectory(cancelDir);
            File.WriteAllText(System.IO.Path.Combine(cancelDir, "p.txt"), "p");
            File.WriteAllText(System.IO.Path.Combine(cancelDir, "q.txt"), "q");
            List<RenameItem> cancelPlan = BatchRename.BuildPlan(cancelDir, rules3, new RenameOptions());
            ApplyResult cancelled = BatchRename.ApplyPlan(cancelPlan, new RenameOptions(), (done, total, nm) => { if (done >= 1) cancelFlag = true; }, () => cancelFlag);
            TestRunner.Check(cancelled.Cancelled && !cancelled.Ok, "执行中取消会被标记为取消");
            TestRunner.Check(File.Exists(System.IO.Path.Combine(cancelDir, "p.txt")) && File.Exists(System.IO.Path.Combine(cancelDir, "q.txt")) && !Directory.GetFiles(cancelDir, ".__sakura_tmp_*").Any(), "取消后整体回滚且无临时文件残留");
        }

        private static RenameOptions ReadOptions(JsonObject o, string csvPath, bool isListScenario)
        {
            return new RenameOptions
            {
                Recursive = o.GetBool("recursive"), IncludeDirs = o.GetBool("include_dirs"),
                IncludeExt = o.GetString("include_ext"), ExcludeExt = o.GetString("exclude_ext"),
                NameRegex = o.GetString("name_regex"), SortBy = o.GetString("sort_by", "name"),
                Descending = o.GetBool("descending"), ConflictPolicy = o.GetString("conflict_policy", "skip"),
                NumberStart = o.GetInt("number_start", 1), NumberStep = o.GetInt("number_step", 1),
                NumberWidth = o.GetInt("number_width"), NumberStyle = o.GetString("number_style", "number"),
                NumberCase = o.GetString("number_case", "lower"), GroupNumbering = o.GetBool("group_numbering"),
                ListFile = isListScenario ? csvPath : o.GetString("list_file"),
                ListDelimiter = o.GetString("list_delimiter", "line"), ListHeader = o.GetBool("list_header")
            };
        }

        // ===================== FFmpeg 校验与 FLAC =====================
        private static void RunFlac(JsonObject golden, string work)
        {
            TestRunner.Section("P2 FFmpeg 完整性校验 / 转 FLAC / 复制与大小格式化");
            int sizeBad = 0;
            foreach (JsonValue v in golden.GetArray("format_size"))
                if (FlacConvert.FormatSize(v.ObjectValue.GetLong("value")) != v.ObjectValue.GetString("expected")) sizeBad++;
            TestRunner.Equal(sizeBad, 0, "format_size 与 Python 一致");

            string ffmpeg = FindFfmpeg();
            if (ffmpeg == null)
            {
                TestRunner.Check(false, "未找到 ffmpeg.exe，无法运行真实转码/校验断言");
                return;
            }
            Directory.CreateDirectory(work);
            string wav = System.IO.Path.Combine(work, "a.wav");
            WritePcmWav(wav, 0.25);
            TestRunner.Check(MediaCheck.IsSupported("x.FLAC") && MediaCheck.IsSupported("x.jpg") && !MediaCheck.IsSupported("x.webp"), "支持的扩展名校验");

            Tuple<bool, string> valid = MediaCheck.CheckFile(ffmpeg, wav);
            TestRunner.Check(valid.Item1, "FFmpeg 校验合法 WAV 通过" + (valid.Item1 ? "" : "：" + valid.Item2));
            string bad = System.IO.Path.Combine(work, "bad.flac");
            File.WriteAllBytes(bad, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 });
            Tuple<bool, string> invalid = MediaCheck.CheckFile(ffmpeg, bad);
            TestRunner.Check(!invalid.Item1 && invalid.Item2.Length > 0, "FFmpeg 校验损坏 FLAC 失败并给出详情");
            Tuple<bool, string> missing = MediaCheck.CheckFile(System.IO.Path.Combine(work, "no-such-ffmpeg.exe"), wav);
            TestRunner.Check(!missing.Item1 && missing.Item2 == "找不到 FFmpeg，可执行文件不存在。", "缺失 FFmpeg 给出固定提示");

            string srcRoot = System.IO.Path.Combine(work, "src");
            string dstRoot = System.IO.Path.Combine(work, "dst");
            Directory.CreateDirectory(System.IO.Path.Combine(srcRoot, "sub"));
            File.Copy(wav, System.IO.Path.Combine(srcRoot, "one.wav"));
            WritePcmWav(System.IO.Path.Combine(srcRoot, "sub", "two.wav"), 0.12);
            File.WriteAllText(System.IO.Path.Combine(srcRoot, "note.txt"), "hello");
            List<ConvertItem> items = FlacConvert.CollectConvertItems(srcRoot, dstRoot);
            TestRunner.Equal(items.Count, 3, "转换清单 3 个文件");
            TestRunner.Equal(Slash(Rel(dstRoot, items.First(i => i.Source.EndsWith("one.wav")).Target)), "one.flac", "WAV 映射为同名 FLAC");
            TestRunner.Equal(Slash(Rel(dstRoot, items.First(i => i.Source.EndsWith("two.wav")).Target)), "sub/two.flac", "保留相对目录结构");
            TestRunner.Equal(Slash(Rel(dstRoot, items.First(i => i.Source.EndsWith("note.txt")).Target)), "note.txt", "非 WAV 原样映射");

            foreach (ConvertItem item in items)
            {
                if (item.Source.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
                {
                    Tuple<bool, string> conv = FlacConvert.ConvertToFlac(ffmpeg, item.Source, item.Target);
                    TestRunner.Check(conv.Item1 && File.Exists(item.Target), "转码 " + Path.GetFileName(item.Source) + " 成功" + (conv.Item1 ? "" : "：" + conv.Item2));
                    Tuple<bool, string> verify = FlacConvert.VerifyFlac(ffmpeg, item.Target);
                    TestRunner.Check(verify.Item1, "转码结果 FLAC 校验通过 " + Path.GetFileName(item.Target));
                }
                else
                {
                    Tuple<bool, string> copy = FlacConvert.CopyFile(item.Source, item.Target);
                    TestRunner.Check(copy.Item1 && File.ReadAllText(item.Target) == "hello", "非 WAV 文件原样复制");
                }
            }
            List<string> flacs = FlacConvert.CollectFlacFiles(dstRoot);
            TestRunner.Check(flacs.Count == 2 && flacs.All(f => f.EndsWith(".flac", StringComparison.OrdinalIgnoreCase)), "仅校验模式收集到 2 个 FLAC");
            List<string> media = MediaCheck.CollectSupportedFiles(srcRoot);
            TestRunner.Equal(media.Count, 2, "递归收集支持校验的文件（one.wav 与 sub/two.wav，note.txt 被排除）");

            // 图片 / 音频分类过滤
            TestRunner.Check(!MediaCheck.IsSupported("x.jpg", false, true) && MediaCheck.IsSupported("x.jpg", true, false)
                && !MediaCheck.IsSupported("x.mp3", true, false) && MediaCheck.IsSupported("x.mp3", false, true), "图片 / 音频分类过滤");
            string scopeRoot = System.IO.Path.Combine(work, "scope");
            Directory.CreateDirectory(System.IO.Path.Combine(scopeRoot, "sub"));
            foreach (string name in new[] { "a.jpg", "b.png", "c.mp3", "d.wav" })
                File.WriteAllBytes(System.IO.Path.Combine(scopeRoot, "sub", name), new byte[] { 1 });
            File.WriteAllText(System.IO.Path.Combine(scopeRoot, "sub", "e.txt"), "x");
            TestRunner.Equal(MediaCheck.CollectSupportedFiles(scopeRoot).Count, 4, "默认收集图片与音频");
            TestRunner.Equal(MediaCheck.CollectSupportedFiles(scopeRoot, true, false).Count, 2, "只勾图片收集 2 个");
            TestRunner.Equal(MediaCheck.CollectSupportedFiles(scopeRoot, false, true).Count, 2, "只勾音频收集 2 个");
            TestRunner.Equal(MediaCheck.CollectSupportedFiles(scopeRoot, false, false).Count, 0, "都不勾不收集");

            // 复制后按名单校验
            string copySrc = System.IO.Path.Combine(work, "copy-src"), copyDst = System.IO.Path.Combine(work, "copy-dst");
            Directory.CreateDirectory(copySrc);
            File.Copy(wav, System.IO.Path.Combine(copySrc, "valid.jpg"));
            File.WriteAllBytes(System.IO.Path.Combine(copySrc, "broken.jpg"), new byte[] { 9, 8, 7, 6, 5 });
            File.WriteAllText(System.IO.Path.Combine(copySrc, "note.txt"), "hello");
            bool verifyCalled = false;
            CopyVerifyResult txtCopy = FlacConvert.CopyAndVerify(ffmpeg, System.IO.Path.Combine(copySrc, "note.txt"),
                System.IO.Path.Combine(copyDst, "note.txt"), default(CancellationToken), () => verifyCalled = true);
            TestRunner.Check(txtCopy.Ok && !txtCopy.Verified && !verifyCalled
                && File.ReadAllText(System.IO.Path.Combine(copyDst, "note.txt")) == "hello", "名单外文件只复制不校验");
            CopyVerifyResult imgCopy = FlacConvert.CopyAndVerify(ffmpeg, System.IO.Path.Combine(copySrc, "valid.jpg"),
                System.IO.Path.Combine(copyDst, "valid.jpg"), default(CancellationToken), () => verifyCalled = true);
            TestRunner.Check(imgCopy.Ok && imgCopy.Verified && verifyCalled, "名单内图片复制后校验通过");
            CopyVerifyResult badCopy = FlacConvert.CopyAndVerify(ffmpeg, System.IO.Path.Combine(copySrc, "broken.jpg"),
                System.IO.Path.Combine(copyDst, "broken.jpg"));
            TestRunner.Check(!badCopy.Ok && badCopy.Verified && badCopy.Detail.StartsWith("复制后校验失败"),
                "损坏图片复制后校验失败并给出提示：" + badCopy.Detail);
            TestRunner.Check(File.Exists(System.IO.Path.Combine(copyDst, "broken.jpg")), "校验失败时复制产物仍保留");
        }

        private static string FindFfmpeg()
        {
            string[] fixedCandidates = { @"D:\ffmpeg\bin\ffmpeg.exe", @"C:\ffmpeg\bin\ffmpeg.exe" };
            foreach (string candidate in fixedCandidates) if (File.Exists(candidate)) return candidate;
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim().Trim('"'), "ffmpeg.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
            return null;
        }

        private static void WritePcmWav(string path, double seconds)
        {
            const int sampleRate = 8000;
            int samples = (int)(sampleRate * seconds);
            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write))
            using (var writer = new BinaryWriter(stream))
            {
                int dataBytes = samples * 2;
                writer.Write(Encoding.ASCII.GetBytes("RIFF"));
                writer.Write(36 + dataBytes);
                writer.Write(Encoding.ASCII.GetBytes("WAVE"));
                writer.Write(Encoding.ASCII.GetBytes("fmt "));
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)1);
                writer.Write(sampleRate);
                writer.Write(sampleRate * 2);
                writer.Write((short)2);
                writer.Write((short)16);
                writer.Write(Encoding.ASCII.GetBytes("data"));
                writer.Write(dataBytes);
                for (int i = 0; i < samples; i++)
                {
                    double t = (double)i / sampleRate;
                    short value = (short)(Math.Sin(2 * Math.PI * 440 * t) * 12000);
                    writer.Write(value);
                }
            }
        }
    }
}
