using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Sakura.Core.Networking;

namespace Sakura.Platform.Networking
{
    /// <summary>自实现 SOCKS5 + 最小 HTTP/1.1 客户端（无认证 / RFC 1929 用户名密码，支持 HTTP 与 HTTPS）。</summary>
    public sealed class Socks5HttpSession : IDlsiteHttpSession
    {
        private sealed class ProxyFailure : Exception
        {
            public ProxyFailure(string message) : base(message) { }
        }

        private sealed class RawResponse
        {
            public int Status;
            public string ContentType = "";
            public string Location = "";
            public byte[] Body = new byte[0];
        }

        private readonly ProxyConfig _proxy;
        private readonly Dictionary<string, string> _cookies = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "adultchecked", "1" }
        };

        public Socks5HttpSession(ProxyConfig proxy)
        {
            _proxy = proxy ?? throw new ArgumentNullException(nameof(proxy));
        }

        public void Dispose() { }

        private static HttpFetchResult Fail(string kind, string message)
        {
            return new HttpFetchResult { Failed = true, ErrorKind = kind, ErrorMessage = message ?? "" };
        }

        private static bool IsRedirect(int status) => status == 301 || status == 302 || status == 303 || status == 307 || status == 308;

        private static bool IsTimeout(Exception ex)
        {
            Exception current = ex;
            while (current != null)
            {
                if (current is TimeoutException) return true;
                if (current is SocketException socket && socket.SocketErrorCode == SocketError.TimedOut) return true;
                current = current.InnerException;
            }
            return false;
        }

        public HttpFetchResult Get(string url, int timeoutSeconds, CancellationToken token = default(CancellationToken))
        {
            try
            {
                string current = url;
                for (int redirect = 0; redirect <= 10; redirect++)
                {
                    RawResponse response = FetchOnce(current, timeoutSeconds, token);
                    if (IsRedirect(response.Status) && !string.IsNullOrEmpty(response.Location))
                    {
                        if (redirect == 10) return Fail("other", "重定向次数过多");
                        current = new Uri(new Uri(current), response.Location).AbsoluteUri;
                        continue;
                    }
                    return new HttpFetchResult
                    {
                        StatusCode = response.Status,
                        Body = DlsiteText.DecodeBody(response.Body, response.ContentType),
                        ContentType = response.ContentType
                    };
                }
                return Fail("other", "重定向次数过多");
            }
            catch (OperationCanceledException)
            {
                if (token.IsCancellationRequested) throw;
                return Fail("timeout", "请求超时");
            }
            catch (TimeoutException) { return Fail("timeout", "请求超时"); }
            catch (ProxyFailure ex) { return Fail("proxy", ex.Message); }
            catch (AuthenticationException ex) { return Fail("ssl", ex.Message); }
            catch (IOException ex) { return Fail(IsTimeout(ex) ? "timeout" : "connection", DlsiteText.Flatten(ex)); }
            catch (SocketException ex)
            {
                return Fail(ex.SocketErrorCode == SocketError.TimedOut ? "timeout" : "connection", ex.Message);
            }
            catch (Exception ex) { return Fail("connection", ex.Message); }
        }

        private RawResponse FetchOnce(string url, int timeoutSeconds, CancellationToken token)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
                throw new IOException("无效的 URL：" + url);
            bool https = uri.Scheme == "https";
            string host = uri.Host;
            int port = uri.Port;
            string proxyHost = (_proxy.Host ?? "").Trim();
            int proxyPort = _proxy.Port;
            var watch = Stopwatch.StartNew();
            int timeoutMs = timeoutSeconds > 0 ? checked(timeoutSeconds * 1000) : Timeout.Infinite;

            var client = new TcpClient();
            try
            {
                try
                {
                    ConnectWithTimeout(client, proxyHost, proxyPort, timeoutMs, token);
                }
                catch (TimeoutException) { throw; }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    throw new ProxyFailure("无法连接代理 " + proxyHost + ":" + proxyPort + "：" + DlsiteText.Flatten(ex));
                }
                using (client)
                {
                    client.NoDelay = true;
                    NetworkStream network = client.GetStream();
                    SetTimeouts(network, watch, timeoutMs);
                    try
                    {
                        Socks5Handshake(network, host, port);
                    }
                    catch (ProxyFailure) { throw; }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) when (ex is IOException || ex is SocketException)
                    {
                        if (IsTimeout(ex)) throw new TimeoutException();
                        throw new ProxyFailure("SOCKS5 代理握手失败：" + DlsiteText.Flatten(ex));
                    }

                    Stream channel = network;
                    try
                    {
                        if (https)
                        {
                            SetTimeouts(network, watch, timeoutMs);
                            var ssl = new SslStream(network, false);
                            try
                            {
                                ssl.AuthenticateAsClient(host, null, SslProtocols.Tls12 | SslProtocols.Tls11, true);
                            }
                            catch (AuthenticationException)
                            {
                                ssl.Dispose();
                                throw;
                            }
                            catch (IOException ex)
                            {
                                ssl.Dispose();
                                if (IsTimeout(ex)) throw new TimeoutException();
                                throw;
                            }
                            channel = ssl;
                        }
                        SetTimeouts(network, watch, timeoutMs);
                        return HttpExchange(channel, uri);
                    }
                    catch (IOException ex) when (IsTimeout(ex)) { throw new TimeoutException(); }
                    finally
                    {
                        if (!ReferenceEquals(channel, network)) channel.Dispose();
                        network.Dispose();
                    }
                }
            }
            catch (IOException ex) when (IsTimeout(ex)) { throw new TimeoutException(); }
        }

        private static void ConnectWithTimeout(TcpClient client, string host, int port, int timeoutMs, CancellationToken token)
        {
            Task task = client.ConnectAsync(host, port);
            try
            {
                if (!task.Wait(timeoutMs, token)) throw new TimeoutException();
            }
            catch (AggregateException agg)
            {
                if (agg.InnerExceptions.Count == 1) ExceptionDispatchInfo.Capture(agg.InnerExceptions[0]).Throw();
                throw;
            }
        }

        private static int Remaining(Stopwatch watch, int timeoutMs)
        {
            if (timeoutMs == Timeout.Infinite) return Timeout.Infinite;
            int remaining = timeoutMs - (int)watch.ElapsedMilliseconds;
            if (remaining <= 0) throw new TimeoutException();
            return Math.Max(1, remaining);
        }

        private static void SetTimeouts(NetworkStream stream, Stopwatch watch, int timeoutMs)
        {
            if (timeoutMs == Timeout.Infinite)
            {
                stream.ReadTimeout = Timeout.Infinite;
                stream.WriteTimeout = Timeout.Infinite;
            }
            else
            {
                int remaining = Remaining(watch, timeoutMs);
                stream.ReadTimeout = remaining;
                stream.WriteTimeout = remaining;
            }
        }

        // ===================== SOCKS5 =====================
        private void Socks5Handshake(Stream stream, string targetHost, int targetPort)
        {
            string user = _proxy.Username ?? "";
            string pass = _proxy.Password ?? "";
            if (user.Length > 0)
                WriteAll(stream, new byte[] { 5, 2, 0, 2 });
            else
                WriteAll(stream, new byte[] { 5, 1, 0 });
            byte[] greeting = ReadExact(stream, 2);
            if (greeting[0] != 5) throw new ProxyFailure("SOCKS5 代理握手失败（版本不匹配）");
            if (greeting[1] == 0xFF) throw new ProxyFailure("SOCKS5 代理不接受所提供的认证方式");
            if (greeting[1] == 0x02)
            {
                byte[] u = Encoding.UTF8.GetBytes(user);
                byte[] p = Encoding.UTF8.GetBytes(pass);
                if (u.Length > 255 || p.Length > 255) throw new ProxyFailure("SOCKS5 用户名或密码过长");
                var auth = new List<byte> { 1, (byte)u.Length };
                auth.AddRange(u);
                auth.Add((byte)p.Length);
                auth.AddRange(p);
                WriteAll(stream, auth.ToArray());
                byte[] authReply = ReadExact(stream, 2);
                if (authReply[1] != 0) throw new ProxyFailure("SOCKS5 代理认证失败");
            }
            else if (greeting[1] != 0x00)
            {
                throw new ProxyFailure("SOCKS5 代理返回未知认证方式");
            }

            var request = new List<byte> { 5, 1, 0 };
            if (IPAddress.TryParse(targetHost, out IPAddress ip))
            {
                byte[] addr = ip.GetAddressBytes();
                if (addr.Length == 4) { request.Add(1); request.AddRange(addr); }
                else if (addr.Length == 16) { request.Add(4); request.AddRange(addr); }
                else throw new ProxyFailure("目标地址格式无效");
            }
            else
            {
                string asciiHost = targetHost;
                try
                {
                    if (targetHost.Any(ch => ch > 127))
                        asciiHost = new IdnMapping().GetAscii(targetHost);
                }
                catch (Exception) { asciiHost = targetHost; }
                byte[] name = Encoding.UTF8.GetBytes(asciiHost);
                if (name.Length > 255) throw new ProxyFailure("目标主机名过长");
                request.Add(3);
                request.Add((byte)name.Length);
                request.AddRange(name);
            }
            request.Add((byte)(targetPort >> 8));
            request.Add((byte)(targetPort & 0xFF));
            WriteAll(stream, request.ToArray());

            byte[] head = ReadExact(stream, 4);
            if (head[0] != 5) throw new ProxyFailure("SOCKS5 代理响应异常");
            if (head[1] != 0) throw new ProxyFailure($"SOCKS5 连接目标失败（错误码 {head[1]}）");
            int skip;
            if (head[3] == 1) skip = 4;
            else if (head[3] == 4) skip = 16;
            else if (head[3] == 3) skip = ReadExact(stream, 1)[0];
            else throw new ProxyFailure("SOCKS5 代理响应地址类型未知");
            if (skip > 0) ReadExact(stream, skip);
            ReadExact(stream, 2);
        }

        private static void WriteAll(Stream stream, byte[] data)
        {
            stream.Write(data, 0, data.Length);
            stream.Flush();
        }

        private static byte[] ReadExact(Stream stream, int count)
        {
            byte[] buffer = new byte[count];
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(buffer, offset, count - offset);
                if (read <= 0) throw new IOException("连接被对端关闭");
                offset += read;
            }
            return buffer;
        }

        // ===================== HTTP/1.1 =====================
        private sealed class BufferedReader
        {
            private readonly Stream _stream;
            private readonly byte[] _buffer = new byte[8192];
            private int _pos, _len;

            public BufferedReader(Stream stream) { _stream = stream; }

            private int NextByte()
            {
                if (_pos >= _len)
                {
                    _len = _stream.Read(_buffer, 0, _buffer.Length);
                    _pos = 0;
                    if (_len <= 0) return -1;
                }
                return _buffer[_pos++];
            }

            public string ReadLine()
            {
                var bytes = new List<byte>();
                while (true)
                {
                    int b = NextByte();
                    if (b < 0) return bytes.Count > 0 ? Encoding.UTF8.GetString(bytes.ToArray()) : null;
                    if (b == '\n')
                    {
                        if (bytes.Count > 0 && bytes[bytes.Count - 1] == '\r') bytes.RemoveAt(bytes.Count - 1);
                        return Encoding.UTF8.GetString(bytes.ToArray());
                    }
                    bytes.Add((byte)b);
                }
            }

            public byte[] ReadExact(int count)
            {
                byte[] result = new byte[count];
                int offset = 0;
                while (offset < count)
                {
                    if (_pos < _len)
                    {
                        int take = Math.Min(count - offset, _len - _pos);
                        Buffer.BlockCopy(_buffer, _pos, result, offset, take);
                        _pos += take;
                        offset += take;
                        continue;
                    }
                    int read = _stream.Read(result, offset, count - offset);
                    if (read <= 0) throw new IOException("连接被对端关闭");
                    offset += read;
                }
                return result;
            }

            public byte[] ReadToEnd()
            {
                using (var ms = new MemoryStream())
                {
                    if (_pos < _len)
                    {
                        ms.Write(_buffer, _pos, _len - _pos);
                        _pos = _len;
                    }
                    byte[] chunk = new byte[8192];
                    int read;
                    while ((read = _stream.Read(chunk, 0, chunk.Length)) > 0) ms.Write(chunk, 0, read);
                    return ms.ToArray();
                }
            }
        }

        private RawResponse HttpExchange(Stream stream, Uri uri)
        {
            string hostHeader = uri.IsDefaultPort ? uri.Host : uri.Host + ":" + uri.Port;
            var sb = new StringBuilder();
            sb.Append("GET ").Append(uri.PathAndQuery).Append(" HTTP/1.1\r\n");
            sb.Append("Host: ").Append(hostHeader).Append("\r\n");
            sb.Append("User-Agent: ").Append(DlsiteHeaders.UserAgent).Append("\r\n");
            sb.Append("Accept: ").Append(DlsiteHeaders.Accept).Append("\r\n");
            sb.Append("Accept-Language: ").Append(DlsiteHeaders.AcceptLanguage).Append("\r\n");
            sb.Append("Referer: ").Append(DlsiteHeaders.Referer).Append("\r\n");
            if (_cookies.Count > 0)
            {
                var pairs = new List<string>();
                foreach (KeyValuePair<string, string> cookie in _cookies) pairs.Add(cookie.Key + "=" + cookie.Value);
                sb.Append("Cookie: ").Append(string.Join("; ", pairs)).Append("\r\n");
            }
            sb.Append("Connection: close\r\n\r\n");
            WriteAll(stream, Encoding.UTF8.GetBytes(sb.ToString()));

            var reader = new BufferedReader(stream);
            string statusLine = reader.ReadLine();
            if (string.IsNullOrEmpty(statusLine)) throw new IOException("响应为空");
            string[] parts = statusLine.Split(new[] { ' ' }, 3, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int status))
                throw new IOException("响应状态行无效：" + statusLine);

            string contentType = "", location = "", transferEncoding = "";
            long contentLength = -1;
            while (true)
            {
                string line = reader.ReadLine();
                if (string.IsNullOrEmpty(line)) break;
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                string name = line.Substring(0, colon).Trim().ToLowerInvariant();
                string value = line.Substring(colon + 1).Trim();
                if (name == "content-type") contentType = value;
                else if (name == "location") location = value;
                else if (name == "transfer-encoding") transferEncoding = value;
                else if (name == "content-length") long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out contentLength);
                else if (name == "set-cookie") StoreCookie(value);
            }

            byte[] body;
            if (transferEncoding.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                using (var ms = new MemoryStream())
                {
                    while (true)
                    {
                        string sizeLine = reader.ReadLine();
                        if (sizeLine == null) break;
                        int semi = sizeLine.IndexOf(';');
                        if (semi >= 0) sizeLine = sizeLine.Substring(0, semi);
                        sizeLine = sizeLine.Trim();
                        if (sizeLine.Length == 0) continue;
                        int size;
                        try { size = Convert.ToInt32(sizeLine, 16); }
                        catch (Exception) { throw new IOException("chunked 分块长度无效：" + sizeLine); }
                        if (size == 0)
                        {
                            while (true)
                            {
                                string trailer = reader.ReadLine();
                                if (string.IsNullOrEmpty(trailer)) break;
                            }
                            break;
                        }
                        byte[] chunk = reader.ReadExact(size);
                        ms.Write(chunk, 0, chunk.Length);
                        reader.ReadLine();
                    }
                    body = ms.ToArray();
                }
            }
            else if (contentLength >= 0)
            {
                body = reader.ReadExact(checked((int)contentLength));
            }
            else
            {
                body = reader.ReadToEnd();
            }
            return new RawResponse { Status = status, ContentType = contentType, Location = location, Body = body };
        }

        private void StoreCookie(string header)
        {
            int semi = header.IndexOf(';');
            string pairPart = semi >= 0 ? header.Substring(0, semi) : header;
            int eq = pairPart.IndexOf('=');
            if (eq <= 0) return;
            string name = pairPart.Substring(0, eq).Trim();
            string value = pairPart.Substring(eq + 1).Trim();
            if (name.Length > 0) _cookies[name] = value;
        }
    }
}
