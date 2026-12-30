using System;
using System.IO;

namespace Sakura.Core.Imaging
{
    public sealed class Thresholds
    {
        public double SsimMean { get; set; } = 0.99;
        public double SsimMin { get; set; } = 0.85;
        public int LocalPixel { get; set; } = 10;
        public int LocalMinArea { get; set; } = 80;
        public int SsimWidth { get; set; } = 256;
        public int SsimHeight { get; set; } = 256;
        public int LocalDiffWidth { get; set; } = 1024;
        public int LocalDiffHeight { get; set; } = 1024;
        public int PhashTolerance { get; set; } = 2;
        public int FineTolerance { get; set; } = 2;
    }

    public sealed class ImageInfo
    {
        public string Path { get; set; } = "";
        public int Width { get; set; }
        public int Height { get; set; }
        public long FileSize { get; set; }
        public double ModifiedSeconds { get; set; }

        public long Pixels => (long)Width * Height;
    }

    public sealed class ImageHashes
    {
        public string Phash { get; set; } = "";
        public string Dhash { get; set; } = "";
        public string Whash { get; set; } = "";
        public string ColorHash { get; set; } = "";
        public int Width { get; set; }
        public int Height { get; set; }
        public long FileSize { get; set; }
    }

    public sealed class PairAnalysis
    {
        public double MeanSsim { get; set; }
        public double MinSsim { get; set; }
        public int MaxArea { get; set; }
        public bool MeanPass { get; set; }
        public bool MinPass { get; set; }
        public bool AreaPass { get; set; }
        public bool IsDuplicate { get; set; }
    }

    /// <summary>重复图片三层判定的纯算法部分，由调用方提供解码后的 RGB 像素。</summary>
    public static class ImageAnalyzer
    {
        public const int MinFileSize = 100;
        public const int MaxHashDim = 1024;
        public const long LargeImagePixelThreshold = 50_000_000;
        public const int ColorHashBinBits = 3;

        /// <summary>对应 Python compute_hash：先把超过 1024 的边缩到 1024 以内，再对 RGB 图计算四类哈希。</summary>
        public static ImageHashes ComputeHashes(PixelBuffer rgb, int originalWidth, int originalHeight, long fileSize)
        {
            if (rgb.Channels != 3) throw new ArgumentException("需要 RGB 图像", nameof(rgb));
            PixelBuffer work = rgb;
            if (rgb.Width > MaxHashDim || rgb.Height > MaxHashDim)
                work = LanczosResampler.ResizeRgb(rgb, FitWithin(rgb.Width, rgb.Height, MaxHashDim), FitWithinHeight(rgb.Width, rgb.Height, MaxHashDim));

            var hashes = PerceptualHash.ComputeAll(work);
            return new ImageHashes
            {
                Phash = hashes.Phash,
                Dhash = hashes.Dhash,
                Whash = hashes.Whash,
                ColorHash = hashes.ColorHash,
                Width = originalWidth,
                Height = originalHeight,
                FileSize = fileSize
            };
        }

        private static int FitWithin(int w, int h, int limit)
        {
            if (w <= limit && h <= limit) return w;
            double scale = Math.Min((double)limit / w, (double)limit / h);
            return Math.Max(1, (int)Math.Floor(w * scale));
        }

        private static int FitWithinHeight(int w, int h, int limit)
        {
            if (w <= limit && h <= limit) return h;
            double scale = Math.Min((double)limit / w, (double)limit / h);
            return Math.Max(1, (int)Math.Floor(h * scale));
        }

        public static byte[] LoadGrayForSize(PixelBuffer rgb, int targetW, int targetH)
        {
            byte[] gray = rgb.ToGrayscale();
            return LanczosResampler.ResizeGray(gray, rgb.Width, rgb.Height, targetW, targetH);
        }

        public static PairAnalysis AnalyzePair(PixelBuffer a, PixelBuffer b, Thresholds thresholds)
        {
            Thresholds t = thresholds ?? new Thresholds();
            byte[] grayA256 = LoadGrayForSize(a, t.SsimWidth, t.SsimHeight);
            byte[] grayB256 = LoadGrayForSize(b, t.SsimWidth, t.SsimHeight);
            Ssim.Result ssim = Ssim.Compute(grayA256, grayB256, t.SsimWidth, t.SsimHeight);

            byte[] grayA1024 = LoadGrayForSize(a, t.LocalDiffWidth, t.LocalDiffHeight);
            byte[] grayB1024 = LoadGrayForSize(b, t.LocalDiffWidth, t.LocalDiffHeight);
            int maxArea = LocalDiff.MaxComponentArea(grayA1024, grayB1024, t.LocalDiffWidth, t.LocalDiffHeight, t.LocalPixel);

            bool meanPass = ssim.Mean >= t.SsimMean;
            bool minPass = ssim.Min >= t.SsimMin;
            bool areaPass = maxArea < t.LocalMinArea;
            return new PairAnalysis
            {
                MeanSsim = ssim.Mean,
                MinSsim = ssim.Min,
                MaxArea = maxArea,
                MeanPass = meanPass,
                MinPass = minPass,
                AreaPass = areaPass,
                IsDuplicate = meanPass && minPass && areaPass
            };
        }

        public static int HashDistance(string left, string right)
        {
            string a = left ?? "";
            string b = right ?? "";
            int length = Math.Max(a.Length, b.Length);
            a = a.PadLeft(length, '0');
            b = b.PadLeft(length, '0');
            if (length == 0) return 0;
            int distance = 0;
            for (int i = 0; i < length; i++)
            {
                int va = HexValue(a[i]);
                int vb = HexValue(b[i]);
                if (va < 0 || vb < 0) return a == b ? 0 : length * 4;
                int x = va ^ vb;
                while (x != 0)
                {
                    distance += x & 1;
                    x >>= 1;
                }
            }
            return distance;
        }

        private static int HexValue(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            return -1;
        }
    }
}
