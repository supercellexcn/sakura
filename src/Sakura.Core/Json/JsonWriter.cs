using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Sakura.Core.Json
{
    /// <summary>JSON 序列化：紧凑或缩进，非 ASCII 原样输出，数字用不变区域格式。</summary>
    public static class JsonWriter
    {
        public static string Serialize(JsonValue value, bool pretty = false)
        {
            var sb = new StringBuilder(256);
            WriteValue(sb, value ?? JsonValue.Null, pretty, 0);
            return sb.ToString();
        }

        public static void WriteFile(string path, JsonValue value, bool pretty = false)
        {
            string text = Serialize(value, pretty);
            AtomicFile.WriteAllText(path, text, new UTF8Encoding(false));
        }

        private static void WriteValue(StringBuilder sb, JsonValue value, bool pretty, int depth)
        {
            switch (value.Kind)
            {
                case JsonValue.ValueKind.Null:
                    sb.Append("null");
                    break;
                case JsonValue.ValueKind.Boolean:
                    sb.Append(value.BooleanValue ? "true" : "false");
                    break;
                case JsonValue.ValueKind.Number:
                    sb.Append(FormatNumber(value.NumberValue));
                    break;
                case JsonValue.ValueKind.String:
                    WriteString(sb, value.StringValue);
                    break;
                case JsonValue.ValueKind.Array:
                    WriteArray(sb, value.ArrayValue, pretty, depth);
                    break;
                case JsonValue.ValueKind.Object:
                    WriteObject(sb, value.ObjectValue, pretty, depth);
                    break;
            }
        }

        private static string FormatNumber(double number)
        {
            if (double.IsNaN(number) || double.IsInfinity(number)) return "null";
            if (number == 0) return "0";
            if (Math.Floor(number) == number && number >= -9007199254740992d && number <= 9007199254740992d)
                return ((long)number).ToString(CultureInfo.InvariantCulture);
            return number.ToString("R", CultureInfo.InvariantCulture);
        }

        private static void WriteArray(StringBuilder sb, List<JsonValue> list, bool pretty, int depth)
        {
            if (list.Count == 0)
            {
                sb.Append("[]");
                return;
            }
            sb.Append('[');
            for (int i = 0; i < list.Count; i++)
            {
                if (i > 0) sb.Append(',');
                if (pretty) NewLine(sb, depth + 1);
                WriteValue(sb, list[i], pretty, depth + 1);
            }
            if (pretty) NewLine(sb, depth);
            sb.Append(']');
        }

        private static void WriteObject(StringBuilder sb, JsonObject obj, bool pretty, int depth)
        {
            if (obj.Count == 0)
            {
                sb.Append("{}");
                return;
            }
            sb.Append('{');
            bool first = true;
            foreach (KeyValuePair<string, JsonValue> pair in obj)
            {
                if (!first) sb.Append(',');
                first = false;
                if (pretty) NewLine(sb, depth + 1);
                WriteString(sb, pair.Key);
                sb.Append(pretty ? ": " : ":");
                WriteValue(sb, pair.Value, pretty, depth + 1);
            }
            if (pretty) NewLine(sb, depth);
            sb.Append('}');
        }

        private static void NewLine(StringBuilder sb, int depth)
        {
            sb.Append('\n');
            sb.Append(' ', depth * 2);
        }

        public static void WriteString(StringBuilder sb, string text)
        {
            sb.Append('"');
            foreach (char c in text ?? string.Empty)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
