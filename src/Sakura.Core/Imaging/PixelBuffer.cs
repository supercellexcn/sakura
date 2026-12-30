using System;

namespace Sakura.Core.Imaging
{
    /// <summary>解码后的像素缓冲：行优先，1 通道灰度或 3 通道 RGB（不带 alpha）。</summary>
    public sealed class PixelBuffer
    {
        public int Width { get; }
        public int Height { get; }
        public int Channels { get; }
        public byte[] Data { get; }

        public PixelBuffer(int width, int height, int channels)
        {
            if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
            if (channels != 1 && channels != 3) throw new ArgumentOutOfRangeException(nameof(channels));
            Width = width;
            Height = height;
            Channels = channels;
            Data = new byte[checked(width * height * channels)];
        }

        public int PixelCount => Width * Height;

        public byte[] ToGrayscale()
        {
            if (Channels == 1) return (byte[])Data.Clone();
            var gray = new byte[Width * Height];
            byte[] src = Data;
            for (int i = 0, j = 0; i < gray.Length; i++, j += 3)
                gray[i] = PillowColors.RgbToL(src[j], src[j + 1], src[j + 2]);
            return gray;
        }
    }

    /// <summary>与 Pillow 10.4 一致的整数颜色转换（L24 / rgb2hsv_row）。</summary>
    public static class PillowColors
    {
        public static byte RgbToL(byte r, byte g, byte b)
        {
            return (byte)((r * 19595 + g * 38470 + b * 7471 + 0x8000) >> 16);
        }

        /// <summary>对应 Pillow 的 rgb2hsv_row：返回 (H, S, V)，各 0..255。</summary>
        public static void RgbToHsv(byte r, byte g, byte b, out byte h, out byte s, out byte v)
        {
            byte maxc = Math.Max(r, Math.Max(g, b));
            byte minc = Math.Min(r, Math.Min(g, b));
            v = maxc;
            if (minc == maxc)
            {
                h = 0;
                s = 0;
                return;
            }
            float cr = (float)(maxc - minc);
            float sf = cr / (float)maxc;
            float rc = (float)(maxc - r) / cr;
            float gc = (float)(maxc - g) / cr;
            float bc = (float)(maxc - b) / cr;
            float hf;
            if (r == maxc) hf = bc - gc;
            else if (g == maxc) hf = 2.0f + rc - bc;
            else hf = 4.0f + gc - rc;
            // 与 C 源码一致：h/6.0 + 1.0 以及 fmod 走 double，再转回 float 截断取整。
            double hd = ((double)hf / 6.0) + 1.0;
            hd = hd - Math.Floor(hd); // C fmod(x, 1.0) 对正数；hd 范围约为 (2/3, 5/3)
            float h2 = (float)hd;
            int hi = (int)(h2 * 255.0f);
            int si = (int)(sf * 255.0f);
            h = (byte)Clip8(hi);
            s = (byte)Clip8(si);
        }

        private static int Clip8(int value)
        {
            if (value < 0) return 0;
            if (value > 255) return 255;
            return value;
        }
    }
}
