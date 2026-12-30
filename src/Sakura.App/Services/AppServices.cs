using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sakura.App.Dialogs;
using Sakura.Core.Configuration;
using Sakura.Core.FileOps;
using Sakura.Core.Logging;
using Sakura.Core.Networking;
using Sakura.Platform;
using System.Windows;

namespace Sakura.App.Services
{
    /// <summary>应用级服务：运行期配置（日志、FFmpeg、退出确认、代理）与跨页面日志写入。</summary>
    public sealed class AppServices
    {
        public ConfigStore Config { get; }
        public AppLogger Logger { get; }

        private string _ffmpegPath;
        private bool _confirmExit;
        private ProxyConfig _proxy;

        public event Action<string> OpenSettingsRequested;

        public AppServices(ConfigStore config)
        {
            Config = config ?? throw new ArgumentNullException(nameof(config));
            Logger = new AppLogger(AppPaths.DefaultLogDirectory, config.GetString("paths/log_directory", ""));
            _ffmpegPath = config.GetString("paths/ffmpeg", "").Trim();
            _confirmExit = config.GetBool("behavior/confirm_exit", false);
            _proxy = new ProxyConfig
            {
                Mode = config.GetString("network/proxy_mode", ProxyConfig.ModeCustom),
                Scheme = config.GetString("network/proxy_scheme", ProxyConfig.SchemeHttp),
                Host = config.GetString("network/proxy_host", ProxyConfig.DefaultHost),
                Port = config.GetInt("network/proxy_port", ProxyConfig.DefaultPort),
                Username = config.GetString("network/proxy_username", ""),
                Password = SecretProtector.Unprotect(config.GetString("network/proxy_password", ""))
            };
        }

        // ---------------- 日志 ----------------
        public string DefaultLogDirectory => Logger.DefaultDirectory;
        public string LogDirectory => Logger.Directory;

        public void SetLogDirectory(string path)
        {
            string value = (path ?? "").Trim();
            Logger.SetDirectory(value);
            Config.Set("paths/log_directory", value);
        }

        public bool LogAction(string feature, string action, IEnumerable<string> items) => Logger.Log(feature, action, items);
        public bool LogAction(string feature, string action, string item) => Logger.Log(feature, action, item);
        public bool LogAction(string feature, string action) => Logger.Log(feature, action, new string[0]);

        // ---------------- 退出行为 ----------------
        public bool ConfirmExit => _confirmExit;

        public void SetConfirmExit(bool enabled)
        {
            _confirmExit = enabled;
            Config.Set("behavior/confirm_exit", enabled);
        }

        // ---------------- 代理 ----------------
        public ProxyConfig ProxyConfig => _proxy;

        public void SetProxy(ProxyConfig config)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            _proxy = config;
            Config.Set("network/proxy_mode", config.Mode, save: false);
            Config.Set("network/proxy_scheme", config.Scheme, save: false);
            Config.Set("network/proxy_host", config.Host, save: false);
            Config.Set("network/proxy_port", config.Port, save: false);
            Config.Set("network/proxy_username", config.Username, save: false);
            Config.Set("network/proxy_password", SecretProtector.Protect(config.Password ?? ""), save: true);
        }

        // ---------------- FFmpeg ----------------
        public string FfmpegPath => _ffmpegPath;

        public void SetFfmpegPath(string path)
        {
            _ffmpegPath = (path ?? "").Trim();
            Config.Set("paths/ffmpeg", _ffmpegPath);
        }

        public string ResolvedFfmpeg()
        {
            string configured = _ffmpegPath.Trim();
            if (configured.Length > 0)
            {
                if (Fs.FileExists(configured)) return configured;
                if (Fs.DirectoryExists(configured))
                {
                    string exe = Path.Combine(configured, "ffmpeg.exe");
                    if (Fs.FileExists(exe)) return exe;
                    string bare = Path.Combine(configured, "ffmpeg");
                    if (Fs.FileExists(bare)) return bare;
                }
            }
            // 配置无效（或未配置）时回退到系统 PATH。
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string dir in pathEnv.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim().Trim('"'), "ffmpeg.exe");
                    if (Fs.FileExists(candidate)) return candidate;
                }
                catch
                {
                    // 忽略 PATH 中的非法路径片段
                }
            }
            return null;
        }

        public string FfmpegStatusText()
        {
            string resolved = ResolvedFfmpeg();
            if (!string.IsNullOrEmpty(resolved)) return "当前使用：" + resolved;
            if (_ffmpegPath.Trim().Length > 0) return "配置的 FFmpeg 路径无效，且系统 PATH 中未找到。";
            return "系统 PATH 中未找到 FFmpeg。";
        }

        public bool EnsureFfmpeg(Window owner, Action<string> openSettings = null)
        {
            if (ResolvedFfmpeg() != null) return true;
            string text = _ffmpegPath.Trim().Length > 0
                ? "配置的 FFmpeg 路径无效，系统中也没有可用的 FFmpeg。"
                : "操作系统中没有配置 FFmpeg 环境变量。";
            string chosen = MessageDialog.Show(owner, new MessageDialogOptions
            {
                Kind = MessageKind.Warning,
                Title = "未找到 FFmpeg",
                Text = text,
                InformativeText = "部分音声功能需要 FFmpeg。可以前往设置指定 ffmpeg.exe 路径，或将 FFmpeg 加入系统环境变量。",
                Buttons = new[]
                {
                    new MessageButton("知道了", "know", MessageButtonRole.Reject),
                    new MessageButton("去配置", "configure", MessageButtonRole.Accept)
                },
                DefaultButtonKey = "know"
            });
            if (chosen == "configure")
            {
                if (openSettings != null) openSettings("ffmpeg");
                else OpenSettingsRequested?.Invoke("ffmpeg");
            }
            return false;
        }
    }
}
