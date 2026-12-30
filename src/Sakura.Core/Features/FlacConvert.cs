using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Sakura.Core.FileOps;
using Sakura.Core.Media;
using Sakura.Core.Text;

namespace Sakura.Core.Features
{
    public sealed class ConvertItem
    {
        public string Source { get; set; }
        public string Target { get; set; }
    }

    public sealed class ConvertItemResult
    {
        public string Source { get; set; }
        public string Target { get; set; }
        public long? OriginalSize { get; set; }
        public long? ResultSize { get; set; }
        public bool Ok { get; set; }
        public string Detail { get; set; } = "";
    }

    public sealed class CopyVerifyResult
    {
        public bool Ok { get; set; }
        public string Detail { get; set; } = "";
        public bool Verified { get; set; }
    }

    /// <summary>WAV 转 FLAC：递归扫描、转码，非 WAV 文件原样复制（对应旧版 core/flac_convert.py）。</summary>
    public static class FlacConvert
    {
        private static readonly string[] Units = { "B", "KB", "MB", "GB", "TB" };

        public static string FormatSize(long size)
        {
            double value = Math.Max(0, size);
            int unit = 0;
            while (value >= 1024 && unit < Units.Length - 1) { value /= 1024; unit++; }
            if (unit == 0) return ((long)value).ToString(CultureInfo.InvariantCulture) + "B";
            return value.ToString("F1", CultureInfo.InvariantCulture) + Units[unit];
        }

        public static List<ConvertItem> CollectConvertItems(string sourceRoot, string targetRoot)
        {
            var items = new List<ConvertItem>();
            if (string.IsNullOrWhiteSpace(sourceRoot) || !Fs.DirectoryExists(sourceRoot)) return items;
            string srcRoot = PathUtil.NormalizeDirectory(sourceRoot);
            string dstRoot = PathUtil.NormalizeDirectory(targetRoot);
            var files = new List<string>();
            Walk(srcRoot, files);
            foreach (string source in files)
            {
                string rel = PathUtil.RelativeUnder(srcRoot, source);
                string target = Path.Combine(dstRoot, rel);
                if (string.Equals(Path.GetExtension(source), ".wav", StringComparison.OrdinalIgnoreCase))
                    target = Path.ChangeExtension(target, ".flac");
                items.Add(new ConvertItem { Source = source, Target = target });
            }
            items.Sort((a, b) => string.CompareOrdinal(CaseFold.Fold(a.Source), CaseFold.Fold(b.Source)));
            return items;
        }

        public static List<string> CollectFlacFiles(string root)
        {
            var files = new List<string>();
            if (string.IsNullOrWhiteSpace(root) || !Fs.DirectoryExists(root)) return files;
            Walk(PathUtil.NormalizeDirectory(root), files);
            var result = files.Where(p => string.Equals(Path.GetExtension(p), ".flac", StringComparison.OrdinalIgnoreCase)).ToList();
            result.Sort((a, b) => string.CompareOrdinal(CaseFold.Fold(a), CaseFold.Fold(b)));
            return result;
        }

        private static void Walk(string dir, List<string> files)
        {
            try
            {
                foreach (string file in Fs.GetFiles(dir)) files.Add(PathUtil.FullPath(file));
            }
            catch (Exception) { return; }
            string[] subs;
            try { subs = Fs.GetDirectories(dir); }
            catch (Exception) { return; }
            foreach (string sub in subs) Walk(sub, files);
        }

        public static Tuple<bool, string> ConvertToFlac(string ffmpeg, string source, string target, int timeoutSeconds = 1800, CancellationToken token = default(CancellationToken))
        {
            try
            {
                string parent = Path.GetDirectoryName(PathUtil.FullPath(target));
                if (!string.IsNullOrEmpty(parent)) Fs.CreateDirectory(parent);
            }
            catch (Exception ex)
            {
                return Tuple.Create(false, "无法创建目标文件夹：" + ex.Message);
            }
            FfmpegResult result = FfmpegRunner.Run(ffmpeg, new[]
            {
                "-y", "-loglevel", "error", "-threads", "1", "-i", Fs.ForProcess(source),
                "-map_metadata", "0", "-vn", "-compression_level", "5", Fs.ForProcess(target)
            }, timeoutSeconds, token);
            if (!result.Started) return Tuple.Create(false, result.StartError);
            if (result.TimedOut) return Tuple.Create(false, $"转码超时（超过 {timeoutSeconds} 秒）。");
            if (result.Cancelled) return Tuple.Create(false, "已取消。");
            if (result.ExitCode != 0)
            {
                string detail = (result.StdErr ?? "").Trim();
                return Tuple.Create(false, detail.Length > 0 ? detail : "FFmpeg 返回码 " + result.ExitCode);
            }
            return Tuple.Create(true, "");
        }

        public static Tuple<bool, string> CopyFile(string source, string target)
        {
            try
            {
                string parent = Path.GetDirectoryName(PathUtil.FullPath(target));
                if (!string.IsNullOrEmpty(parent)) Fs.CreateDirectory(parent);
                Fs.CopyFile(source, target, true);
                return Tuple.Create(true, "");
            }
            catch (Exception ex)
            {
                return Tuple.Create(false, "复制失败：" + ex.Message);
            }
        }

        public static Tuple<bool, string> VerifyFlac(string ffmpeg, string path, CancellationToken token = default(CancellationToken))
        {
            return MediaCheck.CheckFile(ffmpeg, path, 300, token);
        }

        /// <summary>复制非 WAV 文件；完整性校验名单内的格式在复制成功后再做 FFmpeg 校验。</summary>
        public static CopyVerifyResult CopyAndVerify(string ffmpeg, string source, string target, CancellationToken token = default(CancellationToken), Action onVerify = null)
        {
            Tuple<bool, string> copy = CopyFile(source, target);
            if (!copy.Item1) return new CopyVerifyResult { Ok = false, Detail = copy.Item2, Verified = false };
            if (!MediaCheck.IsSupported(source)) return new CopyVerifyResult { Ok = true, Verified = false };
            if (onVerify != null) onVerify();
            Tuple<bool, string> verify = VerifyFlac(ffmpeg, target, token);
            if (verify.Item1) return new CopyVerifyResult { Ok = true, Verified = true };
            string detail = string.IsNullOrWhiteSpace(verify.Item2) ? "复制后校验失败。" : "复制后校验失败：" + verify.Item2;
            return new CopyVerifyResult { Ok = false, Detail = detail, Verified = true };
        }
    }
}
