using System;
using System.IO;
using System.Text;
using Sakura.Core.FileOps;
using Sakura.Core.Json;
using Sakura.Core.Themes;

namespace Sakura.Core.Configuration
{
    /// <summary>
    /// 纯 JSON 配置中心：键沿用旧版 QSettings 的斜杠路径（appearance/theme → appearance.theme），
    /// 写入原子替换；解析失败时把坏文件改名备份并回退默认值。
    /// </summary>
    public sealed class ConfigStore
    {
        public const int CurrentSchemaVersion = 1;

        public string FilePath { get; }
        public bool AutoSave { get; set; } = true;
        public bool RecoveredFromCorruptFile { get; private set; }
        public string RecoveredBackupPath { get; private set; }
        public string LoadError { get; private set; }

        private JsonObject _root;

        public ConfigStore(string filePath = null)
        {
            FilePath = string.IsNullOrWhiteSpace(filePath) ? AppPaths.ConfigFile : filePath;
            _root = CreateDefaults();
            Load();
        }

        public JsonObject Root => _root;

        public static JsonObject CreateDefaults()
        {
            var root = new JsonObject();
            root["schemaVersion"] = CurrentSchemaVersion;

            var appearance = new JsonObject();
            appearance["theme"] = ThemeCatalog.DefaultKey;
            appearance["accent"] = "";
            appearance["background"] = "";
            appearance["blur_radius"] = 24;
            appearance["content_opacity"] = 80;
            appearance["control_opacity"] = 90;
            appearance["control_linked"] = true;
            appearance["follow_system"] = false;
            appearance["platform_effects"] = true;
            root["appearance"] = appearance;

            var paths = new JsonObject();
            paths["log_directory"] = "";
            paths["ffmpeg"] = "";
            root["paths"] = paths;

            var behavior = new JsonObject();
            behavior["confirm_exit"] = false;
            root["behavior"] = behavior;

            var network = new JsonObject();
            network["proxy_mode"] = "custom";
            network["proxy_scheme"] = "http";
            network["proxy_host"] = "192.168.5.43";
            network["proxy_port"] = 8899;
            network["proxy_username"] = "";
            network["proxy_password"] = "";
            root["network"] = network;

            return root;
        }

        public void Load()
        {
            RecoveredFromCorruptFile = false;
            RecoveredBackupPath = null;
            LoadError = null;
            _root = CreateDefaults();
            if (!Fs.FileExists(FilePath)) return;
            try
            {
                string text = Fs.ReadAllText(FilePath, Encoding.UTF8);
                JsonValue parsed = JsonParser.Parse(text);
                if (parsed.Kind != JsonValue.ValueKind.Object)
                    throw new FormatException("配置文件顶层必须是对象");
                // 以默认值为底合并，缺失的新键自动补默认值，未知键原样保留（向前兼容）。
                MergeDefaults(_root, parsed.ObjectValue);
            }
            catch (Exception ex)
            {
                LoadError = ex.Message;
                RecoveredFromCorruptFile = true;
                try
                {
                    string backup = FilePath + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                    Fs.CopyFile(FilePath, backup, true);
                    RecoveredBackupPath = backup;
                }
                catch
                {
                    RecoveredBackupPath = null;
                }
                _root = CreateDefaults();
            }
        }

        private static void MergeDefaults(JsonObject target, JsonObject incoming)
        {
            foreach (var pair in incoming)
            {
                JsonValue existing = target[pair.Key];
                if (existing != null && existing.Kind == JsonValue.ValueKind.Object &&
                    pair.Value.Kind == JsonValue.ValueKind.Object)
                {
                    MergeDefaults(existing.ObjectValue, pair.Value.ObjectValue);
                }
                else
                {
                    target.Set(pair.Key, pair.Value);
                }
            }
        }

        public bool Save()
        {
            try
            {
                _root["schemaVersion"] = CurrentSchemaVersion;
                JsonWriter.WriteFile(FilePath, _root, pretty: true);
                return true;
            }
            catch
            {
                return false;
            }
        }

        // ---------------- 点路径访问 ----------------
        private static string[] Split(string key)
        {
            return (key ?? "").Split(new[] { '/', '.' }, StringSplitOptions.RemoveEmptyEntries);
        }

        private JsonValue Find(string key)
        {
            string[] parts = Split(key);
            JsonObject current = _root;
            for (int i = 0; i < parts.Length; i++)
            {
                JsonValue value = current[parts[i]];
                if (value == null) return null;
                if (i == parts.Length - 1) return value;
                if (value.Kind != JsonValue.ValueKind.Object) return null;
                current = value.ObjectValue;
            }
            return null;
        }

        public bool Has(string key) => Find(key) != null;

        public JsonValue Get(string key)
        {
            return Find(key);
        }

        public string GetString(string key, string fallback = "")
        {
            JsonValue value = Find(key);
            return value == null || value.IsNull ? fallback : value.AsString(fallback);
        }

        public int GetInt(string key, int fallback = 0)
        {
            JsonValue value = Find(key);
            return value == null || value.IsNull ? fallback : value.AsInt(fallback);
        }

        public double GetDouble(string key, double fallback = 0)
        {
            JsonValue value = Find(key);
            return value == null || value.IsNull ? fallback : value.AsDouble(fallback);
        }

        public bool GetBool(string key, bool fallback = false)
        {
            JsonValue value = Find(key);
            return value == null || value.IsNull ? fallback : value.AsBool(fallback);
        }

        public void Set(string key, JsonValue value, bool save = true)
        {
            string[] parts = Split(key);
            if (parts.Length == 0) return;
            JsonObject current = _root;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                JsonValue next = current[parts[i]];
                if (next == null || next.Kind != JsonValue.ValueKind.Object)
                {
                    var created = new JsonObject();
                    current[parts[i]] = created;
                    current = created;
                }
                else
                {
                    current = next.ObjectValue;
                }
            }
            current[parts[parts.Length - 1]] = value ?? JsonValue.Null;
            if (AutoSave) Save();
        }

        public void Remove(string key, bool save = true)
        {
            string[] parts = Split(key);
            if (parts.Length == 0) return;
            JsonObject current = _root;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                JsonValue next = current[parts[i]];
                if (next == null || next.Kind != JsonValue.ValueKind.Object) return;
                current = next.ObjectValue;
            }
            if (current.Remove(parts[parts.Length - 1]) && save && AutoSave) Save();
        }
    }
}
