using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Sakura.Core.Imaging
{
    /// <summary>
    /// ImageHash 4.3.2 的 four hashes（默认参数：hash_size=8，highfreq_factor=4，binbits=3）逐行移植。
    /// 输入为 RGB 或灰度 PixelBuffer。
    /// </summary>
    public static class PerceptualHash
    {
        public const int HashSize = 8;

        public sealed class HashValues
        {
            public string Phash;
            public string Dhash;
            public string Whash;
            public string ColorHash;
        }

        public static HashValues ComputeAll(PixelBuffer image)
        {
            return new HashValues
            {
                Phash = Phash(image),
                Dhash = Dhash(image),
                Whash = Whash(image),
                ColorHash = ColorHash(image)
            };
        }

        public static string Phash(PixelBuffer image)
        {
            byte[] gray = image.ToGrayscale();
            byte[] resized = LanczosResampler.ResizeGray(gray, image.Width, image.Height, 32, 32);
            double[] low = DctLowFreq(resized, 32, 32, 8);
            bool[] bits = CompareToMedian(low);
            return BitsToHex(bits);
        }

        public static string Dhash(PixelBuffer image)
        {
            byte[] gray = image.ToGrayscale();
            const int w = HashSize + 1;
            byte[] resized = LanczosResampler.ResizeGray(gray, image.Width, image.Height, w, HashSize);
            var bits = new bool[HashSize * HashSize];
            for (int y = 0; y < HashSize; y++)
            {
                int row = y * w;
                for (int x = 0; x < HashSize; x++)
                    bits[y * HashSize + x] = resized[row + x + 1] > resized[row + x];
            }
            return BitsToHex(bits);
        }

        public static string Whash(PixelBuffer image)
        {
            byte[] gray = image.ToGrayscale();
            int minSide = Math.Min(image.Width, image.Height);
            int imageScale = FloorPowerOfTwo(minSide);
            if (imageScale < HashSize) imageScale = HashSize;

            byte[] resized = LanczosResampler.ResizeGray(gray, image.Width, image.Height, imageScale, imageScale);
            int n = resized.Length;
            var pixels = new double[n];
            double mean = 0.0;
            for (int i = 0; i < n; i++)
            {
                pixels[i] = resized[i] / 255.0;
                mean += pixels[i];
            }
            mean /= n;
            // 去掉最高层 LL（Haar 小波全级分解后令近似系数为 0 再重构）等价于减去全局均值。
            for (int i = 0; i < n; i++) pixels[i] -= mean;

            // pywt.wavedec2(haar) 的 cA：逐级 2x2 求和（公共比例因子不影响与中位数的比较）。
            int size = imageScale;
            double[] current = pixels;
            while (size > HashSize)
            {
                int half = size / 2;
                var next = new double[half * half];
                for (int y = 0; y < half; y++)
                {
                    int r0 = (2 * y) * size;
                    int r1 = r0 + size;
                    int o = y * half;
                    for (int x = 0; x < half; x++)
                    {
                        int c = 2 * x;
                        next[o + x] = current[r0 + c] + current[r0 + c + 1]
                                    + current[r1 + c] + current[r1 + c + 1];
                    }
                }
                current = next;
                size = half;
            }
            bool[] bits = CompareToMedian(current);
            return BitsToHex(bits);
        }

        public static string ColorHash(PixelBuffer image)
        {
            var rgb = image.Channels == 3 ? image : ToRgb(image);
            int count = rgb.Width * rgb.Height;
            byte[] data = rgb.Data;
            int black = 0;
            int gray = 0;
            int colors = 0;
            int faint = 0;
            int bright = 0;
            var faintBins = new int[6];
            var brightBins = new int[6];
            for (int i = 0, p = 0; i < count; i++, p += 3)
            {
                byte r = data[p], g = data[p + 1], b = data[p + 2];
                byte l = PillowColors.RgbToL(r, g, b);
                PillowColors.RgbToHsv(r, g, b, out byte h, out byte s, out _);
                if (l < 32) // 256 // 8
                {
                    black++;
                    continue;
                }
                if (s < 85) // 256 // 3
                {
                    gray++;
                    continue;
                }
                colors++;
                int bin = (int)(h / 42.5); // linspace(0, 255, 7) 的等宽 6 桶
                if (bin > 5) bin = 5;
                if (bin < 0) bin = 0;
                if (s < 170) // 256 * 2 // 3
                {
                    faint++;
                    faintBins[bin]++;
                }
                else if (s > 170)
                {
                    bright++;
                    brightBins[bin]++;
                }
                // s == 170 的像素落入 colors 但不进入任何色相桶，与 numpy 掩码一致。
            }

            int c = Math.Max(1, colors);
            var values = new List<int>(14)
            {
                Math.Min(7, (int)((double)black / count * 8)),
                Math.Min(7, (int)((double)gray / count * 8))
            };
            for (int i = 0; i < 6; i++) values.Add(Math.Min(7, (int)((double)faintBins[i] * 8.0 / c)));
            for (int i = 0; i < 6; i++) values.Add(Math.Min(7, (int)((double)brightBins[i] * 8.0 / c)));

            var bits = new bool[values.Count * 3];
            int at = 0;
            // 严格照搬 ImageHash 的打包表达式：v // 2^(binbits-i-1) % 2^(binbits-i) > 0。
            // 对 3 位而言它并不是标准二进制展开（例如 5 → 111 而不是 101），必须保留。
            foreach (int v in values)
            {
                for (int i = 0; i < 3; i++)
                {
                    int divisor = 1 << (2 - i);
                    int modulus = 1 << (3 - i);
                    bits[at++] = (v / divisor) % modulus > 0;
                }
            }
            return BitsToHex(bits);
        }

        private static PixelBuffer ToRgb(PixelBuffer gray)
        {
            var rgb = new PixelBuffer(gray.Width, gray.Height, 3);
            for (int i = 0, p = 0; i < gray.Data.Length; i++, p += 3)
            {
                byte v = gray.Data[i];
                rgb.Data[p] = v;
                rgb.Data[p + 1] = v;
                rgb.Data[p + 2] = v;
            }
            return rgb;
        }

        private static int FloorPowerOfTwo(int value)
        {
            if (value <= 0) return 0;
            int result = 1;
            while (result <= value / 2) result <<= 1;
            return result;
        }

        /// <summary>scipy.fftpack.dct(type=2, norm=None) 的二维版本，只算前 8x8 低频。</summary>
        private static double[] DctLowFreq(byte[] pixels, int width, int height, int lowSize)
        {
            // cos[k, n] = 2*cos(pi*k*(2n+1)/(2N))，k 仅到 lowSize-1
            var cos = new double[lowSize, width];
            for (int k = 0; k < lowSize; k++)
                for (int n = 0; n < width; n++)
                    cos[k, n] = 2.0 * Math.Cos(Math.PI * k * (2 * n + 1) / (2.0 * width));

            // 先沿列方向（axis 0）变换：col[l, x] = Σ_y cos[l, y] * pixels[y, x]
            var col = new double[lowSize, width];
            for (int x = 0; x < width; x++)
            {
                for (int l = 0; l < lowSize; l++)
                {
                    double sum = 0.0;
                    for (int y = 0; y < height; y++)
                        sum += cos[l, y] * pixels[y * width + x];
                    col[l, x] = sum;
                }
            }

            // 再沿行方向（axis 1）变换：out[l, k] = Σ_x cos[k, x] * col[l, x]。
            // 与 scipy 的调用顺序一致：axis=0 的结果作第一维、axis=1 作第二维，按行优先展平。
            var result = new double[lowSize * lowSize];
            for (int l = 0; l < lowSize; l++)
            {
                for (int k = 0; k < lowSize; k++)
                {
                    double sum = 0.0;
                    for (int x = 0; x < width; x++)
                        sum += cos[k, x] * col[l, x];
                    result[l * lowSize + k] = sum;
                }
            }
            return result;
        }

        /// <summary>numpy.median：偶数个元素取中间两数的平均；返回严格大于中位数的位。</summary>
        private static bool[] CompareToMedian(double[] values)
        {
            double[] sorted = (double[])values.Clone();
            Array.Sort(sorted);
            int n = sorted.Length;
            double median = (n & 1) == 0
                ? (sorted[n / 2 - 1] + sorted[n / 2]) / 2.0
                : sorted[n / 2];
            var bits = new bool[values.Length];
            for (int i = 0; i < values.Length; i++)
                bits[i] = values[i] > median;
            return bits;
        }

        private static string BitsToHex(bool[] bits)
        {
            // ImageHash 的做法：把位串当成二进制整数，再按 ceil(位数/4) 的宽度左补零输出十六进制。
            // 64 位哈希天然按 4 位对齐；colorhash 的 42 位需要在左侧补 2 个零位。
            int width = (bits.Length + 3) / 4;
            int leadingPad = width * 4 - bits.Length;
            var sb = new StringBuilder(width);
            for (int digit = 0; digit < width; digit++)
            {
                int value = 0;
                for (int i = 0; i < 4; i++)
                {
                    int bitIndex = digit * 4 + i - leadingPad;
                    value = (value << 1) | (bitIndex >= 0 && bitIndex < bits.Length && bits[bitIndex] ? 1 : 0);
                }
                sb.Append(value.ToString("x", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }
    }
}
