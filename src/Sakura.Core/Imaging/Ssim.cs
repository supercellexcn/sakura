using System;

namespace Sakura.Core.Imaging
{
    /// <summary>
    /// skimage.metrics.structural_similarity 默认参数（win_size=7、均匀窗、样本协方差、data_range=255）
    /// 的移植。输入为同尺寸 8 位灰度；只计算忽略 3 像素边缘后的有效区域。
    /// </summary>
    public static class Ssim
    {
        public const int WindowSize = 7;
        private const int Pad = 3;
        private const double K1 = 0.01;
        private const double K2 = 0.03;

        public struct Result
        {
            public double Mean;
            public double Min;
        }

        /// <summary>
        /// 与 skimage 一致：先对整幅图做 reflect 边界（scipy.ndimage.uniform_filter 默认模式）的
        /// 7x7 均值滤波得到完整 SSIM 图，均值只统计去掉 3 像素边缘后的内部区域，
        /// 而调用方拿到的 ssim_map.min() 是最整幅图的（含边界）最小值。
        /// </summary>
        public static Result Compute(byte[] a, byte[] b, int width, int height)
        {
            if (a.Length != width * height || b.Length != width * height)
                throw new ArgumentException("SSIM 输入尺寸不一致");
            const int n = WindowSize;
            const double np = n * n;
            const double covNorm = np / (np - 1.0);
            const double dataRange = 255.0;
            const double c1 = (K1 * dataRange) * (K1 * dataRange);
            const double c2 = (K2 * dataRange) * (K2 * dataRange);

            double sum = 0.0;
            double min = double.PositiveInfinity;
            int count = 0;

            for (int y = 0; y < height; y++)
            {
                bool interiorRow = y >= Pad && y < height - Pad;
                for (int x = 0; x < width; x++)
                {
                    double sxx = 0.0, syy = 0.0, sxy = 0.0, sx = 0.0, sy = 0.0;
                    for (int wy = -Pad; wy <= Pad; wy++)
                    {
                        int syi = Reflect(y + wy, height);
                        int row = syi * width;
                        for (int wx = -Pad; wx <= Pad; wx++)
                        {
                            int sxi = Reflect(x + wx, width);
                            double va = a[row + sxi];
                            double vb = b[row + sxi];
                            sx += va;
                            sy += vb;
                            sxx += va * va;
                            syy += vb * vb;
                            sxy += va * vb;
                        }
                    }
                    double ux = sx / np;
                    double uy = sy / np;
                    double uxx = sxx / np;
                    double uyy = syy / np;
                    double uxy = sxy / np;
                    double vx = covNorm * (uxx - ux * ux);
                    double vy = covNorm * (uyy - uy * uy);
                    double vxy = covNorm * (uxy - ux * uy);
                    double a1 = 2.0 * ux * uy + c1;
                    double a2 = 2.0 * vxy + c2;
                    double b1 = ux * ux + uy * uy + c1;
                    double b2 = vx + vy + c2;
                    double s = (a1 * a2) / (b1 * b2);
                    if (s < min) min = s;
                    if (interiorRow && x >= Pad && x < width - Pad)
                    {
                        sum += s;
                        count++;
                    }
                }
            }
            if (count == 0) return new Result { Mean = 0.0, Min = 0.0 };
            return new Result { Mean = sum / count, Min = min };
        }

        /// <summary>
        /// scipy.ndimage 的 'reflect'（即 numpy 的 symmetric）：d c b | a b c d | c b a，
        /// 边界像素重复一次（-1→0，n→n-1）。
        /// </summary>
        private static int Reflect(int index, int length)
        {
            if (length == 1) return 0;
            while (index < 0 || index >= length)
            {
                if (index < 0) index = -index - 1;
                if (index >= length) index = 2 * length - 1 - index;
            }
            return index;
        }
    }
}
