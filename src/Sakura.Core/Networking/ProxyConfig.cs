using System;

namespace Sakura.Core.Networking
{
    /// <summary>网络代理配置（对应旧版 app/core/proxy.py）。</summary>
    public sealed class ProxyConfig
    {
        public const string ModeSystem = "system";
        public const string ModeDirect = "direct";
        public const string ModeCustom = "custom";
        public const string SchemeHttp = "http";
        public const string SchemeSocks5 = "socks5";
        public const string DefaultHost = "192.168.5.43";
        public const int DefaultPort = 8899;

        public string Mode { get; set; } = ModeCustom;
        public string Scheme { get; set; } = SchemeHttp;
        public string Host { get; set; } = "";
        public int Port { get; set; }
        public string Username { get; set; } = "";
        public string Password { get; set; } = "";

        public bool IsCustom => Mode == ModeCustom;

        /// <summary>合法时返回 null，否则返回给用户看的原因。</summary>
        public string Validate()
        {
            if (Mode != ModeSystem && Mode != ModeDirect && Mode != ModeCustom) return "未知的代理模式";
            if (Mode != ModeCustom) return null;
            if (Scheme != SchemeHttp && Scheme != SchemeSocks5) return "未知的代理类型";
            if (string.IsNullOrWhiteSpace(Host)) return "代理地址不能为空";
            if (Port <= 0 || Port >= 65536) return "代理端口必须在 1-65535 之间";
            return null;
        }

        public string Describe()
        {
            if (Mode == ModeSystem) return "跟随系统代理";
            if (Mode == ModeDirect) return "直连（不使用代理）";
            string host = string.IsNullOrWhiteSpace(Host) ? "未填写地址" : Host.Trim();
            if (IsCustom && Port > 0) host = host + ":" + Port;
            string schemeLabel = Scheme == SchemeSocks5 ? "SOCKS5" : "HTTP";
            return $"{schemeLabel} 代理 {host}";
        }
    }
}
