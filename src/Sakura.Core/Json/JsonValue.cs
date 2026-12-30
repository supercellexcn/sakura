using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace Sakura.Core.Json
{
    /// <summary>轻量 JSON 值模型。.NET Framework 4.8 没有 System.Text.Json，项目不引第三方包。</summary>
    public sealed class JsonValue
    {
        public enum ValueKind
        {
            Null,
            Boolean,
            Number,
            String,
            Array,
            Object
        }

        public static readonly JsonValue Null = new JsonValue(ValueKind.Null, null);
        public static readonly JsonValue True = new JsonValue(ValueKind.Boolean, true);
        public static readonly JsonValue False = new JsonValue(ValueKind.Boolean, false);

        public ValueKind Kind { get; }

        private readonly object _value;

        private JsonValue(ValueKind kind, object value)
        {
            Kind = kind;
            _value = value;
        }

        public static JsonValue From(bool value) => value ? True : False;
        public static JsonValue From(string value) => value == null ? Null : new JsonValue(ValueKind.String, value);
        public static JsonValue From(int value) => new JsonValue(ValueKind.Number, (double)value);
        public static JsonValue From(long value) => new JsonValue(ValueKind.Number, (double)value);
        public static JsonValue From(double value) => new JsonValue(ValueKind.Number, value);
        public static JsonValue From(JsonObject value) => value == null ? Null : new JsonValue(ValueKind.Object, value);
        public static JsonValue From(List<JsonValue> value) => value == null ? Null : new JsonValue(ValueKind.Array, value);

        public static implicit operator JsonValue(JsonObject value) => From(value);
        public static implicit operator JsonValue(List<JsonValue> value) => From(value);
        public static implicit operator JsonValue(bool value) => From(value);
        public static implicit operator JsonValue(string value) => From(value);
        public static implicit operator JsonValue(int value) => From(value);
        public static implicit operator JsonValue(long value) => From(value);
        public static implicit operator JsonValue(double value) => From(value);

        public bool IsNull => Kind == ValueKind.Null;
        public bool BooleanValue => (bool)_value;
        public double NumberValue => (double)_value;
        public string StringValue => (string)_value;
        public JsonObject ObjectValue => (JsonObject)_value;
        public List<JsonValue> ArrayValue => (List<JsonValue>)_value;

        public string AsString(string fallback = "")
        {
            if (Kind == ValueKind.String) return (string)_value;
            if (Kind == ValueKind.Number)
            {
                double d = (double)_value;
                if (Math.Floor(d) == d && d >= long.MinValue && d <= long.MaxValue)
                    return ((long)d).ToString(CultureInfo.InvariantCulture);
                return d.ToString("R", CultureInfo.InvariantCulture);
            }
            if (Kind == ValueKind.Boolean) return (bool)_value ? "true" : "false";
            return fallback;
        }

        public int AsInt(int fallback = 0)
        {
            if (Kind == ValueKind.Number)
            {
                double d = (double)_value;
                if (double.IsNaN(d) || double.IsInfinity(d)) return fallback;
                return (int)Math.Truncate(d);
            }
            if (Kind == ValueKind.Boolean) return (bool)_value ? 1 : 0;
            if (Kind == ValueKind.String && int.TryParse((string)_value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                return parsed;
            return fallback;
        }

        public long AsLong(long fallback = 0)
        {
            if (Kind == ValueKind.Number)
            {
                double d = (double)_value;
                if (double.IsNaN(d) || double.IsInfinity(d)) return fallback;
                return (long)Math.Truncate(d);
            }
            return fallback;
        }

        public double AsDouble(double fallback = 0)
        {
            if (Kind == ValueKind.Number) return (double)_value;
            if (Kind == ValueKind.String && double.TryParse((string)_value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
                return parsed;
            return fallback;
        }

        public bool AsBool(bool fallback = false)
        {
            if (Kind == ValueKind.Boolean) return (bool)_value;
            if (Kind == ValueKind.Number) return (double)_value != 0;
            if (Kind == ValueKind.String)
            {
                string text = ((string)_value).Trim().ToLowerInvariant();
                if (text == "true" || text == "1" || text == "yes" || text == "on") return true;
                if (text == "false" || text == "0" || text == "no" || text == "off" || text == "") return false;
            }
            return fallback;
        }
    }

    public sealed class JsonObject : IEnumerable<KeyValuePair<string, JsonValue>>
    {
        private readonly List<string> _order = new List<string>();
        private readonly Dictionary<string, JsonValue> _map = new Dictionary<string, JsonValue>(StringComparer.Ordinal);

        public int Count => _order.Count;

        public IEnumerable<string> Keys => _order;

        public JsonValue this[string key]
        {
            get => _map.TryGetValue(key, out JsonValue value) ? value : null;
            set => Set(key, value ?? JsonValue.Null);
        }

        public void Set(string key, JsonValue value)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (value == null) value = JsonValue.Null;
            if (!_map.ContainsKey(key)) _order.Add(key);
            _map[key] = value;
        }

        public bool ContainsKey(string key) => _map.ContainsKey(key);

        public bool TryGetValue(string key, out JsonValue value) => _map.TryGetValue(key, out value);

        public bool Remove(string key)
        {
            if (!_map.Remove(key)) return false;
            _order.Remove(key);
            return true;
        }

        public JsonObject GetObject(string key)
        {
            return _map.TryGetValue(key, out JsonValue value) && value.Kind == JsonValue.ValueKind.Object
                ? value.ObjectValue
                : null;
        }

        public List<JsonValue> GetArray(string key)
        {
            return _map.TryGetValue(key, out JsonValue value) && value.Kind == JsonValue.ValueKind.Array
                ? value.ArrayValue
                : null;
        }

        public string GetString(string key, string fallback = "")
        {
            return _map.TryGetValue(key, out JsonValue value) ? value.AsString(fallback) : fallback;
        }

        public int GetInt(string key, int fallback = 0)
        {
            return _map.TryGetValue(key, out JsonValue value) ? value.AsInt(fallback) : fallback;
        }

        public long GetLong(string key, long fallback = 0)
        {
            return _map.TryGetValue(key, out JsonValue value) ? value.AsLong(fallback) : fallback;
        }

        public double GetDouble(string key, double fallback = 0)
        {
            return _map.TryGetValue(key, out JsonValue value) ? value.AsDouble(fallback) : fallback;
        }

        public bool GetBool(string key, bool fallback = false)
        {
            return _map.TryGetValue(key, out JsonValue value) ? value.AsBool(fallback) : fallback;
        }

        public IEnumerator<KeyValuePair<string, JsonValue>> GetEnumerator()
        {
            foreach (string key in _order)
                yield return new KeyValuePair<string, JsonValue>(key, _map[key]);
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
