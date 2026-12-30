using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sakura.Core.FileOps;
using Sakura.Core.Imaging;

namespace Sakura.Platform.Imaging
{
    /// <summary>WIC（Windows Imaging Component）解码：通过 WPF 的 BitmapDecoder 读入后统一转成 RGB 三通道。</summary>
    public static class WicImageDecoder
    {
        public static PixelBuffer DecodeRgb(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("图片路径为空", nameof(path));
            using (var stream = Fs.OpenReadShared(path))
            {
                var decoder = BitmapDecoder.Create(
                    stream,
                    BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.PreservePixelFormat,
                    BitmapCacheOption.OnLoad);
                if (decoder.Frames == null || decoder.Frames.Count == 0)
                    throw new InvalidDataException("图片没有可解码的帧");
                BitmapSource source = decoder.Frames[0];
                if (source.Format != PixelFormats.Bgra32)
                    source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0.0);
                int width = source.PixelWidth;
                int height = source.PixelHeight;
                if (width <= 0 || height <= 0) throw new InvalidDataException("图片尺寸无效");
                int stride = checked(width * 4);
                var bgra = new byte[checked(stride * height)];
                source.CopyPixels(bgra, stride, 0);

                var rgb = new PixelBuffer(width, height, 3);
                byte[] data = rgb.Data;
                for (int i = 0, s = 0, d = 0; i < width * height; i++, s += 4, d += 3)
                {
                    // WIC 输出 BGRA，这里重排为 RGB 并丢弃 alpha（与 Pillow convert("RGB") 丢弃 alpha 的语义一致）。
                    data[d] = bgra[s + 2];
                    data[d + 1] = bgra[s + 1];
                    data[d + 2] = bgra[s];
                }
                return rgb;
            }
        }

        public static bool TryDecodeRgb(string path, out PixelBuffer buffer, out string error)
        {
            try
            {
                buffer = DecodeRgb(path);
                error = "";
                return true;
            }
            catch (Exception ex)
            {
                buffer = null;
                error = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }
    }
}
