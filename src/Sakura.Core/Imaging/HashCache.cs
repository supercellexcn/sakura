using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Sakura.Core.FileOps;
using Sakura.Core.Json;

namespace Sakura.Core.Imaging
{
    /// <summary>查重哈希缓存：path+大小+mtime 为键，JSON 文件原子写入、LRU 淘汰，兼容旧格式。</summary>
    public sealed class HashCache
    {
        private static readonly string[] RequiredFields = { "phash", "dhash", "whash", "colorhash", "width", "height", "filesize" };

        private readonly string _path;
        private readonly int _limit;
        private readonly List<string> _order = new List<string>();
        private readonly Dictionary<string, JsonObject> _entries = new Dictionary<string, JsonObject>(StringComparer.Ordinal);

        public HashCache(string path = "", int limit = DuplicateFileTools.DefaultCacheLimit)
        {
            _path = string.IsNullOrEmpty(path) ? "" : path;
            _limit = Math.Max(1, limit);
        }

        public string Path => _path;
        public int Count => _order.Count;
        public IList<string> Keys => _order.AsReadOnly();

        public static string MakeKey(string path, long size, double mtime)
        {
            return path + "_" + size + "_" + PythonFloatRepr(mtime);
        }

        /// <summary>接近 Python float repr：整数补 ".0"，其余取能往返的最短十进制。</summary>
        public static string PythonFloatRepr(double value)
        {
            if (double.IsNaN(value)) return "nan";
            if (double.IsPositiveInfinity(value)) return "inf";
            if (double.IsNegativeInfinity(value)) return "-inf";
            if (value == Math.Floor(value) && Math.Abs(value) < 1e16)
            {
                long whole = (long)value;
                return whole.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".0";
            }
            // .NET Framework 的 "R" 在部分数值上会输出 17 位非最短形式（如 1798623543.3773651），
            // 与 CPython repr 不一致；改为从 15 位起找能精确往返的最短表示。
            for (int precision = 15; precision <= 17; precision++)
            {
                string text = value.ToString("G" + precision, System.Globalization.CultureInfo.InvariantCulture);
                double parsed;
                if (double.TryParse(text, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out parsed) && parsed == value)
                    return text;
            }
            return value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        }

        public static bool IsValid(JsonValue entry)
        {
            if (entry == null || entry.Kind != JsonValue.ValueKind.Object) return false;
            JsonObject obj = entry.ObjectValue;
            foreach (string key in RequiredFields)
                if (!obj.ContainsKey(key)) return false;
            return true;
        }

        public void Load()
        {
            _order.Clear();
            _entries.Clear();
            if (_path.Length == 0 || !Fs.FileExists(_path)) return;
            JsonValue root;
            try
            {
                string text = Fs.ReadAllText(_path, Encoding.UTF8);
                root = JsonParser.Parse(text);
            }
            catch (Exception)
            {
                return;
            }
            if (root == null || root.Kind != JsonValue.ValueKind.Object) return;
            JsonObject rootObj = root.ObjectValue;
            JsonValue raw;
            if (rootObj.ContainsKey("version"))
            {
                if (rootObj.GetInt("version", 0) != DuplicateFileTools.CacheVersion) return;
                raw = rootObj.ContainsKey("entries") ? rootObj["entries"] : null;
            }
            else
            {
                raw = root;
            }
            if (raw == null || raw.Kind != JsonValue.ValueKind.Object) return;
            foreach (KeyValuePair<string, JsonValue> pair in raw.ObjectValue)
            {
                if (!IsValid(pair.Value)) continue;
                if (_entries.ContainsKey(pair.Key)) _order.Remove(pair.Key);
                _order.Add(pair.Key);
                _entries[pair.Key] = pair.Value.ObjectValue;
            }
        }

        public JsonObject Get(string key)
        {
            if (!_entries.TryGetValue(key, out JsonObject value)) return null;
            _order.Remove(key);
            _order.Add(key);
            return value;
        }

        public void Put(string key, JsonObject value)
        {
            if (value == null) return;
            if (_entries.ContainsKey(key)) _order.Remove(key);
            _order.Add(key);
            _entries[key] = value;
        }

        public bool Save()
        {
            if (_path.Length == 0) return false;
            int start = 0;
            if (_order.Count > _limit) start = _order.Count - _limit;
            var payload = new JsonObject();
            payload["version"] = DuplicateFileTools.CacheVersion;
            var entries = new JsonObject();
            for (int i = start; i < _order.Count; i++)
            {
                string key = _order[i];
                entries[key] = _entries[key];
            }
            payload["entries"] = entries;
            try
            {
                string text = JsonWriter.Serialize(payload, false);
                AtomicFile.WriteAllText(_path, text, new UTF8Encoding(false));
                if (start > 0)
                {
                    var trimmedOrder = new List<string>();
                    var trimmedMap = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
                    for (int i = start; i < _order.Count; i++)
                    {
                        string key = _order[i];
                        trimmedOrder.Add(key);
                        trimmedMap[key] = _entries[key];
                    }
                    _order.Clear(); _order.AddRange(trimmedOrder);
                    _entries.Clear();
                    foreach (KeyValuePair<string, JsonObject> pair in trimmedMap) _entries[pair.Key] = pair.Value;
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public bool Clear()
        {
            _order.Clear();
            _entries.Clear();
            if (_path.Length == 0) return true;
            try
            {
                if (Fs.FileExists(_path)) Fs.DeleteFile(_path);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
