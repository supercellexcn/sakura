"""网络代理配置：跟随系统 / 直连 / 自定义（HTTP 或 SOCKS5）。"""

from __future__ import annotations

from dataclasses import dataclass, replace
from urllib.parse import quote

MODE_SYSTEM = "system"
MODE_DIRECT = "direct"
MODE_CUSTOM = "custom"

SCHEME_HTTP = "http"
SCHEME_SOCKS5 = "socks5"

MODE_LABELS = {
    MODE_SYSTEM: "跟随系统",
    MODE_DIRECT: "直连",
    MODE_CUSTOM: "自定义",
}
SCHEME_LABELS = {
    SCHEME_HTTP: "HTTP",
    SCHEME_SOCKS5: "SOCKS5",
}

DEFAULT_HOST = "192.168.5.43"
DEFAULT_PORT = 8899


@dataclass(frozen=True)
class ProxyConfig:
    """一份代理设置；只有自定义模式才会用到地址与认证。"""

    mode: str = MODE_CUSTOM
    scheme: str = SCHEME_HTTP
    host: str = ""
    port: int = 0
    username: str = ""
    password: str = ""

    # ---------------- 校验 ----------------
    def validate(self) -> str | None:
        """合法时返回 None，否则返回给用户看的原因。"""
        if self.mode not in MODE_LABELS:
            return "未知的代理模式"
        if self.mode != MODE_CUSTOM:
            return None
        if self.scheme not in SCHEME_LABELS:
            return "未知的代理类型"
        if not self.host.strip():
            return "代理地址不能为空"
        if not (0 < self.port < 65536):
            return "代理端口必须在 1-65535 之间"
        return None

    # ---------------- 描述 ----------------
    @property
    def is_custom(self) -> bool:
        return self.mode == MODE_CUSTOM

    def proxy_url(self) -> str | None:
        """返回 `http://user:pass@host:port` 形式的代理地址。"""
        if not self.is_custom:
            return None
        auth = ""
        if self.username:
            auth = quote(self.username, safe="")
            if self.password:
                auth += ":" + quote(self.password, safe="")
            auth += "@"
        return f"{self.scheme}://{auth}{self.host.strip()}:{self.port}"

    def describe(self) -> str:
        if self.mode == MODE_SYSTEM:
            return "跟随系统代理"
        if self.mode == MODE_DIRECT:
            return "直连（不使用代理）"
        host = self.host.strip() or "未填写地址"
        if self.is_custom and self.port:
            host = f"{host}:{self.port}"
        return f"{SCHEME_LABELS.get(self.scheme, self.scheme)} 代理 {host}"

    # ---------------- 应用 ----------------
    def proxied(self) -> dict[str, str] | None:
        """requests 的 proxies 参数：None 表示交给 requests 自己决定。"""
        if self.mode == MODE_SYSTEM:
            return None
        if self.mode == MODE_DIRECT:
            return {}
        url = self.proxy_url()
        return {"http": url, "https": url}

    def with_host(self, host: str) -> "ProxyConfig":
        return replace(self, host=host)
