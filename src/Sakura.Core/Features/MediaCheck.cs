using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Sakura.Core.FileOps;
using Sakura.Core.Media;
using Sakura.Core.Text;

namespace Sakura.Core.Features
{
    /// <summary>使用 FFmpeg 校验图片/音频文件能否完整解码（对应旧版 core/media_check.py）。</summary>
    public static class MediaCheck
    {
        public static readonly HashSet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png"
        };

        public static readonly HashSet<string> AudioExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".wav", ".mp3", ".flac"
        };

        public static readonly HashSet<string> SupportedExtensions = new HashSet<string>(
            ImageExtensions.Concat(AudioExtensions), StringComparer.OrdinalIgnoreCase);

        public static bool IsSupported(string path) => IsSupported(path, true, true);

        public static bool IsSupported(string path, bool images, bool audio)
        {
            string ext = Path.GetExtension(path) ?? "";
            if (images && ImageExtensions.Contains(ext)) return true;
            if (audio && AudioExtensions.Contains(ext)) return true;
            return false;
        }

        public static List<string> CollectSupportedFiles(string root) => CollectSupportedFiles(root, true, true);

        public static List<string> CollectSupportedFiles(string root, bool images, bool audio)
        {
            var files = new List<string>();
            if (string.IsNullOrWhiteSpace(root) || !Fs.DirectoryExists(root)) return files;
            Walk(root, files, images, audio);
            files.Sort((a, b) => string.CompareOrdinal(CaseFold.Fold(a), CaseFold.Fold(b)));
            return files;
        }

        private static void Walk(string dir, List<string> files, bool images, bool audio)
        {
            string[] names;
            try { names = Fs.GetFiles(dir); }
            catch (Exception) { return; }
            foreach (string path in names)
                if (IsSupported(path, images, audio)) files.Add(PathUtil.FullPath(path));
            string[] subs;
            try { subs = Fs.GetDirectories(dir); }
            catch (Exception) { return; }
            foreach (string sub in subs) Walk(sub, files, images, audio);
        }

        public static Tuple<bool, string> CheckFile(string ffmpeg, string path, int timeoutSeconds = 300, CancellationToken token = default(CancellationToken))
        {
            FfmpegResult result = FfmpegRunner.Run(ffmpeg, new[] { "-v", "error", "-i", Fs.ForProcess(path), "-f", "null", "-" }, timeoutSeconds, token);
            if (!result.Started) return Tuple.Create(false, result.StartError);
            if (result.TimedOut) return Tuple.Create(false, $"校验超时（超过 {timeoutSeconds} 秒）。");
            if (result.Cancelled) return Tuple.Create(false, "已取消。");
            if (result.ExitCode != 0)
            {
                string detail = (result.StdErr ?? "").Trim();
                return Tuple.Create(false, detail.Length > 0 ? detail : "FFmpeg 返回码 " + result.ExitCode);
            }
            return Tuple.Create(true, "");
        }
    }
}
