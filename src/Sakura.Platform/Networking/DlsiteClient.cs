using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Sakura.Core.Json;
using Sakura.Core.Networking;

namespace Sakura.Platform.Networking
{
    /// <summary>DLsite 作品信息抓取（对应旧版 core/audio_info.py 的 fetch_work_info 与重试策略）。</summary>
    public sealed class DlsiteClient
    {
        private sealed class TransportFailure : Exception
        {
            public string Kind { get; }
            public TransportFailure(string kind, string message) : base(message) { Kind = kind; }
        }

        private static readonly Regex WholeRj = new Regex("^(?:RJ|RE|VJ|BJ)\\d{6,8}$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly ProxyConfig _proxy;
        private readonly Func<ProxyConfig, IDlsiteHttpSession> _sessionFactory;
        private readonly Func<int, CancellationToken, Task> _sleep;
        private readonly Random _random = new Random();

        public DlsiteClient(
            ProxyConfig proxy,
            Func<ProxyConfig, IDlsiteHttpSession> sessionFactory = null,
            Func<int, CancellationToken, Task> sleep = null)
        {
            _proxy = proxy;
            _sessionFactory = sessionFactory ?? DefaultSessionFactory;
            _sleep = sleep ?? ((ms, token) => Task.Delay(ms, token));
        }

        public static IDlsiteHttpSession DefaultSessionFactory(ProxyConfig proxy)
        {
            ProxyConfig effective = proxy ?? new ProxyConfig { Mode = ProxyConfig.ModeSystem };
            if (effective.Mode == ProxyConfig.ModeCustom && effective.Scheme == ProxyConfig.SchemeSocks5)
                return new Socks5HttpSession(effective);
            return new HttpClientSession(effective);
        }

        /// <summary>便捷入口：按配置创建会话并抓取作品信息（失败抛 AudioInfoException）。</summary>
        public static WorkInfo FetchWorkInfo(
            string rjCode, ProxyConfig proxy, int timeout = 20, int retries = 3, CancellationToken token = default(CancellationToken))
        {
            var client = new DlsiteClient(proxy);
            return client.Fetch(rjCode, timeout, retries, token);
        }

        public WorkInfo Fetch(string rjCode, int timeout = 20, int retries = 3, CancellationToken token = default(CancellationToken))
        {
            string code = (rjCode ?? "").Trim().ToUpperInvariant();
            if (!WholeRj.IsMatch(code))
                throw new AudioInfoException($"作品编号不合法：{(code.Length == 0 ? "空" : code)}");

            string lastError = "未知错误";
            using (IDlsiteHttpSession session = _sessionFactory(_proxy))
            {
                JsonObject payload = ApiWork(session, code, 15, token);
                Tuple<string, string> apiCodes = DlsiteAudioInfo.CodesFromApiEditions(
                    payload != null && payload.TryGetValue("language_editions", out JsonValue editions) ? editions : null);
                string apiJp = apiCodes.Item1;
                string apiCn = apiCodes.Item2;

                string cnTitle = "";
                if (apiCn.Length > 0 && !string.Equals(apiCn, code, StringComparison.OrdinalIgnoreCase))
                {
                    JsonObject cnPayload = ApiWork(session, apiCn, 15, token);
                    if (cnPayload != null) cnTitle = cnPayload.GetString("work_name", "").Trim();
                }

                for (int attempt = 1; attempt <= retries; attempt++)
                {
                    try
                    {
                        bool foundAny = false;
                        foreach (string section in DlsiteAudioInfo.Sections)
                        {
                            string url = DlsiteAudioInfo.PageUrlTemplate.Replace("{section}", section).Replace("{rj}", code);
                            HttpFetchResult response = session.Get(url, timeout, token);
                            if (response == null) throw new TransportFailure("other", "空响应");
                            if (response.Failed) throw new TransportFailure(response.ErrorKind, response.ErrorMessage);
                            if (response.StatusCode == 404)
                            {
                                lastError = DlsiteAudioInfo.StatusError(404);
                                continue;
                            }
                            foundAny = true;
                            string error = DlsiteAudioInfo.StatusError(response.StatusCode);
                            if (!string.IsNullOrEmpty(error)) throw new AudioInfoException(error);
                            WorkInfo info = DlsiteAudioInfo.ParseWorkInfo(response.Body ?? "");
                            string apiTitle = payload != null ? payload.GetString("work_name", "").Trim() : "";
                            return new WorkInfo
                            {
                                VoiceActors = info.VoiceActors,
                                AllAges = info.AgeKnown ? info.AllAges : ApiGeneral(payload),
                                Title = FirstNonEmpty(cnTitle, info.Title, apiTitle),
                                JpCode = FirstNonEmpty(apiJp, info.JpCode, code),
                                CnCode = FirstNonEmpty(apiCn, info.CnCode),
                                AgeKnown = true
                            };
                        }
                        if (!foundAny) throw new AudioInfoException(lastError);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (AudioInfoException ex)
                    {
                        lastError = ex.Message;
                        if (lastError.Contains("407") || lastError.Contains("403") || lastError.Contains("404"))
                            break;
                    }
                    catch (TransportFailure ex)
                    {
                        lastError = NetworkErrorText(ex.Kind, ex.Message);
                    }
                    catch (Exception ex)
                    {
                        lastError = DlsiteText.Flatten(ex);
                    }

                    if (attempt < retries && !token.IsCancellationRequested)
                    {
                        int delayMs = _random.Next(2000, 4001);
                        try { _sleep(delayMs, token).GetAwaiter().GetResult(); }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception) { }
                    }
                }
            }
            throw new AudioInfoException("无法获取 DLsite 页面：" + lastError);
        }

        private static string FirstNonEmpty(params string[] values)
        {
            foreach (string value in values)
                if (!string.IsNullOrEmpty(value)) return value;
            return "";
        }

        private static string NetworkErrorText(string kind, string message)
        {
            switch (kind)
            {
                case "proxy": return "代理连接失败：" + message;
                case "ssl": return "TLS 握手失败：" + message;
                case "timeout": return "请求超时";
                case "connection": return "网络连接失败：" + message;
                default: return message ?? "";
            }
        }

        private static bool ApiGeneral(JsonObject payload)
        {
            if (payload == null) return false;
            if (payload.GetString("age_category_string", "") == "general") return true;
            return payload.ContainsKey("age_category") && payload["age_category"].AsInt(-1) == 1;
        }

        private static JsonObject ApiWork(IDlsiteHttpSession session, string rjCode, int timeout, CancellationToken token)
        {
            try
            {
                string url = DlsiteAudioInfo.ApiUrlTemplate.Replace("{rj}", rjCode);
                HttpFetchResult response = session.Get(url, timeout, token);
                if (response == null || response.Failed || response.StatusCode != 200) return null;
                if (!JsonParser.TryParse(response.Body ?? "", out JsonValue value)) return null;
                if (value.Kind != JsonValue.ValueKind.Array || value.ArrayValue.Count == 0) return null;
                JsonValue first = value.ArrayValue[0];
                return first.Kind == JsonValue.ValueKind.Object ? first.ObjectValue : null;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
