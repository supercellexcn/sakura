using System;
using System.IO;
using Sakura.Core.Imaging;
using Sakura.Core.Json;
using Sakura.Platform.Imaging;

namespace Sakura.Tests
{
    /// <summary>P0：WIC 解码 → Lanczos → 四类哈希 / SSIM / 局部差异 / 最终判定，与 Python 黄金样本对照。</summary>
    internal static class ImageGoldenTests
    {
        private sealed class ImageCase
        {
            public string Name;
            public JsonValue Meta;
            public int[] PhashInput32;
            public PixelBuffer Rgb;
            public byte[] Gray256;
            public byte[] Gray1024;
            public ImageHashes Hashes;
        }

        public static void Run(string goldenDir)
        {
            string jsonPath = Path.Combine(goldenDir, "image_golden.json");
            string imagesDir = Path.Combine(goldenDir, "images");
            if (!File.Exists(jsonPath))
            {
                TestRunner.Check(false, "缺少黄金样本文件：" + jsonPath);
                return;
            }
            JsonObject root = JsonParser.Parse(File.ReadAllText(jsonPath)).ObjectValue;
            var cases = new System.Collections.Generic.Dictionary<string, ImageCase>(StringComparer.Ordinal);
            int hashChecked = 0;

            TestRunner.Section("图片：单图哈希与缩放输入");
            int zeroTol = 0; // 记录与 Python 逐位一致的图片数
            foreach (JsonValue item in root.GetArray("images"))
            {
                JsonObject entry = item.ObjectValue;
                string name = entry.GetString("name");
                string path = Path.Combine(imagesDir, name);
                var c = new ImageCase { Name = name, Meta = entry["meta"] };
                var arr = entry.GetArray("phash_input_32");
                if (arr != null)
                {
                    c.PhashInput32 = new int[arr.Count];
                    for (int i = 0; i < arr.Count; i++) c.PhashInput32[i] = arr[i].AsInt();
                }

                bool decoded = WicImageDecoder.TryDecodeRgb(path, out c.Rgb, out string decodeError);
                TestRunner.Check(decoded, $"{name} 可被 WIC 解码" + (decoded ? "" : "：" + decodeError));
                if (!decoded) continue;
                cases[name] = c;

                // 缩放器独立核对：全尺寸直接缩到 32x32 灰度，与 Python _load_image_array 对比。
                if (c.PhashInput32 != null && c.PhashInput32.Length == 1024)
                {
                    byte[] gray = c.Rgb.ToGrayscale();
                    byte[] got32 = LanczosResampler.ResizeGray(gray, c.Rgb.Width, c.Rgb.Height, 32, 32);
                    int maxDiff = 0, diffs = 0;
                    for (int i = 0; i < 1024; i++)
                    {
                        int d = Math.Abs(got32[i] - c.PhashInput32[i]);
                        if (d != 0) diffs++;
                        if (d > maxDiff) maxDiff = d;
                    }
                    TestRunner.Check(maxDiff <= 1, $"{name} Lanczos32 灰度误差 ≤1（实际 max={maxDiff}, 不同像素={diffs}/1024）");
                }

                long fileSize = new FileInfo(path).Length;
                c.Hashes = ImageAnalyzer.ComputeHashes(c.Rgb, c.Rgb.Width, c.Rgb.Height, fileSize);
                if (c.Meta == null || c.Meta.IsNull)
                {
                    TestRunner.Check(fileSize < ImageAnalyzer.MinFileSize, $"{name} 参考实现无哈希（预期待测：文件过小）");
                    continue;
                }
                hashChecked++;
                JsonObject expected = c.Meta.ObjectValue;
                string ep = expected.GetString("phash");
                string ed = expected.GetString("dhash");
                string ew = expected.GetString("whash");
                string ec = expected.GetString("colorhash");
                bool same = c.Hashes.Phash == ep && c.Hashes.Dhash == ed && c.Hashes.Whash == ew && c.Hashes.ColorHash == ec;
                if (same) zeroTol++;
                else
                {
                    TestRunner.Info($"{name} 哈希差异：" +
                        (c.Hashes.Phash != ep ? $" phash {ep}->{c.Hashes.Phash}" : "") +
                        (c.Hashes.Dhash != ed ? $" dhash {ed}->{c.Hashes.Dhash}" : "") +
                        (c.Hashes.Whash != ew ? $" whash {ew}->{c.Hashes.Whash}" : "") +
                        (c.Hashes.ColorHash != ec ? $" colorhash {ec}->{c.Hashes.ColorHash}" : ""));
                }
            }
            TestRunner.Info($"哈希逐位一致的图片：{zeroTol}/{hashChecked}");

            TestRunner.Section("图片：两两 SSIM / 局部差异 / 最终判定");
            Thresholds t = ReadThresholds(root.GetObject("constants"));
            foreach (ImageCase c in cases.Values)
            {
                c.Gray256 = ImageAnalyzer.LoadGrayForSize(c.Rgb, t.SsimWidth, t.SsimHeight);
                c.Gray1024 = ImageAnalyzer.LoadGrayForSize(c.Rgb, t.LocalDiffWidth, t.LocalDiffHeight);
            }

            int pairCount = 0, decisionMismatch = 0, maxAreaMismatch = 0, ssimOver1e6 = 0;
            double maxMeanErr = 0, maxMinErr = 0;
            foreach (JsonValue pv in root.GetArray("pairs"))
            {
                JsonObject p = pv.ObjectValue;
                string a = p.GetString("a"), b = p.GetString("b");
                if (!cases.TryGetValue(a, out ImageCase ca) || !cases.TryGetValue(b, out ImageCase cb)) continue;
                pairCount++;
                Ssim.Result s = Ssim.Compute(ca.Gray256, cb.Gray256, t.SsimWidth, t.SsimHeight);
                int area = LocalDiff.MaxComponentArea(ca.Gray1024, cb.Gray1024, t.LocalDiffWidth, t.LocalDiffHeight, t.LocalPixel);
                bool meanPass = s.Mean >= t.SsimMean;
                bool minPass = s.Min >= t.SsimMin;
                bool areaPass = area < t.LocalMinArea;
                bool dup = meanPass && minPass && areaPass;
                double em = p.GetDouble("mean_ssim"), en = p.GetDouble("min_ssim");
                int ea = p.GetInt("max_area");
                bool edup = p.GetBool("is_duplicate");
                double me = Math.Abs(s.Mean - em), ne = Math.Abs(s.Min - en);
                if (me > maxMeanErr) maxMeanErr = me;
                if (ne > maxMinErr) maxMinErr = ne;
                if (me > 1e-6 || ne > 1e-6) ssimOver1e6++;
                if (ne > 1e-3)
                    TestRunner.Info($"SSIM min 差异 {a} ↔ {b}：期望 {en:F6}，实际 {s.Min:F6}（mean 期望 {em:F6} 实际 {s.Mean:F6}）");
                if (area != ea)
                {
                    maxAreaMismatch++;
                    if (maxAreaMismatch <= 8) TestRunner.Info($"maxArea 差异 {a} ↔ {b}：期望 {ea}，实际 {area}");
                }
                if (dup != edup)
                {
                    decisionMismatch++;
                    TestRunner.Info($"判定差异 {a} ↔ {b}：期望 {edup}，实际 {dup} " +
                        $"(mean={s.Mean:F6} min={s.Min:F6} area={area})");
                }
            }
            TestRunner.Info($"对照 {pairCount} 对；SSIM 最大误差 mean={maxMeanErr:E2}, min={maxMinErr:E2}；SSIM 超 1e-6 的对数 {ssimOver1e6}；maxArea 不同 {maxAreaMismatch} 对；判定不同 {decisionMismatch} 对");

            // 断言：判定一致是硬指标；数值误差按实测收紧。
            TestRunner.Check(decisionMismatch == 0, $"重复判定与 Python 完全一致（不同 {decisionMismatch}/{pairCount} 对）");
            TestRunner.Check(maxMeanErr <= 1e-9, $"mean SSIM 最大误差 ≤1e-9（实际 {maxMeanErr:E2}）");
            TestRunner.Check(maxMinErr <= 1e-9, $"min SSIM 最大误差 ≤1e-9（实际 {maxMinErr:E2}）");
            TestRunner.Check(maxAreaMismatch == 0, $"局部差异最大连通域面积与 Python 一致（不同 {maxAreaMismatch}/{pairCount} 对）");
            TestRunner.Check(zeroTol == hashChecked, $"四类哈希与 Python 逐位一致（{zeroTol}/{hashChecked}）");
        }

        private static Thresholds ReadThresholds(JsonObject constants)
        {
            var t = new Thresholds();
            if (constants == null) return t;
            t.SsimMean = constants.GetDouble("ssim_mean", t.SsimMean);
            t.SsimMin = constants.GetDouble("ssim_min", t.SsimMin);
            t.LocalPixel = constants.GetInt("local_pixel", t.LocalPixel);
            t.LocalMinArea = constants.GetInt("local_min_area", t.LocalMinArea);
            var ssimSize = constants.GetArray("ssim_size");
            if (ssimSize != null && ssimSize.Count == 2)
            {
                t.SsimWidth = ssimSize[0].AsInt(256);
                t.SsimHeight = ssimSize[1].AsInt(256);
            }
            var localSize = constants.GetArray("local_diff_size");
            if (localSize != null && localSize.Count == 2)
            {
                t.LocalDiffWidth = localSize[0].AsInt(1024);
                t.LocalDiffHeight = localSize[1].AsInt(1024);
            }
            return t;
        }
    }
}
