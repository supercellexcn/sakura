using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Sakura.Core.FileOps;
using Sakura.Core.Imaging;
using Sakura.Core.Json;
using Sakura.Platform.Imaging;

namespace Sakura.Tests
{
    internal static class P3Tests
    {
        public static void Run(string goldenDir, string tempRoot)
        {
            TestRunner.Section("P3 查重：工具函数 / 缓存 / 候选对 / 扫描 / 报告");
            string goldenPath = Path.Combine(goldenDir, "p3_golden.json");
            if (!File.Exists(goldenPath)) { TestRunner.Check(false, "缺少 p3_golden.json：" + goldenPath); return; }
            JsonObject root = JsonParser.Parse(File.ReadAllText(goldenPath, Encoding.UTF8)).ObjectValue;
            string tree = Path.GetFullPath(Path.Combine(goldenDir, "p3tree"));
            if (!Directory.Exists(tree)) { TestRunner.Check(false, "缺少 p3tree：" + tree); return; }

            RunTools(root);
            RunCache(root, tempRoot);
            RunCacheKeys(root, tree);
            RunPairScenarios(root, Path.Combine(goldenDir, "images"));
            DuplicateScanResult two = RunScan(root, tree, "two_folder");
            RunScan(root, tree, "single_folder");
            RunCacheRescan(tree, tempRoot);
            RunCancellation(tree, tempRoot);
            RunReport(root, tree, tempRoot, two);
            RunRemovePaths(two);
            RunSandbox(tempRoot);
        }

        private static string Rel(string path, string tree)
        {
            string full = Path.GetFullPath(path);
            string root = tree.TrimEnd('\\');
            if (full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
                return full.Substring(root.Length + 1).Replace('\\', '/');
            return full.Replace('\\', '/');
        }

        private static bool Near(double a, double b, double tolerance = 1e-6) => Math.Abs(a - b) <= tolerance;

        private static void RunTools(JsonObject root)
        {
            int sizeOk = 0;
            List<JsonValue> sizes = root.GetArray("format_size");
            foreach (JsonValue item in sizes)
            {
                long bytes = (long)item.ArrayValue[0].NumberValue;
                string expected = item.ArrayValue[1].StringValue;
                if (DuplicateFileTools.FormatSize(bytes) == expected) sizeOk++;
                else TestRunner.Info($"format_size({bytes}) 期望 {expected}，实际 {DuplicateFileTools.FormatSize(bytes)}");
            }
            TestRunner.Equal(sizeOk, sizes.Count, "format_size 与旧版一致");

            int extOk = 0;
            List<JsonValue> exts = root.GetArray("parse_extensions");
            foreach (JsonValue item in exts)
            {
                string text = item.ArrayValue[0].StringValue;
                List<string> expected = item.ArrayValue[1].ArrayValue.Select(v => v.StringValue).ToList();
                List<string> actual = DuplicateFileTools.ParseExtensions(text).OrderBy(s => s, StringComparer.Ordinal).ToList();
                if (actual.SequenceEqual(expected)) extOk++;
                else TestRunner.Info($"parse_extensions({text}) 期望 [{string.Join(",", expected)}] 实际 [{string.Join(",", actual)}]");
            }
            TestRunner.Equal(extOk, exts.Count, "扩展名解析与旧版一致");
        }

        private static JsonObject MakeMeta(int index)
        {
            string hex = index.ToString("x16", CultureInfo.InvariantCulture);
            var meta = new JsonObject();
            meta["phash"] = hex;
            meta["dhash"] = "fedcba9876543210";
            meta["whash"] = "0011223344556677";
            meta["colorhash"] = "8899aabbccddeef";
            meta["width"] = 100 * index;
            meta["height"] = 50 * index;
            meta["filesize"] = 1000 * index;
            return meta;
        }

        private static void RunCache(JsonObject root, string tempRoot)
        {
            JsonObject cacheScene = root.GetObject("cache");
            string dir = Path.Combine(tempRoot, "p3cache");
            Directory.CreateDirectory(dir);
            string cachePath = Path.Combine(dir, "image_hashes.json");
            var cache = new HashCache(cachePath, 2);
            cache.Put("k1", MakeMeta(1));
            cache.Put("k2", MakeMeta(2));
            cache.Put("k1", MakeMeta(3));
            JsonObject hit = cache.Get("k1");
            cache.Put("k3", MakeMeta(4));
            int before = cache.Count;
            bool saveOk = cache.Save();
            JsonObject expected = cacheScene.GetObject("lru_save");
            TestRunner.Check(hit != null && hit.GetString("phash") == MakeMeta(3).GetString("phash"), "缓存命中返回最新值");
            TestRunner.Equal(before, expected.GetInt("before_trim_count"), "保存前条目数（LRU 覆盖不重复）");
            TestRunner.Equal(saveOk, expected.GetBool("save_ok"), "缓存保存成功");
            string saved = File.Exists(cachePath) ? File.ReadAllText(cachePath, Encoding.UTF8) : "";
            TestRunner.Check(saved == expected.GetString("saved_text"), "缓存文件内容与旧版逐字节一致（含 LRU 与截断）");
            var reloaded = new HashCache(cachePath, 2);
            reloaded.Load();
            List<string> expectedKeys = expected.GetArray("reloaded_keys").Select(v => v.StringValue).ToList();
            TestRunner.Check(reloaded.Keys.SequenceEqual(expectedKeys), "重载缓存保留 LRU 顺序与截断结果");

            string legacyPath = Path.Combine(dir, "legacy.json");
            File.WriteAllText(legacyPath, "{\"kA\":" + JsonWriter.Serialize(MakeMeta(1)) + ",\"kB\":{\"phash\":\"x\"},\"kC\":" + JsonWriter.Serialize(MakeMeta(2)) + "}", Encoding.UTF8);
            var legacy = new HashCache(legacyPath, 10);
            legacy.Load();
            List<string> legacyExpected = cacheScene.GetObject("legacy").GetArray("keys").Select(v => v.StringValue).ToList();
            TestRunner.Check(legacy.Keys.SequenceEqual(legacyExpected), "兼容旧格式缓存并过滤非法条目");

            string mismatchPath = Path.Combine(dir, "mismatch.json");
            File.WriteAllText(mismatchPath, "{\"version\":99,\"entries\":{\"kA\":" + JsonWriter.Serialize(MakeMeta(1)) + "}}", Encoding.UTF8);
            var mismatch = new HashCache(mismatchPath, 10);
            mismatch.Load();
            TestRunner.Equal(mismatch.Count, 0, "版本不匹配的缓存被忽略");

            string brokenPath = Path.Combine(dir, "broken.json");
            File.WriteAllText(brokenPath, "{bad", Encoding.UTF8);
            var broken = new HashCache(brokenPath, 10);
            broken.Load();
            TestRunner.Equal(broken.Count, 0, "损坏的缓存文件不会抛异常");

            bool clearOk = reloaded.Clear();
            JsonObject clearExpected = cacheScene.GetObject("clear");
            TestRunner.Equal(clearOk, clearExpected.GetBool("ok"), "清空缓存成功");
            TestRunner.Equal(File.Exists(cachePath), clearExpected.GetBool("exists_after"), "清空后缓存文件被删除");
            TestRunner.Equal(reloaded.Count, 0, "清空后内存缓存为空");
        }

        private static void RunCacheKeys(JsonObject root, string tree)
        {
            int ok = 0;
            List<JsonValue> samples = root.GetArray("cache_keys");
            foreach (JsonValue sampleValue in samples)
            {
                JsonObject sample = sampleValue.ObjectValue;
                string relPath = sample.GetString("path");
                string full = Path.Combine(tree, relPath.Replace('/', '\\'));
                var info = new FileInfo(full);
                long size = info.Length;
                double mtime = DuplicateScanner.UnixSeconds(info.LastWriteTimeUtc);
                string repr = HashCache.PythonFloatRepr(mtime);
                string key = HashCache.MakeKey(full, size, mtime);
                string expectedKey = sample.GetString("key").Replace('/', '\\');
                bool match = size == sample.GetLong("size") && repr == sample.GetString("mtime_repr") && key == expectedKey;
                if (match) ok++;
                else TestRunner.Info($"缓存键不匹配 {relPath}：期望 {sample.GetString("mtime_repr")} 实际 {repr}；key 相等={key == expectedKey}");
            }
            TestRunner.Equal(ok, samples.Count, "缓存键（path_size_mtime）与 Python 逐字符一致");
        }

        private static void RunPairScenarios(JsonObject root, string imagesDir)
        {
            JsonObject metaHolder = root.GetObject("meta");
            JsonObject metas = metaHolder.GetObject("metas");
            var metaByPath = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, JsonValue> pair in metas)
            {
                string name = pair.Key;
                JsonObject metaValue = pair.Value.ObjectValue.GetObject("meta");
                var copy = new JsonObject();
                foreach (KeyValuePair<string, JsonValue> field in metaValue) copy[field.Key] = field.Value;
                metaByPath[Path.Combine(imagesDir, name)] = copy;
            }
            foreach (JsonValue scenarioValue in root.GetArray("pair_scenarios"))
            {
                JsonObject scenario = scenarioValue.ObjectValue;
                int pTol = scenario.GetInt("phash_tolerance");
                int fTol = scenario.GetInt("fine_tolerance");
                Tuple<List<string[]>, int, bool> built = DuplicateScanner.BuildCandidatePairs(metaByPath, pTol, fTol);
                var actual = built.Item1
                    .Select(p => new[] { Path.GetFileName(p[0]), Path.GetFileName(p[1]) })
                    .OrderBy(p => p[0], StringComparer.Ordinal).ThenBy(p => p[1], StringComparer.Ordinal)
                    .ToList();
                var expected = scenario.GetArray("pairs")
                    .Select(v => v.ArrayValue.Select(x => x.StringValue).ToArray())
                    .OrderBy(p => p[0], StringComparer.Ordinal).ThenBy(p => p[1], StringComparer.Ordinal)
                    .ToList();
                bool pairsEqual = actual.Count == expected.Count
                    && actual.Zip(expected, (a, b) => a[0] == b[0] && a[1] == b[1]).All(x => x);
                TestRunner.Check(pairsEqual, $"候选对（pHash≤{pTol}，精细≤{fTol}）逐对一致（{actual.Count}/{expected.Count}）");
                TestRunner.Equal(built.Item2, scenario.GetInt("bucket_pairs"), $"候选对（pHash≤{pTol}，精细≤{fTol}）分桶对数一致");
                TestRunner.Equal(built.Item3, scenario.GetBool("truncated"), $"候选对（pHash≤{pTol}，精细≤{fTol}）截断标志一致");
            }
        }

        private static DuplicateScanResult RunScan(JsonObject root, string tree, string goldenKey)
        {
            JsonObject expected = root.GetObject(goldenKey);
            bool twoFolders = expected.GetArray("roots").Count > 1;
            var config = new DuplicateScanConfig
            {
                FolderA = Path.Combine(tree, "A"),
                FolderB = twoFolders ? Path.Combine(tree, "B") : "",
                Recursive = true,
                Workers = 2,
                UseCache = false
            };
            DuplicateScanResult actual = DuplicateScanner.RunScan(config, WicImageDecoder.DecodeRgb);
            CompareScan(expected, actual, tree, goldenKey == "two_folder" ? "双文件夹" : "单文件夹");
            return actual;
        }

        private static void CompareScan(JsonObject expected, DuplicateScanResult actual, string tree, string label)
        {
            TestRunner.Check(actual.Error == expected.GetString("error"), $"{label}扫描无错误（{actual.Error}）");
            TestRunner.Equal(actual.Cancelled, expected.GetBool("cancelled"), $"{label}未取消");
            TestRunner.Equal(actual.TotalFiles, expected.GetInt("total_files"), $"{label}图片总数一致");
            TestRunner.Equal(actual.CacheHits, expected.GetInt("cache_hits"), $"{label}缓存命中数一致");
            TestRunner.Equal(actual.Computed, expected.GetInt("computed"), $"{label}重算数一致");
            TestRunner.Equal(actual.CandidatePairs, expected.GetInt("candidate_pairs"), $"{label}第一层候选对数一致");
            TestRunner.Equal(actual.FilteredPairs, expected.GetInt("filtered_pairs"), $"{label}第二层精筛对数一致");
            TestRunner.Equal(actual.ConfirmedPairs, expected.GetInt("confirmed_pairs"), $"{label}第三层确认对数一致");
            TestRunner.Equal(actual.WarningTotal, expected.GetInt("warning_total"), $"{label}警告数一致");

            List<JsonObject> expGroups = expected.GetArray("groups").Select(v => v.ObjectValue).ToList();
            TestRunner.Equal(actual.Groups.Count, expGroups.Count, $"{label}重复组数一致");
            for (int gi = 0; gi < Math.Min(actual.Groups.Count, expGroups.Count); gi++)
            {
                DuplicateGroup group = actual.Groups[gi];
                JsonObject exp = expGroups[gi];
                List<JsonObject> expImages = exp.GetArray("images").Select(v => v.ObjectValue).ToList();
                TestRunner.Equal(group.Images.Count, expImages.Count, $"{label}第 {gi + 1} 组图片数");
                bool imagesOk = group.Images.Count == expImages.Count;
                if (imagesOk)
                {
                    for (int i = 0; i < group.Images.Count; i++)
                    {
                        JsonObject ei = expImages[i];
                        ImageInfo ai = group.Images[i];
                        if (Rel(ai.Path, tree) != ei.GetString("path") || ai.Width != ei.GetInt("width")
                            || ai.Height != ei.GetInt("height") || ai.FileSize != ei.GetLong("filesize")
                            || (ai.ModifiedSeconds != 0.0) != ei.GetBool("mtime_nonzero"))
                        {
                            imagesOk = false;
                            TestRunner.Info($"{label}第 {gi + 1} 组图片 {i} 不一致：{Rel(ai.Path, tree)} vs {ei.GetString("path")}");
                        }
                    }
                }
                TestRunner.Check(imagesOk, $"{label}第 {gi + 1} 组排序与元信息一致");
                TestRunner.Equal(group.Keep, exp.GetInt("keep"), $"{label}第 {gi + 1} 组保留项一致");
                TestRunner.Check(Near(group.MeanSsim(), exp.GetDouble("mean_ssim")), $"{label}第 {gi + 1} 组平均 SSIM 一致");
                TestRunner.Check(Near(group.MinSsim(), exp.GetDouble("min_ssim")), $"{label}第 {gi + 1} 组最小 SSIM 一致");
                TestRunner.Equal(group.MaxArea(), exp.GetInt("max_area"), $"{label}第 {gi + 1} 组最大差异面积一致");

                var actDiags = group.Diagnostics.Select(d => new
                {
                    L = Rel(d.Left, tree), R = Rel(d.Right, tree), d.MeanPass, d.MinPass, d.AreaPass
                }).OrderBy(d => d.L, StringComparer.Ordinal).ThenBy(d => d.R, StringComparer.Ordinal).ToList();
                var expDiags = exp.GetArray("diagnostics").Select(v => v.ObjectValue).ToList();
                bool diagOk = actDiags.Count == expDiags.Count && actDiags.Zip(expDiags, (a, e) =>
                    a.L == e.GetString("left") && a.R == e.GetString("right")
                    && a.MeanPass == e.GetBool("mean_pass") && a.MinPass == e.GetBool("min_pass") && a.AreaPass == e.GetBool("area_pass")).All(x => x);
                TestRunner.Check(diagOk, $"{label}第 {gi + 1} 组诊断对一致（{actDiags.Count}/{expDiags.Count}）");
            }

            List<JsonObject> expStats = expected.GetArray("folder_stats").Select(v => v.ObjectValue).ToList();
            TestRunner.Equal(actual.FolderStats.Count, expStats.Count, $"{label}文件夹统计条目数");
            bool statsOk = actual.FolderStats.Count == expStats.Count;
            if (statsOk)
            {
                for (int i = 0; i < expStats.Count; i++)
                {
                    JsonObject es = expStats[i];
                    FolderStat stat = actual.FolderStats[i];
                    if (!string.Equals(Rel(stat.Path, tree), es.GetString("path"), StringComparison.OrdinalIgnoreCase)
                        || stat.Label != es.GetString("label") || stat.Total != es.GetInt("total")
                        || stat.Duplicated != es.GetInt("duplicated"))
                    {
                        statsOk = false;
                        TestRunner.Info($"{label}文件夹统计 {i}：{Rel(stat.Path, tree)}/{stat.Label}/{stat.Total}/{stat.Duplicated} vs {es.GetString("path")}/{es.GetString("label")}/{es.GetInt("total")}/{es.GetInt("duplicated")}");
                    }
                }
            }
            TestRunner.Check(statsOk, $"{label}文件夹统计字段与排序一致");
            TestRunner.Check(actual.FolderSummary == expected.GetString("folder_summary"), $"{label}文件夹摘要文案逐字一致");
            TestRunner.Check(actual.FolderScope == expected.GetString("folder_scope"), $"{label}文件夹统计口径一致");

            JsonObject expDup = expected.GetObject("folder_duplicates");
            TestRunner.Equal(actual.FolderDuplicates.Count, expDup.Count, $"{label}跨文件夹重复清单键数");
            bool dupOk = actual.FolderDuplicates.Count == expDup.Count;
            if (dupOk)
            {
                foreach (KeyValuePair<string, JsonValue> pair in expDup)
                {
                    string key = pair.Key.ToLowerInvariant();
                    List<string> expectedPaths = pair.Value.ArrayValue.Select(v => v.StringValue).ToList();
                    var match = actual.FolderDuplicates.FirstOrDefault(kv =>
                        string.Equals(Rel(kv.Key, tree), key, StringComparison.OrdinalIgnoreCase));
                    if (string.IsNullOrEmpty(match.Key))
                    {
                        dupOk = false;
                        TestRunner.Info($"{label}缺少文件夹重复清单：{key}");
                        continue;
                    }
                    List<string> actualPaths = match.Value.Select(p => Rel(p, tree)).ToList();
                    if (!actualPaths.SequenceEqual(expectedPaths, StringComparer.Ordinal))
                    {
                        dupOk = false;
                        TestRunner.Info($"{label}文件夹重复清单 {key} 不一致");
                    }
                }
            }
            TestRunner.Check(dupOk, $"{label}跨文件夹重复清单一致");

            JsonObject expMap = expected.GetObject("path_to_stat");
            TestRunner.Equal(actual.PathToStat.Count, expMap.Count, $"{label}逐文件统计映射条目数");
            bool mapOk = actual.PathToStat.Count == expMap.Count;
            if (mapOk)
            {
                foreach (KeyValuePair<string, JsonValue> pair in expMap)
                {
                    string key = pair.Key.ToLowerInvariant();
                    bool found = false;
                    FolderStat foundStat = null;
                    foreach (KeyValuePair<string, FolderStat> kv in actual.PathToStat)
                    {
                        if (!string.Equals(Rel(kv.Key, tree), key, StringComparison.OrdinalIgnoreCase)) continue;
                        found = true;
                        foundStat = kv.Value;
                        break;
                    }
                    if (!found)
                    {
                        mapOk = false;
                        TestRunner.Info($"{label}逐文件统计缺少条目：{key}");
                        continue;
                    }
                    if (pair.Value.IsNull)
                    {
                        if (foundStat != null) mapOk = false;
                    }
                    else
                    {
                        JsonObject es = pair.Value.ObjectValue;
                        if (foundStat == null
                            || !string.Equals(Rel(foundStat.Path, tree), es.GetString("path"), StringComparison.OrdinalIgnoreCase)
                            || foundStat.Label != es.GetString("label"))
                        {
                            mapOk = false;
                            TestRunner.Info($"{label}逐文件统计 {key} 不一致");
                        }
                    }
                }
            }
            TestRunner.Check(mapOk, $"{label}逐文件文件夹统计映射一致");
        }

        private static void RunCacheRescan(string tree, string tempRoot)
        {
            string cachePath = Path.Combine(tempRoot, "p3-scan-cache.json");
            var config = new DuplicateScanConfig
            {
                FolderA = Path.Combine(tree, "A"), FolderB = "", Recursive = true, Workers = 2,
                UseCache = true, CachePath = cachePath
            };
            DuplicateScanResult first = DuplicateScanner.RunScan(config, WicImageDecoder.DecodeRgb);
            TestRunner.Check(first.Error == "" && File.Exists(cachePath), "缓存扫描首次生成缓存文件");
            TestRunner.Equal(first.CacheHits, 0, "首次扫描无缓存命中");
            TestRunner.Check(first.Computed == first.TotalFiles, "首次扫描全部重算");
            DuplicateScanResult second = DuplicateScanner.RunScan(config, WicImageDecoder.DecodeRgb);
            TestRunner.Equal(second.CacheHits, second.TotalFiles, "二次扫描全部命中缓存");
            TestRunner.Equal(second.Computed, 0, "二次扫描无需重算");
            TestRunner.Equal(second.Groups.Count, first.Groups.Count, "缓存与重算得到相同重复组数");
            TestRunner.Check(second.ConfirmedPairs == first.ConfirmedPairs && second.CandidatePairs == first.CandidatePairs,
                "缓存与重算的候选对与确认对数一致");

            var noCache = new DuplicateScanConfig
            {
                FolderA = Path.Combine(tree, "A"), FolderB = "", Recursive = true, Workers = 1,
                UseCache = false, CachePath = cachePath
            };
            DuplicateScanResult fresh = DuplicateScanner.RunScan(noCache, WicImageDecoder.DecodeRgb);
            TestRunner.Equal(fresh.CacheHits, 0, "关闭缓存时不读缓存");
            TestRunner.Check(fresh.Groups.Count == first.Groups.Count, "关闭缓存结果与开启缓存一致");
        }

        private static void RunCancellation(string tree, string tempRoot)
        {
            bool cancelFlag = false;
            var config = new DuplicateScanConfig
            {
                FolderA = Path.Combine(tree, "A"), FolderB = "", Recursive = true, Workers = 1,
                UseCache = false, CachePath = Path.Combine(tempRoot, "cancel-cache.json")
            };
            DuplicateScanResult result = DuplicateScanner.RunScan(
                config, WicImageDecoder.DecodeRgb,
                (stage, done, total) => { if (stage == "检查缓存") cancelFlag = true; },
                () => cancelFlag);
            TestRunner.Check(result.Cancelled, "取消标志在扫描期间生效");
            TestRunner.Equal(result.Groups.Count, 0, "取消后不生成重复组");
            TestRunner.Check(result.Error == "", "取消不是错误");

            bool missingOk = false;
            try
            {
                var missing = new DuplicateScanConfig { FolderA = Path.Combine(tree, "no-such-dir"), FolderB = "", Workers = 1, UseCache = false };
                DuplicateScanResult r = DuplicateScanner.RunScan(missing, WicImageDecoder.DecodeRgb);
                missingOk = r.Error.StartsWith("文件夹不存在：", StringComparison.Ordinal);
            }
            catch (Exception ex) { TestRunner.Info("缺失目录抛异常：" + ex.Message); }
            TestRunner.Check(missingOk, "主文件夹不存在时返回错误提示");
        }

        private static void RunReport(JsonObject root, string tree, string tempRoot, DuplicateScanResult two)
        {
            JsonObject expected = root.GetObject("report_two");
            List<JsonObject> expRows = expected.GetArray("rows").Select(v => v.ObjectValue).ToList();
            List<DuplicateReportRow> rows = DuplicateScanner.BuildReportRows(two.Groups);
            TestRunner.Equal(rows.Count, expRows.Count, "报告行数与旧版一致");
            bool rowsOk = rows.Count == expRows.Count;
            if (rowsOk)
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    DuplicateReportRow r = rows[i];
                    JsonObject e = expRows[i];
                    bool same = r.Group == e.GetInt("group") && r.Role == e.GetString("role")
                        && Rel(r.Path, tree) == e.GetString("path") && r.Resolution == e.GetString("resolution")
                        && r.Width == e.GetInt("width") && r.Height == e.GetInt("height")
                        && r.SizeBytes == e.GetLong("size_bytes") && r.Size == e.GetString("size")
                        && r.Modified == e.GetString("modified")
                        && r.MeanSsim == e.GetString("mean_ssim") && r.MinSsim == e.GetString("min_ssim")
                        && r.MaxDiffArea == e.GetInt("max_diff_area")
                        && Rel(r.KeepPath, tree) == e.GetString("keep_path");
                    if (!same)
                    {
                        rowsOk = false;
                        TestRunner.Info($"报告行 {i} 不一致：{r.Role}/{r.Size}/{r.Modified}/{r.MeanSsim} vs {e.GetString("role")}/{e.GetString("size")}/{e.GetString("modified")}/{e.GetString("mean_ssim")}");
                        break;
                    }
                }
            }
            TestRunner.Check(rowsOk, "报告行字段逐项一致");

            string csvPath = Path.Combine(tempRoot, "p3-report.csv");
            string jsonPath = Path.Combine(tempRoot, "p3-report.json");
            TestRunner.Check(DuplicateScanner.ExportReport(two.Groups, csvPath), "导出 CSV 成功");
            TestRunner.Check(DuplicateScanner.ExportReport(two.Groups, jsonPath), "导出 JSON 成功");
            byte[] csvBytes = File.ReadAllBytes(csvPath);
            TestRunner.Check(csvBytes.Length >= 3 && csvBytes[0] == 0xEF && csvBytes[1] == 0xBB && csvBytes[2] == 0xBF, "CSV 带 UTF-8 BOM");
            string csvText = File.ReadAllText(csvPath, Encoding.UTF8).Replace("\r\n", "\n");
            // 旧版 CSV 使用绝对路径（与当前 p3tree 路径一致），逐字符比较前统一换行
            TestRunner.Check(csvText == expected.GetString("csv_text").Replace("\r\n", "\n"), "CSV 内容逐字符一致（表头/字段/转义/换行）");

            JsonValue parsed = JsonParser.Parse(File.ReadAllText(jsonPath, Encoding.UTF8));
            bool hasTime = parsed.ObjectValue.ContainsKey("generated_at") && parsed.ObjectValue.GetString("generated_at").Length >= 19;
            TestRunner.Check(hasTime, "JSON 报告包含 generated_at");
            parsed.ObjectValue.Remove("generated_at");
            string actualJson = JsonWriter.Serialize(parsed, false);
            string expectedJson = JsonWriter.Serialize(root.GetObject("report_two").GetObject("json_items"), false);
            TestRunner.Check(actualJson == expectedJson, "JSON 报告（除时间戳外）与旧版一致");
        }

        private static void RunRemovePaths(DuplicateScanResult two)
        {
            int originalCount = two.Groups.Count;
            DuplicateGroup target = two.Groups.FirstOrDefault(g => g.Images.Count >= 3);
            if (target == null)
            {
                TestRunner.Check(false, "夹具中应存在 3 张以上的重复组");
                return;
            }
            var removed = new HashSet<string>(target.Images.Skip(1).Select(i => i.Path), StringComparer.Ordinal);
            List<DuplicateGroup> rebuilt = DuplicateGroups.RemovePaths(two.Groups, removed);
            TestRunner.Equal(rebuilt.Count, originalCount - 1, "删除一组内除保留项外的全部图片后该组被剔除");
            DuplicateGroup survivor = rebuilt.FirstOrDefault(g => g.Images.Count == 2);
            TestRunner.Check(survivor != null, "剩余 2 张的组仍保留");
        }

        private static void RunSandbox(string tempRoot)
        {
            string sandbox = Path.Combine(tempRoot, "p3-sandbox");
            string deep = Path.Combine(sandbox, "a", "b", "c");
            Directory.CreateDirectory(deep);
            string file = Path.Combine(deep, "x.bin");
            File.WriteAllText(file, "x");
            string other = Path.Combine(sandbox, "keep.txt");
            File.WriteAllText(other, "keep");
            File.Delete(file);
            List<string> removedDirs = DuplicateFileTools.RemoveEmptyDirs(new[] { file }, new[] { sandbox });
            TestRunner.Check(removedDirs.Count == 3 && !Directory.Exists(Path.Combine(sandbox, "a")), "空目录逐级回收到扫描根内（3 层）");
            TestRunner.Check(Directory.Exists(sandbox) && File.Exists(other), "扫描根目录与无关文件不被删除");

            string readOnly = Path.Combine(sandbox, "readonly.txt");
            File.WriteAllText(readOnly, "r");
            File.SetAttributes(readOnly, FileAttributes.ReadOnly);
            Tuple<bool, string> deleted = DuplicateFileTools.DeletePermanently(readOnly);
            TestRunner.Check(deleted.Item1 && !File.Exists(readOnly), "只读文件可被永久删除");

            TestRunner.Check(PathUtil.IsNetworkPath(@"\\server\share\pic.jpg"), "UNC 路径识别为网络位置");
            TestRunner.Check(PathUtil.IsNetworkPath(@"\\?\UNC\server\share\pic.jpg"), "扩展 UNC 路径识别为网络位置");
            TestRunner.Check(!PathUtil.IsNetworkPath(Path.Combine(sandbox, "local.jpg")), "本地路径不识别为网络位置");
        }
    }
}
