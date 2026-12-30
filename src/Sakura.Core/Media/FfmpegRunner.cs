using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;

namespace Sakura.Core.Media
{
    public sealed class FfmpegResult
    {
        public int ExitCode { get; set; }
        public string StdErr { get; set; } = "";
        public string StdOut { get; set; } = "";
        public bool TimedOut { get; set; }
        public bool Cancelled { get; set; }
        public string StartError { get; set; } = "";
        public bool Started => string.IsNullOrEmpty(StartError);
    }

    /// <summary>带超时与取消的 FFmpeg 进程调用；不弹控制台窗口，参数按 Windows 命令行规则转义。</summary>
    public static class FfmpegRunner
    {
        public static string BuildArguments(IEnumerable<string> args)
        {
            var sb = new StringBuilder();
            foreach (string arg in args)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(Quote(arg ?? ""));
            }
            return sb.ToString();
        }

        private static string Quote(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0) return arg;
            var sb = new StringBuilder();
            sb.Append('"');
            int backslashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0) { sb.Append('\\', backslashes); backslashes = 0; }
                    sb.Append(c);
                }
            }
            if (backslashes > 0) sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }

        public static FfmpegResult Run(string ffmpeg, IEnumerable<string> args, int timeoutSeconds, CancellationToken token = default(CancellationToken))
        {
            var result = new FfmpegResult();
            if (string.IsNullOrWhiteSpace(ffmpeg))
            {
                result.StartError = "找不到 FFmpeg，可执行文件不存在。";
                return result;
            }
            var info = new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = BuildArguments(args),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            Process process = null;
            try
            {
                process = Process.Start(info);
                if (process == null)
                {
                    result.StartError = "无法启动 FFmpeg：进程未创建。";
                    return result;
                }
            }
            catch (Exception ex)
            {
                result.StartError = ex is System.ComponentModel.Win32Exception
                    ? "找不到 FFmpeg，可执行文件不存在。"
                    : "无法启动 FFmpeg：" + ex.Message;
                return result;
            }

            using (process)
            {
                var outTask = process.StandardOutput.ReadToEndAsync();
                var errTask = process.StandardError.ReadToEndAsync();
                using (token.Register(() => { try { if (!process.HasExited) process.Kill(); } catch { } }))
                {
                    int timeoutMs = timeoutSeconds > 0 ? checked(timeoutSeconds * 1000) : Timeout.Infinite;
                    bool exited = process.WaitForExit(timeoutMs);
                    if (!exited)
                    {
                        try { process.Kill(); } catch { }
                        try { process.WaitForExit(3000); } catch { }
                        result.TimedOut = !token.IsCancellationRequested;
                        result.Cancelled = token.IsCancellationRequested;
                    }
                    else
                    {
                        result.Cancelled = token.IsCancellationRequested;
                    }
                }
                try { result.StdOut = outTask.GetAwaiter().GetResult() ?? ""; } catch { }
                try { result.StdErr = errTask.GetAwaiter().GetResult() ?? ""; } catch { }
                try { result.ExitCode = process.HasExited ? process.ExitCode : -1; } catch { result.ExitCode = -1; }
            }
            return result;
        }
    }
}
