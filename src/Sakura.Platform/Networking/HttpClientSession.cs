using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using Sakura.Core.Networking;

namespace Sakura.Platform.Networking
{
    /// <summary>跟随系统 / 直连 / 自定义 HTTP 代理的请求会话（基于 HttpClient）。</summary>
    public sealed class HttpClientSession : IDlsiteHttpSession
    {
        private readonly HttpClient _client;
        private readonly ProxyConfig _proxy;

        public HttpClientSession(ProxyConfig proxy)
        {
            _proxy = proxy ?? new ProxyConfig { Mode = ProxyConfig.ModeSystem };
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 10,
                UseCookies = true,
                CookieContainer = new CookieContainer(),
                AutomaticDecompression = DecompressionMethods.None
            };
            if (_proxy.Mode == ProxyConfig.ModeDirect)
            {
                handler.UseProxy = false;
            }
            else if (_proxy.Mode == ProxyConfig.ModeCustom)
            {
                handler.UseProxy = true;
                var webProxy = new WebProxy((_proxy.Host ?? "").Trim(), _proxy.Port);
                if (!string.IsNullOrEmpty(_proxy.Username))
                    webProxy.Credentials = new NetworkCredential(_proxy.Username, _proxy.Password ?? "");
                handler.Proxy = webProxy;
            }
            else
            {
                handler.UseProxy = true;
                handler.Proxy = null;
            }
            try
            {
                handler.CookieContainer.Add(new Uri("https://www.dlsite.com/"),
                    new Cookie("adultchecked", "1", "/", ".dlsite.com"));
            }
            catch (Exception) { }

            _client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            _client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", DlsiteHeaders.UserAgent);
            _client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", DlsiteHeaders.Accept);
            _client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", DlsiteHeaders.AcceptLanguage);
            _client.DefaultRequestHeaders.Referrer = new Uri(DlsiteHeaders.Referer);
            if (_proxy.Mode == ProxyConfig.ModeCustom && _proxy.Scheme == ProxyConfig.SchemeHttp && !string.IsNullOrEmpty(_proxy.Username))
            {
                string pair = Convert.ToBase64String(Encoding.UTF8.GetBytes(_proxy.Username + ":" + (_proxy.Password ?? "")));
                _client.DefaultRequestHeaders.ProxyAuthorization = new AuthenticationHeaderValue("Basic", pair);
            }
        }

        public void Dispose()
        {
            try { _client.Dispose(); } catch (Exception) { }
        }

        private static HttpFetchResult Fail(string kind, string message)
        {
            return new HttpFetchResult { Failed = true, ErrorKind = kind, ErrorMessage = message ?? "" };
        }

        public HttpFetchResult Get(string url, int timeoutSeconds, CancellationToken token = default(CancellationToken))
        {
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                if (timeoutSeconds > 0) cts.CancelAfter(timeoutSeconds * 1000);
                try
                {
                    using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                    using (HttpResponseMessage response = _client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cts.Token).GetAwaiter().GetResult())
                    {
                        byte[] bytes = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                        string contentType = response.Content.Headers.ContentType != null
                            ? response.Content.Headers.ContentType.ToString()
                            : "";
                        return new HttpFetchResult
                        {
                            StatusCode = (int)response.StatusCode,
                            Body = DlsiteText.DecodeBody(bytes, contentType),
                            ContentType = contentType
                        };
                    }
                }
                catch (OperationCanceledException)
                {
                    if (token.IsCancellationRequested) throw;
                    return Fail("timeout", "请求超时");
                }
                catch (Exception ex)
                {
                    return Classify(ex, cts);
                }
            }
        }

        private HttpFetchResult Classify(Exception ex, CancellationTokenSource cts)
        {
            if (cts != null && cts.IsCancellationRequested) return Fail("timeout", "请求超时");
            bool ssl = false, timeout = false, nameFailure = false, connectFailure = false, proxyNameFailure = false;
            Exception current = ex;
            while (current != null)
            {
                if (current is TimeoutException) timeout = true;
                if (current is AuthenticationException) ssl = true;
                if (current is WebException web)
                {
                    if (web.Status == WebExceptionStatus.Timeout) timeout = true;
                    if (web.Status == WebExceptionStatus.SecureChannelFailure || web.Status == WebExceptionStatus.TrustFailure) ssl = true;
                    if (web.Status == WebExceptionStatus.NameResolutionFailure) nameFailure = true;
                    if (web.Status == WebExceptionStatus.ProxyNameResolutionFailure) proxyNameFailure = true;
                    if (web.Status == WebExceptionStatus.ConnectFailure) connectFailure = true;
                }
                if (current is System.Net.Sockets.SocketException socket && socket.SocketErrorCode == System.Net.Sockets.SocketError.TimedOut)
                    timeout = true;
                if (current is AggregateException agg && agg.InnerExceptions.Count == 1)
                {
                    current = agg.InnerExceptions[0];
                    continue;
                }
                current = current.InnerException;
            }
            string message = DlsiteText.Flatten(ex);
            if (timeout) return Fail("timeout", "请求超时");
            if (ssl) return Fail("ssl", message);
            bool customHttp = _proxy.Mode == ProxyConfig.ModeCustom && _proxy.Scheme == ProxyConfig.SchemeHttp;
            if (customHttp && (proxyNameFailure || nameFailure || connectFailure)) return Fail("proxy", message);
            if (nameFailure || connectFailure) return Fail("connection", message);
            return Fail("connection", message);
        }
    }
}
