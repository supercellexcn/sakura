"""应用级服务：日志、FFmpeg 路径等运行配置。"""

from __future__ import annotations

from .message_box import QMessageBox

import shutil
from datetime import datetime
from pathlib import Path
from threading import Lock
from typing import Iterable

from PySide6.QtCore import QObject, QSettings, QStandardPaths, Signal
from PySide6.QtWidgets import QWidget

from .core.proxy import (
    DEFAULT_HOST,
    DEFAULT_PORT,
    MODE_CUSTOM,
    SCHEME_HTTP,
    ProxyConfig,
)


class AppServices(QObject):
    """负责运行期配置（日志、FFmpeg）以及跨页面的日志写入。"""

    openSettingsRequested = Signal(str)

    def __init__(self, parent: QObject | None = None) -> None:
        super().__init__(parent)
        self._settings = QSettings()

        local_data = QStandardPaths.writableLocation(
            QStandardPaths.StandardLocation.AppLocalDataLocation
        )
        base = Path(local_data) if local_data else Path.home() / "sakura"
        self._default_log_directory = str(base / "logs")

        saved_log = str(self._settings.value("paths/log_directory", "") or "").strip()
        self._log_directory = saved_log or self._default_log_directory

        self._ffmpeg_path = str(
            self._settings.value("paths/ffmpeg", "") or ""
        ).strip()

        self._confirm_exit = bool(
            self._settings.value("behavior/confirm_exit", False, type=bool)
        )

        self._proxy = ProxyConfig(
            mode=str(
                self._settings.value("network/proxy_mode", MODE_CUSTOM) or MODE_CUSTOM
            ),
            scheme=str(
                self._settings.value("network/proxy_scheme", SCHEME_HTTP)
                or SCHEME_HTTP
            ),
            host=str(
                self._settings.value("network/proxy_host", DEFAULT_HOST)
                or DEFAULT_HOST
            ),
            port=int(
                self._settings.value("network/proxy_port", DEFAULT_PORT) or DEFAULT_PORT
            ),
            username=str(self._settings.value("network/proxy_username", "") or ""),
            password=str(self._settings.value("network/proxy_password", "") or ""),
        )

        self._log_lock = Lock()

    # ---------------- 日志 ----------------
    @property
    def default_log_directory(self) -> str:
        return self._default_log_directory

    @property
    def log_directory(self) -> str:
        return self._log_directory

    def set_log_directory(self, path: str) -> None:
        value = path.strip()
        self._log_directory = value or self._default_log_directory
        self._settings.setValue("paths/log_directory", value)

    def log_action(
        self,
        feature: str,
        action: str,
        items: Iterable[str] | str,
    ) -> bool:
        """向按天日志追加一条操作记录，失败时返回 False。"""
        if isinstance(items, str):
            items = [items]
        item_list = [str(item) for item in items]

        now = datetime.now()
        timestamp = now.strftime("%Y-%m-%d %H:%M:%S")
        path = Path(self._log_directory) / f"sakura_{now:%Y-%m-%d}.log"

        lines = [f"{timestamp} | {feature} | {action}"]
        lines.extend(f"    {item}" for item in item_list)

        try:
            with self._log_lock:
                path.parent.mkdir(parents=True, exist_ok=True)
                with path.open("a", encoding="utf-8") as handle:
                    handle.write("\n".join(lines) + "\n")
            return True
        except OSError:
            return False

    # ---------------- 退出行为 ----------------
    @property
    def confirm_exit(self) -> bool:
        return self._confirm_exit

    def set_confirm_exit(self, enabled: bool) -> None:
        self._confirm_exit = bool(enabled)
        self._settings.setValue("behavior/confirm_exit", self._confirm_exit)

    # ---------------- 网络代理 ----------------
    @property
    def proxy_config(self) -> ProxyConfig:
        return self._proxy

    def set_proxy(self, config: ProxyConfig) -> None:
        self._proxy = config
        self._settings.setValue("network/proxy_mode", config.mode)
        self._settings.setValue("network/proxy_scheme", config.scheme)
        self._settings.setValue("network/proxy_host", config.host)
        self._settings.setValue("network/proxy_port", config.port)
        self._settings.setValue("network/proxy_username", config.username)
        self._settings.setValue("network/proxy_password", config.password)

    # ---------------- FFmpeg ----------------
    @property
    def ffmpeg_path(self) -> str:
        return self._ffmpeg_path

    def set_ffmpeg_path(self, path: str) -> None:
        self._ffmpeg_path = path.strip()
        self._settings.setValue("paths/ffmpeg", self._ffmpeg_path)

    def resolved_ffmpeg(self) -> str | None:
        configured = self._ffmpeg_path.strip()
        if configured:
            path = Path(configured)
            if path.is_file():
                return str(path)
            if path.is_dir():
                for name in ("ffmpeg.exe", "ffmpeg"):
                    candidate = path / name
                    if candidate.is_file():
                        return str(candidate)
        # 配置无效（或未配置）时仍回退到系统 PATH
        return shutil.which("ffmpeg")

    def ffmpeg_status_text(self) -> str:
        resolved = self.resolved_ffmpeg()
        if resolved:
            return f"当前使用：{resolved}"
        if self._ffmpeg_path.strip():
            return "配置的 FFmpeg 路径无效，且系统 PATH 中未找到。"
        return "系统 PATH 中未找到 FFmpeg。"

    def ensure_ffmpeg(self, parent: QWidget | None = None) -> bool:
        """检查 FFmpeg；缺失时弹出带“去配置”的提示框。"""
        if self.resolved_ffmpeg():
            return True

        box = QMessageBox(parent)
        box.setIcon(QMessageBox.Icon.Warning)
        box.setWindowTitle("未找到 FFmpeg")
        if self._ffmpeg_path.strip():
            box.setText("配置的 FFmpeg 路径无效，系统中也没有可用的 FFmpeg。")
        else:
            box.setText("操作系统中没有配置 FFmpeg 环境变量。")
        box.setInformativeText(
            "部分音声功能需要 FFmpeg。可以前往设置指定 ffmpeg.exe 路径，"
            "或将 FFmpeg 加入系统环境变量。"
        )
        configure_button = box.addButton(
            "去配置", QMessageBox.ButtonRole.AcceptRole
        )
        know_button = box.addButton("知道了", QMessageBox.ButtonRole.RejectRole)
        box.setDefaultButton(know_button)
        box.exec()

        if box.clickedButton() is configure_button:
            self.openSettingsRequested.emit("ffmpeg")
        return False
