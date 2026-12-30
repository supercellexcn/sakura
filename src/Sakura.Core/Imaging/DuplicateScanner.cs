using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Sakura.Core.FileOps;
using Sakura.Core.Json;

namespace Sakura.Core.Imaging
{
    /// <summary>图片查重扫描流水线：缓存 → 哈希 → 候选对 → 精细过滤 → SSIM 判定 → 分组与文件夹统计。</summary>
    public static class DuplicateScanner
    {
        private const long UnixEpochTicks = 621355968000000000L;

        public sealed class FolderStatsResult
        {
            public List<FolderStat> Stats { get; set; } = new List<FolderStat>();
            public string Summary { get; set; } = "";
            public string Scope { get; set; } = "";
            public Dictionary<string, FolderStat> PathToStat { get; set; } = new Dictionary<string, FolderStat>();
            public Dictionary<string, List<string>> FolderDuplicates { get; set; } = new Dictionary<string, List<string>>();
        }

        public sealed class HashOutcome
        {
            public JsonObject Meta;
            public List<string> Notes = new List<string>();
        }

        public static double UnixSeconds(DateTime utc)
        {
            // 与 CPython Windows st_mtime 一致：PyTime 把整数秒与纳秒分开转换再相加
            long ticks = utc.Ticks - UnixEpochTicks;
            long seconds = ticks / 10000000L;
            long remainderTicks = ticks % 10000000L;
            if (remainderTicks < 0) { remainderTicks += 10000000L; seconds -= 1; }
            return (double)seconds + (double)(remainderTicks * 100L) * 1e-9;
        }

        public static JsonObject MetaFromHashes(ImageHashes hashes)
        {
            var meta = new JsonObject();
            meta["phash"] = hashes.Phash;
            meta["dhash"] = hashes.Dhash;
            meta["whash"] = hashes.Whash;
            meta["colorhash"] = hashes.ColorHash;
            meta["width"] = hashes.Width;
            meta["height"] = hashes.Height;
            meta["filesize"] = hashes.FileSize;
            return meta;
        }

        /// <summary>计算单张图片的四类哈希与元信息；对应旧版 compute_hash。</summary>
        public static HashOutcome ComputeHash(string path, Func<string, PixelBuffer> decodeRgb)
        {
            var outcome = new HashOutcome();
            try
            {
                long size = Fs.GetFileLength(path);
                if (size < ImageAnalyzer.MinFileSize) return outcome;

                PixelBuffer rgb = decodeRgb(path);
                int origW = rgb.Width;
                int origH = rgb.Height;
                long totalPx = (long)origW * origH;
                if (totalPx > ImageAnalyzer.LargeImagePixelThreshold)
                {
                    outcome.Notes.Add($"超大图 {origW}×{origH} ({(totalPx / 1e6).ToString("F1", CultureInfo.InvariantCulture)}M 像素)");
                }
                ImageHashes hashes = ImageAnalyzer.ComputeHashes(rgb, origW, origH, size);
                outcome.Meta = MetaFromHashes(hashes);
                return outcome;
            }
            catch (Exception ex)
            {
                outcome.Meta = null;
                outcome.Notes.Add($"读取失败：{ex.GetType().Name}: {ex.Message}");
                return outcome;
            }
        }

        private static List<string> SegmentKeys(string phash, int segments)
        {
            string text = (phash ?? "").PadLeft(16, '0');
            var keys = new List<string>();
            for (int index = 0; index < segments; index++)
            {
                int start = (int)Math.Round(index * (double)text.Length / segments, MidpointRounding.ToEven);
                int end = (int)Math.Round((index + 1) * (double)text.Length / segments, MidpointRounding.ToEven);
                if (start < 0) start = 0;
                if (end > text.Length) end = text.Length;
                if (end < start) end = start;
                keys.Add(text.Substring(start, end - start));
            }
            return keys;
        }

        /// <summary>第一层 pHash 近似检索 + 第二层精细过滤；返回 (候选对, 分桶对数, 是否截断)。</summary>
        public static Tuple<List<string[]>, int, bool> BuildCandidatePairs(
            IDictionary<string, JsonObject> metaByPath, int phashTolerance = 2, int fineTolerance = 2)
        {
            int pTol = Math.Max(0, Math.Min(DuplicateFileTools.MaxHashTolerance, phashTolerance));
            int fTol = Math.Max(0, fineTolerance);

            var buckets = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, JsonObject> pair in metaByPath)
            {
                string phash = pair.Value.GetString("phash");
                if (pTol == 0)
                {
                    string key = "exact\u0001" + phash;
                    AddBucket(buckets, key, pair.Key);
                }
                else
                {
                    int segments = pTol + 1;
                    List<string> segs = SegmentKeys(phash, segments);
                    for (int index = 0; index < segs.Count; index++)
                    {
                        string key = index.ToString(CultureInfo.InvariantCulture) + "\u0001" + segs[index];
                        AddBucket(buckets, key, pair.Key);
                    }
                }
            }

            var pairs = new HashSet<string>(StringComparer.Ordinal);
            bool truncated = false;
            var pairList = new List<string[]>();
            // 分桶按 key 排序保证结果与运行顺序无关
            foreach (string bucketKey in buckets.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                List<string> paths = buckets[bucketKey];
                if (paths.Count < 2) continue;
                paths.Sort(StringComparer.Ordinal);
                for (int i = 0; i < paths.Count; i++)
                {
                    for (int j = i + 1; j < paths.Count; j++)
                    {
                        if (pairs.Count >= DuplicateFileTools.MaxBucketPairs)
                        {
                            truncated = true;
                            break;
                        }
                        string key = paths[i] + "\u0001" + paths[j];
                        if (pairs.Add(key)) pairList.Add(new[] { paths[i], paths[j] });
                    }
                    if (truncated) break;
                }
                if (truncated) break;
            }

            var filtered = new List<string[]>();
            pairList.Sort((a, b) =>
            {
                int cmp = string.CompareOrdinal(a[0], b[0]);
                return cmp != 0 ? cmp : string.CompareOrdinal(a[1], b[1]);
            });
            foreach (string[] pair in pairList)
            {
                if (!metaByPath.TryGetValue(pair[0], out JsonObject h1) || !metaByPath.TryGetValue(pair[1], out JsonObject h2))
                    continue;
                if (pTol > 0 && ImageAnalyzer.HashDistance(h1.GetString("phash"), h2.GetString("phash")) > pTol)
                    continue;
                bool same = h1.GetString("dhash") == h2.GetString("dhash")
                    && h1.GetString("whash") == h2.GetString("whash")
                    && h1.GetString("colorhash") == h2.GetString("colorhash");
                if (!same)
                {
                    if (ImageAnalyzer.HashDistance(h1.GetString("dhash"), h2.GetString("dhash")) > fTol
                        || ImageAnalyzer.HashDistance(h1.GetString("whash"), h2.GetString("whash")) > fTol
                        || ImageAnalyzer.HashDistance(h1.GetString("colorhash"), h2.GetString("colorhash")) > fTol)
                        continue;
                }
                filtered.Add(pair);
            }
            return Tuple.Create(filtered, pairs.Count, truncated);
        }

        private static void AddBucket(Dictionary<string, List<string>> buckets, string key, string path)
        {
            if (!buckets.TryGetValue(key, out List<string> list))
            {
                list = new List<string>();
                buckets[key] = list;
            }
            list.Add(path);
        }

        /// <summary>第三层组合校验：解码两张图片后计算 SSIM 与局部差异。</summary>
        public static Tuple<string, string, bool, PairAnalysis> CheckPair(
            string p1, string p2, Thresholds thresholds, Func<string, PixelBuffer> decodeRgb)
        {
            try
            {
                PixelBuffer a = decodeRgb(p1);
                PixelBuffer b = decodeRgb(p2);
                PairAnalysis analysis = ImageAnalyzer.AnalyzePair(a, b, thresholds);
                return Tuple.Create(p1, p2, analysis.IsDuplicate, analysis);
            }
            catch (Exception)
            {
                return Tuple.Create(p1, p2, false, (PairAnalysis)null);
            }
        }

        /// <summary>把确认的重复对合并成连通分量（并查集）。</summary>
        public static List<DuplicateGroup> BuildGroups(
            IList<Tuple<string, string, PairAnalysis>> confirmed, IDictionary<string, ImageInfo> infos)
        {
            var parent = new Dictionary<string, string>(StringComparer.Ordinal);
            var insertionOrder = new List<string>();
            string Find(string path)
            {
                if (!parent.TryGetValue(path, out string par))
                {
                    parent[path] = path;
                    insertionOrder.Add(path);
                    return path;
                }
                string root = par;
                while (parent[root] != root) root = parent[root];
                while (parent[path] != root)
                {
                    string next = parent[path];
                    parent[path] = root;
                    path = next;
                }
                return root;
            }
            void Union(string a, string b)
            {
                string ra = Find(a);
                string rb = Find(b);
                if (ra != rb) parent[rb] = ra;
            }

            var diagnostics = new List<PairDiagnostic>();
            foreach (Tuple<string, string, PairAnalysis> item in confirmed)
            {
                Union(item.Item1, item.Item2);
                PairAnalysis info = item.Item3;
                diagnostics.Add(new PairDiagnostic
                {
                    Left = item.Item1,
                    Right = item.Item2,
                    MeanSsim = info != null ? info.MeanSsim : 0.0,
                    MinSsim = info != null ? info.MinSsim : 0.0,
                    MaxArea = info != null ? info.MaxArea : 0,
                    MeanPass = info == null || info.MeanPass,
                    MinPass = info == null || info.MinPass,
                    AreaPass = info == null || info.AreaPass
                });
            }

            var clusters = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var clusterOrder = new List<string>();
            foreach (string path in insertionOrder)
            {
                string root = Find(path);
                if (!clusters.TryGetValue(root, out List<string> list))
                {
                    list = new List<string>();
                    clusters[root] = list;
                    clusterOrder.Add(root);
                }
                list.Add(path);
            }

            var groups = new List<DuplicateGroup>();
            foreach (string root in clusterOrder)
            {
                List<string> paths = clusters[root];
                if (paths.Count < 2) continue;
                var pathSet = new HashSet<string>(paths, StringComparer.Ordinal);
                var images = new List<ImageInfo>();
                foreach (string path in paths)
                    if (infos.TryGetValue(path, out ImageInfo info)) images.Add(info);
                if (images.Count < 2) continue;
                images.Sort((a, b) =>
                {
                    int cmp = b.FileSize.CompareTo(a.FileSize);
                    if (cmp != 0) return cmp;
                    cmp = b.Pixels.CompareTo(a.Pixels);
                    if (cmp != 0) return cmp;
                    return string.CompareOrdinal(a.Path, b.Path);
                });
                var groupDiags = new List<PairDiagnostic>();
                foreach (PairDiagnostic diag in diagnostics)
                    if (pathSet.Contains(diag.Left) && pathSet.Contains(diag.Right)) groupDiags.Add(diag);
                groups.Add(new DuplicateGroup { Images = images, Keep = 0, Diagnostics = groupDiags });
            }
            groups.Sort((a, b) =>
            {
                int cmp = b.Images.Count.CompareTo(a.Images.Count);
                if (cmp != 0) return cmp;
                string pa = a.Images.Count > 0 ? a.Images[0].Path : "";
                string pb = b.Images.Count > 0 ? b.Images[0].Path : "";
                return string.CompareOrdinal(pa, pb);
            });
            return groups;
        }

        /// <summary>统计文件夹之间的包含关系（双文件夹按主/对比根目录，单文件夹按一级子目录）。</summary>
        public static FolderStatsResult BuildFolderStats(
            IList<string> files, IList<DuplicateGroup> groups, string folderA, string folderB)
        {
            string rootA = DuplicateFileTools.NormPath(folderA);
            string rootB = string.IsNullOrWhiteSpace(folderB) ? "" : DuplicateFileTools.NormPath(folderB);
            string scope = rootB.Length > 0 ? "roots" : "subdirs";

            string KeyOf(string path)
            {
                string normalized = DuplicateFileTools.NormPath(path);
                if (rootB.Length > 0)
                {
                    if (normalized == rootB || normalized.StartsWith(rootB + "\\", StringComparison.Ordinal)) return rootB;
                    return rootA;
                }
                if (normalized == rootA) return rootA;
                if (!normalized.StartsWith(rootA + "\\", StringComparison.Ordinal)) return rootA;
                string rel = normalized.Substring(rootA.Length + 1);
                int sep = rel.IndexOf('\\');
                if (sep > 0 && sep < rel.Length - 1) return rootA + "\\" + rel.Substring(0, sep);
                return rootA;
            }

            var totals = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string path in files)
            {
                string key = KeyOf(path);
                totals.TryGetValue(key, out int count);
                totals[key] = count + 1;
            }

            var crossPaths = new HashSet<string>(StringComparer.Ordinal);
            foreach (DuplicateGroup group in groups)
            {
                var keys = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (ImageInfo image in group.Images) keys[image.Path] = KeyOf(image.Path);
                foreach (ImageInfo image in group.Images)
                {
                    string myKey = keys[image.Path];
                    foreach (ImageInfo other in group.Images)
                    {
                        if (ReferenceEquals(other, image)) continue;
                        if (keys[other.Path] != myKey) { crossPaths.Add(image.Path); break; }
                    }
                }
            }

            var duplicated = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string path in crossPaths)
            {
                string key = KeyOf(path);
                duplicated.TryGetValue(key, out int count);
                duplicated[key] = count + 1;
            }

            var folderDuplicates = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (string path in crossPaths.OrderBy(p => p, StringComparer.Ordinal))
            {
                string key = KeyOf(path);
                if (!folderDuplicates.TryGetValue(key, out List<string> list))
                {
                    list = new List<string>();
                    folderDuplicates[key] = list;
                }
                list.Add(path);
            }

            string LabelOf(string key)
            {
                string name = Path.GetFileName(key.TrimEnd('\\'));
                if (string.IsNullOrEmpty(name)) name = key;
                if (rootB.Length > 0)
                {
                    if (key == rootA) return "主文件夹 · " + name;
                    if (key == rootB) return "对比文件夹 · " + name;
                    return name;
                }
                if (key == rootA) return "根目录";
                return name;
            }

            var stats = new List<FolderStat>();
            foreach (KeyValuePair<string, int> pair in totals)
            {
                duplicated.TryGetValue(pair.Key, out int dup);
                stats.Add(new FolderStat { Path = pair.Key, Label = LabelOf(pair.Key), Total = pair.Value, Duplicated = dup });
            }
            stats.Sort((a, b) =>
            {
                int cmp = b.Total.CompareTo(a.Total);
                return cmp != 0 ? cmp : string.CompareOrdinal(a.Path, b.Path);
            });
            var byKey = stats.ToDictionary(s => s.Path, s => s, StringComparer.Ordinal);

            string Percent(FolderStat item) => (item.Ratio * 100.0).ToString("F0", CultureInfo.InvariantCulture) + "%";
            string summary = "";
            if (stats.Count > 0)
            {
                if (rootB.Length > 0)
                {
                    byKey.TryGetValue(rootA, out FolderStat statA);
                    byKey.TryGetValue(rootB, out FolderStat statB);
                    string nameA = RootName(rootA);
                    string nameB = RootName(rootB);
                    var pieces = new List<string>();
                    if (statA != null)
                        pieces.Add($"主文件夹「{nameA}」共 {statA.Total} 张图片 / {statA.Duplicated} 张存在于另一文件夹（{Percent(statA)}）");
                    if (statB != null)
                        pieces.Add($"对比文件夹「{nameB}」共 {statB.Total} 张图片 / {statB.Duplicated} 张存在于另一文件夹（{Percent(statB)}）");
                    summary = string.Join("；", pieces) + "。";
                    if (statA != null && statB != null)
                    {
                        double ratioA = statA.Ratio, ratioB = statB.Ratio;
                        if (ratioB >= 0.8 && ratioB - ratioA >= 0.1)
                            summary += $" → 对比文件夹「{nameB}」的内容基本都能在主文件夹中找到，更像子集，建议以「{nameA}」为准合并。";
                        else if (ratioA >= 0.8 && ratioA - ratioB >= 0.1)
                            summary += $" → 主文件夹「{nameA}」的内容基本都能在对比文件夹中找到，更像子集，建议以「{nameB}」为准合并。";
                        else
                            summary += " → 两边各有独立内容，不构成明显子集关系，建议逐组核对后再合并。";
                    }
                }
                else
                {
                    var pieces = new List<string>();
                    int take = Math.Min(4, stats.Count);
                    for (int i = 0; i < take; i++)
                    {
                        FolderStat item = stats[i];
                        pieces.Add($"「{item.Label}」共 {item.Total} 张 / {item.Duplicated} 张存在于其它目录（{Percent(item)}）");
                    }
                    summary = string.Join("；", pieces);
                    if (stats.Count > 4) summary += $"…… 共 {stats.Count} 个目录";
                    summary += "。";
                    FolderStat best = stats[0];
                    foreach (FolderStat item in stats) if (item.Ratio > best.Ratio) best = item;
                    if (best.Duplicated > 0)
                        summary += $" → 「{best.Label}」被包含比例最高（{Percent(best)}），合并时优先保留其它目录。";
                    else
                        summary += " → 各目录之间未发现跨目录重复。";
                }
            }

            var pathToStat = new Dictionary<string, FolderStat>(StringComparer.Ordinal);
            foreach (string path in files)
            {
                byKey.TryGetValue(KeyOf(path), out FolderStat stat);
                pathToStat[path] = stat;
            }
            return new FolderStatsResult
            {
                Stats = stats,
                Summary = summary,
                Scope = scope,
                PathToStat = pathToStat,
                FolderDuplicates = folderDuplicates
            };
        }

        private static string RootName(string normalizedRoot)
        {
            string name = Path.GetFileName(normalizedRoot.TrimEnd('\\'));
            return string.IsNullOrEmpty(name) ? normalizedRoot : name;
        }

        /// <summary>执行完整查重（对应旧版 run_scan）。decodeRgb 由平台层注入（WIC 解码）。</summary>
        public static DuplicateScanResult RunScan(
            DuplicateScanConfig config,
            Func<string, PixelBuffer> decodeRgb,
            Action<string, int, int> onStage = null,
            Func<bool> isCancelled = null)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            if (decodeRgb == null) throw new ArgumentNullException(nameof(decodeRgb));
            var watch = Stopwatch.StartNew();
            var result = new DuplicateScanResult();

            void Report(string stage, int done, int total) => onStage?.Invoke(stage, done, total);
            bool Cancelled() => isCancelled != null && isCancelled();
            void AddWarning(string message)
            {
                result.WarningTotal++;
                if (result.Warnings.Count < DuplicateFileTools.MaxWarnings) result.Warnings.Add(message);
            }

            string folderA = (config.FolderA ?? "").Trim();
            string folderB = (config.FolderB ?? "").Trim();
            var roots = new List<string> { folderA };
            if (folderB.Length > 0) roots.Add(folderB);
            foreach (string root in roots)
            {
                if (string.IsNullOrEmpty(root) || !Fs.DirectoryExists(root))
                {
                    result.Error = $"文件夹不存在：{(string.IsNullOrEmpty(root) ? "（未选择）" : root)}";
                    return result;
                }
            }
            foreach (string root in roots)
                if (!string.IsNullOrEmpty(root)) result.Roots.Add(Path.GetFullPath(root));

            Report("扫描文件", 0, 0);
            var files = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string root in roots)
            {
                foreach (string filePath in DuplicateFileTools.CollectImages(root, config.Recursive, config.Extensions))
                {
                    string key = DuplicateFileTools.NormPath(filePath);
                    if (!seen.Add(key)) continue;
                    files.Add(filePath);
                }
            }
            files.Sort(StringComparer.Ordinal);
            result.TotalFiles = files.Count;
            if (files.Count == 0)
            {
                result.Error = "所选文件夹中没有找到支持的图片。";
                result.Elapsed = watch.Elapsed.TotalSeconds;
                return result;
            }
            if (Cancelled())
            {
                result.Cancelled = true;
                result.Elapsed = watch.Elapsed.TotalSeconds;
                return result;
            }

            var cache = new HashCache(config.CachePath, config.CacheLimit);
            if (config.UseCache) cache.Load();

            var metaByPath = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            var infos = new Dictionary<string, ImageInfo>(StringComparer.Ordinal);
            var pending = new List<Tuple<string, string>>();

            Report("检查缓存", 0, files.Count);
            foreach (string filePath in files)
            {
                long size;
                double mtime;
                try
                {
                    if (!Fs.FileExists(filePath)) throw new FileNotFoundException("找不到文件");
                    size = Fs.GetFileLength(filePath);
                    mtime = UnixSeconds(Fs.GetLastWriteTimeUtc(filePath));
                }
                catch (Exception ex)
                {
                    AddWarning($"{filePath} | 无法读取文件信息：{ex.Message}");
                    continue;
                }
                infos[filePath] = new ImageInfo { Path = filePath, FileSize = size, ModifiedSeconds = mtime };
                string cacheKey = HashCache.MakeKey(filePath, size, mtime);
                JsonObject cached = config.UseCache ? cache.Get(cacheKey) : null;
                if (cached != null)
                {
                    metaByPath[filePath] = cached;
                    result.CacheHits++;
                    infos[filePath] = new ImageInfo
                    {
                        Path = filePath,
                        Width = cached.GetInt("width", 0),
                        Height = cached.GetInt("height", 0),
                        FileSize = size,
                        ModifiedSeconds = mtime
                    };
                }
                else
                {
                    pending.Add(Tuple.Create(filePath, cacheKey));
                }
            }
            result.Computed = pending.Count;

            var confirmed = new List<Tuple<string, string, PairAnalysis>>();
            bool stop = false;
            int workers = Math.Max(1, config.Workers);
            Thresholds thresholds = config.Thresholds ?? new Thresholds();

            try
            {
                if (pending.Count > 0)
                {
                    Report("计算哈希", 0, pending.Count);
                    var stateLock = new object();
                    int done = 0;
                    var lastEmit = Stopwatch.StartNew();
                    var cts = new CancellationTokenSource();
                    try
                    {
                        Parallel.ForEach(pending, new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = cts.Token }, item =>
                        {
                            HashOutcome outcome = ComputeHash(item.Item1, decodeRgb);
                            bool cancelNow = false;
                            lock (stateLock)
                            {
                                foreach (string note in outcome.Notes) AddWarning($"{item.Item1} | {note}");
                                if (outcome.Meta != null)
                                {
                                    metaByPath[item.Item1] = outcome.Meta;
                                    if (config.UseCache) cache.Put(item.Item2, outcome.Meta);
                                    infos.TryGetValue(item.Item1, out ImageInfo existing);
                                    infos[item.Item1] = new ImageInfo
                                    {
                                        Path = item.Item1,
                                        Width = outcome.Meta.GetInt("width", 0),
                                        Height = outcome.Meta.GetInt("height", 0),
                                        FileSize = existing != null ? existing.FileSize : outcome.Meta.GetLong("filesize", 0),
                                        ModifiedSeconds = existing != null ? existing.ModifiedSeconds : 0.0
                                    };
                                }
                                done++;
                                if (Cancelled())
                                {
                                    stop = true;
                                    cancelNow = true;
                                }
                                else if (lastEmit.Elapsed.TotalSeconds >= 0.06 || done == pending.Count)
                                {
                                    lastEmit.Restart();
                                    Report("计算哈希", done, pending.Count);
                                }
                            }
                            if (cancelNow) cts.Cancel();
                        });
                    }
                    catch (OperationCanceledException) { }
                    if (stop || Cancelled()) stop = true;
                }

                if (config.UseCache)
                {
                    Report("保存缓存", 0, 0);
                    if (!cache.Save()) AddWarning("哈希缓存写入失败（不影响本次结果）");
                }

                if (stop || Cancelled())
                {
                    result.Cancelled = true;
                }
                else
                {
                    Tuple<List<string[]>, int, bool> built = BuildCandidatePairs(metaByPath, thresholds.PhashTolerance, thresholds.FineTolerance);
                    List<string[]> filtered = built.Item1;
                    result.CandidatePairs = built.Item2;
                    result.FilteredPairs = filtered.Count;
                    if (built.Item3) AddWarning($"pHash 同桶候选对超过 {DuplicateFileTools.MaxBucketPairs} 条，已截断");
                    Report("查找候选", 0, 0);

                    if (filtered.Count > 0)
                    {
                        Report("组合校验", 0, filtered.Count);
                        var results = new ConcurrentBag<Tuple<string, string, bool, PairAnalysis>>();
                        var stateLock = new object();
                        int done = 0;
                        var lastEmit = Stopwatch.StartNew();
                        var cts = new CancellationTokenSource();
                        try
                        {
                            Parallel.ForEach(filtered, new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = cts.Token }, pair =>
                            {
                                Tuple<string, string, bool, PairAnalysis> outcome = CheckPair(pair[0], pair[1], thresholds, decodeRgb);
                                results.Add(outcome);
                                bool cancelNow = false;
                                lock (stateLock)
                                {
                                    done++;
                                    if (Cancelled())
                                    {
                                        stop = true;
                                        cancelNow = true;
                                    }
                                    else if (lastEmit.Elapsed.TotalSeconds >= 0.06 || done == filtered.Count)
                                    {
                                        lastEmit.Restart();
                                        Report("组合校验", done, filtered.Count);
                                    }
                                }
                                if (cancelNow) cts.Cancel();
                            });
                        }
                        catch (OperationCanceledException) { }
                        foreach (Tuple<string, string, bool, PairAnalysis> outcome in results)
                            if (outcome.Item3 && !string.IsNullOrEmpty(outcome.Item1))
                                confirmed.Add(Tuple.Create(outcome.Item1, outcome.Item2, outcome.Item4));
                    }

                    result.ConfirmedPairs = confirmed.Count;
                    if (!stop && !Cancelled())
                    {
                        Report("整理结果", 0, 0);
                        result.Groups = BuildGroups(confirmed, infos);
                        FolderStatsResult stats = BuildFolderStats(files, result.Groups, roots[0], roots.Count > 1 ? roots[1] : "");
                        result.FolderStats = stats.Stats;
                        result.FolderSummary = stats.Summary;
                        result.FolderScope = stats.Scope;
                        result.PathToStat = stats.PathToStat;
                        result.FolderDuplicates = stats.FolderDuplicates;
                    }
                    else
                    {
                        result.Cancelled = true;
                    }
                }
            }
            finally
            {
                result.Elapsed = watch.Elapsed.TotalSeconds;
            }
            return result;
        }

        // ===================== 报告导出 =====================
        private static readonly string[] ReportFields =
        {
            "group", "role", "path", "resolution", "width", "height",
            "size_bytes", "size", "modified", "mean_ssim", "min_ssim",
            "max_diff_area", "keep_path"
        };

        public static List<DuplicateReportRow> BuildReportRows(IList<DuplicateGroup> groups)
        {
            var rows = new List<DuplicateReportRow>();
            for (int index = 0; index < groups.Count; index++)
            {
                DuplicateGroup group = groups[index];
                ImageInfo keep = group.KeepImage;
                for (int position = 0; position < group.Images.Count; position++)
                {
                    ImageInfo image = group.Images[position];
                    rows.Add(new DuplicateReportRow
                    {
                        Group = index + 1,
                        Role = position == group.Keep ? "保留" : "重复",
                        Path = image.Path,
                        Resolution = $"{image.Width}×{image.Height}",
                        Width = image.Width,
                        Height = image.Height,
                        SizeBytes = image.FileSize,
                        Size = DuplicateFileTools.FormatSize(image.FileSize),
                        Modified = FormatModified(image.ModifiedSeconds),
                        MeanSsim = group.MeanSsim().ToString("F6", CultureInfo.InvariantCulture),
                        MinSsim = group.MinSsim().ToString("F6", CultureInfo.InvariantCulture),
                        MaxDiffArea = group.MaxArea(),
                        KeepPath = keep != null ? keep.Path : ""
                    });
                }
            }
            return rows;
        }

        public static string FormatModified(double mtime)
        {
            if (mtime == 0.0) return "";
            try
            {
                var epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                return epoch.AddSeconds(mtime).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                return "";
            }
        }

        public static bool ExportReport(IList<DuplicateGroup> groups, string target)
        {
            try
            {
                List<DuplicateReportRow> rows = BuildReportRows(groups);
                string full = Path.GetFullPath(target);
                string dir = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(dir)) Fs.CreateDirectory(dir);
                if (string.Equals(Path.GetExtension(full), ".json", StringComparison.OrdinalIgnoreCase))
                {
                    var items = new List<JsonValue>();
                    foreach (DuplicateReportRow row in rows)
                    {
                        var obj = new JsonObject();
                        obj["group"] = row.Group;
                        obj["role"] = row.Role;
                        obj["path"] = row.Path;
                        obj["resolution"] = row.Resolution;
                        obj["width"] = row.Width;
                        obj["height"] = row.Height;
                        obj["size_bytes"] = row.SizeBytes;
                        obj["size"] = row.Size;
                        obj["modified"] = row.Modified;
                        obj["mean_ssim"] = row.MeanSsim;
                        obj["min_ssim"] = row.MinSsim;
                        obj["max_diff_area"] = row.MaxDiffArea;
                        obj["keep_path"] = row.KeepPath;
                        items.Add(obj);
                    }
                    var payload = new JsonObject();
                    payload["generated_at"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
                    payload["groups"] = groups.Count;
                    payload["items"] = items;
                    AtomicFile.WriteAllText(full, JsonWriter.Serialize(payload, true), new UTF8Encoding(false));
                }
                else
                {
                    var sb = new StringBuilder();
                    sb.Append(string.Join(",", ReportFields)).Append("\r\n");
                    foreach (DuplicateReportRow row in rows)
                    {
                        string[] values =
                        {
                            row.Group.ToString(CultureInfo.InvariantCulture), row.Role, row.Path, row.Resolution,
                            row.Width.ToString(CultureInfo.InvariantCulture), row.Height.ToString(CultureInfo.InvariantCulture),
                            row.SizeBytes.ToString(CultureInfo.InvariantCulture), row.Size, row.Modified,
                            row.MeanSsim, row.MinSsim, row.MaxDiffArea.ToString(CultureInfo.InvariantCulture), row.KeepPath
                        };
                        for (int i = 0; i < values.Length; i++)
                        {
                            if (i > 0) sb.Append(',');
                            sb.Append(CsvField(values[i]));
                        }
                        sb.Append("\r\n");
                    }
                    Fs.WriteAllText(full, sb.ToString(), new UTF8Encoding(true));
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string CsvField(string value)
        {
            value = value ?? "";
            if (value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0) return value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
    }
}
