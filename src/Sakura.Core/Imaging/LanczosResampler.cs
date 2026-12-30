using System;

namespace Sakura.Core.Imaging
{
    /// <summary>
    /// Pillow 10.4 ImagingResample 的 Lanczos-3 逐行移植：
    /// 双通道（横向→纵向）8 位定点（22 位小数）卷积，系数归一化后取整，
    /// 每步累加 1&lt;&lt;21 再右移 22 位并钳制到 0..255。
    /// 只实现无 alpha 的 1 通道与 3 通道，用于灰度与 RGB 缩放。
    /// </summary>
    public static class LanczosResampler
    {
        private const int PrecisionBits = 22;
        private const int PrecisionScale = 1 << PrecisionBits;
        private const int Half = 1 << (PrecisionBits - 1);

        private sealed class CoeffTable
        {
            public int KSize;
            public int[] XMin;
            public int[] Count;
            public int[] Weights; // outSize * KSize
        }

        public static byte[] ResizeGray(byte[] source, int srcW, int srcH, int dstW, int dstH)
        {
            if (srcW == dstW && srcH == dstH) return (byte[])source.Clone();
            var input = new PixelBuffer(srcW, srcH, 1);
            Buffer.BlockCopy(source, 0, input.Data, 0, source.Length);
            PixelBuffer result = Resize(input, dstW, dstH);
            return result.Data;
        }

        public static PixelBuffer ResizeRgb(PixelBuffer source, int dstW, int dstH)
        {
            if (source.Channels != 3) throw new ArgumentException("需要 RGB 三通道图像", nameof(source));
            return Resize(source, dstW, dstH);
        }

        public static PixelBuffer Resize(PixelBuffer source, int dstW, int dstH)
        {
            int channels = source.Channels;
            int w = source.Width;
            int h = source.Height;
            if (dstW <= 0 || dstH <= 0) throw new ArgumentOutOfRangeException("目标尺寸必须为正");
            if (w == dstW && h == dstH)
            {
                var copy = new PixelBuffer(w, h, channels);
                Buffer.BlockCopy(source.Data, 0, copy.Data, 0, source.Data.Length);
                return copy;
            }

            byte[] current = source.Data;
            int curW = w, curH = h;

            if (dstW != w)
            {
                byte[] temp = ResizeHorizontal(current, curW, curH, channels, dstW);
                current = temp;
                curW = dstW;
            }
            if (dstH != h)
            {
                current = ResizeVertical(current, curW, curH, channels, dstH);
                curH = dstH;
            }

            var output = new PixelBuffer(dstW, dstH, channels);
            Buffer.BlockCopy(current, 0, output.Data, 0, current.Length);
            return output;
        }

        private static CoeffTable BuildCoeffs(int inSize, int outSize)
        {
            double scale = (double)inSize / outSize;
            double filterScale = scale < 1.0 ? 1.0 : scale;
            double support = 3.0 * filterScale;
            int ksize = (int)Math.Ceiling(support) * 2 + 1;
            var table = new CoeffTable
            {
                KSize = ksize,
                XMin = new int[outSize],
                Count = new int[outSize],
                Weights = new int[checked(outSize * ksize)]
            };
            double invFilterScale = 1.0 / filterScale;
            var raw = new double[ksize];
            for (int xx = 0; xx < outSize; xx++)
            {
                double center = (xx + 0.5) * scale;
                // 与 C 的 (int) 强制转换一致：向零截断后再钳制。
                int xmin = (int)(center - support + 0.5);
                if (xmin < 0) xmin = 0;
                int xmax = (int)(center + support + 0.5);
                if (xmax > inSize) xmax = inSize;
                int count = xmax - xmin;
                if (count < 0) count = 0;
                double total = 0.0;
                for (int x = 0; x < count; x++)
                {
                    double weight = Lanczos((x + xmin - center + 0.5) * invFilterScale);
                    raw[x] = weight;
                    total += weight;
                }
                for (int x = count; x < ksize; x++) raw[x] = 0.0;
                int offset = xx * ksize;
                for (int x = 0; x < count; x++)
                {
                    double weight = total != 0.0 ? raw[x] / total : raw[x];
                    // 与 normalize_coeffs_8bpc 一致：按符号做四舍五入后截断。
                    table.Weights[offset + x] = weight < 0
                        ? -(int)(-weight * PrecisionScale + 0.5)
                        : (int)(weight * PrecisionScale + 0.5);
                }
                table.XMin[xx] = xmin;
                table.Count[xx] = count;
            }
            return table;
        }

        private static double Lanczos(double x)
        {
            if (x >= -3.0 && x < 3.0) return Sinc(x) * Sinc(x / 3.0);
            return 0.0;
        }

        private static double Sinc(double x)
        {
            if (x == 0.0) return 1.0;
            double px = x * Math.PI;
            return Math.Sin(px) / px;
        }

        private static byte Clip8(long sum)
        {
            long index = sum >> PrecisionBits;
            if (index <= 0) return 0;
            if (index >= 255) return 255;
            return (byte)index;
        }

        private static byte[] ResizeHorizontal(byte[] src, int srcW, int srcH, int channels, int dstW)
        {
            CoeffTable coeffs = BuildCoeffs(srcW, dstW);
            int ksize = coeffs.KSize;
            var dst = new byte[checked(dstW * srcH * channels)];
            for (int y = 0; y < srcH; y++)
            {
                int srcRow = y * srcW * channels;
                int dstRow = y * dstW * channels;
                for (int x = 0; x < dstW; x++)
                {
                    int xmin = coeffs.XMin[x];
                    int count = coeffs.Count[x];
                    int wOffset = x * ksize;
                    int baseSrc = srcRow + xmin * channels;
                    int baseDst = dstRow + x * channels;
                    for (int ch = 0; ch < channels; ch++)
                    {
                        long sum = Half;
                        for (int k = 0; k < count; k++)
                            sum += src[baseSrc + k * channels + ch] * (long)coeffs.Weights[wOffset + k];
                        dst[baseDst + ch] = Clip8(sum);
                    }
                }
            }
            return dst;
        }

        private static byte[] ResizeVertical(byte[] src, int width, int srcH, int channels, int dstH)
        {
            CoeffTable coeffs = BuildCoeffs(srcH, dstH);
            int ksize = coeffs.KSize;
            int stride = width * channels;
            var dst = new byte[checked(width * dstH * channels)];
            for (int y = 0; y < dstH; y++)
            {
                int ymin = coeffs.XMin[y];
                int count = coeffs.Count[y];
                int wOffset = y * ksize;
                int dstRow = y * stride;
                for (int x = 0; x < width; x++)
                {
                    int baseSrc = ymin * stride + x * channels;
                    int baseDst = dstRow + x * channels;
                    for (int ch = 0; ch < channels; ch++)
                    {
                        long sum = Half;
                        for (int k = 0; k < count; k++)
                            sum += src[baseSrc + k * stride + ch] * (long)coeffs.Weights[wOffset + k];
                        dst[baseDst + ch] = Clip8(sum);
                    }
                }
            }
            return dst;
        }
    }
}
