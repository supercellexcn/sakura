using System;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Sakura.Core.Networking;

namespace Sakura.Platform.Networking
{
    public sealed class HttpFetchResult
    {
        public int StatusCode { get; set; }
        public string Body { get; set; } = "";
        public string ContentType { get; set; } = "";
        public bool Failed { get; set; }
        public string ErrorKind { get; set; } = ""; // proxy / timeout / ssl / connection / other
        public string ErrorMessage { get; set; } = "";
    }

    public interface IDlsiteHttpSession : IDisposable
    {
        HttpFetchResult Get(string url, int timeoutSeconds, System.Threading.CancellationToken token = default(System.Threading.CancellationToken));
    }

    public static class DlsiteHeaders
    {
        public const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/151.0.0.0 Safari/537.36";
        public const string Accept = "text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,*/*;q=0.8";
        public const string AcceptLanguage = "ja-JP,ja;q=0.9,en-US;q=0.8,en;q=0.7";
        public const string Referer = "https://www.dlsite.com/";
        public const string Cookie = "adultchecked=1";
    }

    public static class DlsiteText
    {
        private static readonly Regex CharsetRegex = new Regex(@"charset\s*=\s*[""']?([^;""'\s]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>按 Content-Type 的 charset 解码；缺少 charset 时用 UTF-8（与旧版 requests 行为一致）。</summary>
        public static string DecodeBody(byte[] bytes, string contentType)
        {
            if (bytes == null || bytes.Length == 0) return "";
            string text = contentType ?? "";
            Encoding encoding = new UTF8Encoding(false);
            if (text.IndexOf("charset", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Match match = CharsetRegex.Match(text);
                if (match.Success)
                {
                    try { encoding = Encoding.GetEncoding(match.Groups[1].Value.Trim().Trim('"', '\'')); }
                    catch (Exception) { encoding = new UTF8Encoding(false); }
                }
            }
            return encoding.GetString(bytes);
        }

        public static string Flatten(Exception ex)
        {
            Exception current = ex;
            string message = ex != null ? ex.Message : "";
            while (current != null)
            {
                if (!string.IsNullOrEmpty(current.Message)) message = current.Message;
                if (current is AggregateException agg && agg.InnerExceptions.Count > 0) current = agg.InnerExceptions[0];
                else current = current.InnerException;
            }
            return message;
        }
    }
}
