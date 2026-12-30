using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Sakura.Core.FileOps;

namespace Sakura.Core.Logging
{
    /// <summary>按天追加的日志写入器：sakura_YYYY-MM-DD.log，UTF-8（无 BOM）。</summary>
    public sealed class AppLogger
    {
        private readonly object _lock = new object();
        private string _directory;
        private bool _explicitlyConfigured;

        public AppLogger(string defaultDirectory, string configuredDirectory)
        {
            DefaultDirectory = string.IsNullOrWhiteSpace(defaultDirectory)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "sakura", "logs")
                : defaultDirectory;
            _directory = string.IsNullOrWhiteSpace(configuredDirectory) ? DefaultDirectory : configuredDirectory.Trim();
            _explicitlyConfigured = !string.IsNullOrWhiteSpace(configuredDirectory);
        }

        public string DefaultDirectory { get; }
        public string Directory => _directory;
        public bool HasCustomDirectory => _explicitlyConfigured;

        public void SetDirectory(string path)
        {
            string value = (path ?? "").Trim();
            _explicitlyConfigured = value.Length > 0;
            _directory = _explicitlyConfigured ? value : DefaultDirectory;
        }

        /// <summary>向按天日志追加一条操作记录，失败时返回 false。</summary>
        public bool Log(string feature, string action, IEnumerable<string> items)
        {
            DateTime now = DateTime.Now;
            string timestamp = now.ToString("yyyy-MM-dd HH:mm:ss");
            string file = Path.Combine(_directory, "sakura_" + now.ToString("yyyy-MM-dd") + ".log");
            var sb = new StringBuilder();
            sb.Append(timestamp).Append(" | ").Append(feature).Append(" | ").Append(action);
            if (items != null)
            {
                foreach (string item in items)
                    sb.Append('\n').Append("    ").Append(item ?? "");
            }
            sb.Append('\n');
            try
            {
                lock (_lock)
                {
                    Fs.CreateDirectory(_directory);
                    Fs.AppendAllText(file, sb.ToString(), new UTF8Encoding(false));
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public bool Log(string feature, string action, string item)
        {
            return Log(feature, action, new[] { item ?? "" });
        }
    }
}
