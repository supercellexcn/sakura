using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sakura.Core.FileOps;

namespace Sakura.App.Services
{
    /// <summary>缩略图 / 大图解码，按最长边等比缩放，失败返回 null。</summary>
    public static class ImageLoader
    {
        public static BitmapSource LoadThumbnail(string path, int edge)
        {
            if (string.IsNullOrEmpty(path)) return null;
            try
            {
                using (var stream = Fs.OpenReadShared(path))
                {
                    var decoder = BitmapDecoder.Create(
                        stream,
                        BitmapCreateOptions.IgnoreColorProfile,
                        BitmapCacheOption.OnLoad);
                    if (decoder.Frames == null || decoder.Frames.Count == 0) return null;
                    BitmapSource frame = decoder.Frames[0];
                    int w = frame.PixelWidth;
                    int h = frame.PixelHeight;
                    int max = Math.Max(w, h);
                    if (max > edge && max > 0)
                    {
                        double scale = (double)edge / max;
                        int tw = Math.Max(1, (int)Math.Round(w * scale, MidpointRounding.AwayFromZero));
                        int th = Math.Max(1, (int)Math.Round(h * scale, MidpointRounding.AwayFromZero));
                        var transformed = new TransformedBitmap(frame, new ScaleTransform((double)tw / w, (double)th / h));
                        frame = transformed;
                    }
                    if (frame.CanFreeze) frame.Freeze();
                    return frame;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
