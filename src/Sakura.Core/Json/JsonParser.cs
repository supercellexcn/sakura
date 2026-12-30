using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Sakura.Core.Json
{
    /// <summary>递归下降 JSON 解析器，严格模式、支持注释之外的完整 JSON 语法。</summary>
    public sealed class JsonParser
    {
        private readonly string _text;
        private int _pos;

        private JsonParser(string text)
        {
            _text = text ?? throw new ArgumentNullException(nameof(text));
            _pos = 0;
        }

        public static JsonValue Parse(string text)
        {
            var parser = new JsonParser(text);
            parser.SkipWhitespace();
            JsonValue value = parser.ParseValue();
            parser.SkipWhitespace();
            if (parser._pos != parser._text.Length)
                throw parser.Error("JSON 末尾存在多余内容");
            return value;
        }

        public static bool TryParse(string text, out JsonValue value)
        {
            try
            {
                value = Parse(text);
                return true;
            }
            catch (Exception)
            {
                value = null;
                return false;
            }
        }

        private FormatException Error(string message)
        {
            return new FormatException($"{message}（位置 {_pos}）");
        }

        private void SkipWhitespace()
        {
            while (_pos < _text.Length)
            {
                char c = _text[_pos];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n') _pos++;
                else break;
            }
        }

        private JsonValue ParseValue()
        {
            if (_pos >= _text.Length) throw Error("JSON 意外结束");
            char c = _text[_pos];
            switch (c)
            {
                case '{': return ParseObject();
                case '[': return ParseArray();
                case '"': return JsonValue.From(ParseString());
                case 't': Expect("true"); return JsonValue.True;
                case 'f': Expect("false"); return JsonValue.False;
                case 'n': Expect("null"); return JsonValue.Null;
                default:
                    if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber();
                    throw Error($"无法识别的字符 '{c}'");
            }
        }

        private void Expect(string literal)
        {
            if (_pos + literal.Length > _text.Length ||
                string.CompareOrdinal(_text, _pos, literal, 0, literal.Length) != 0)
                throw Error($"应为 {literal}");
            _pos += literal.Length;
        }

        private JsonValue ParseObject()
        {
            var obj = new JsonObject();
            _pos++; // {
            SkipWhitespace();
            if (_pos < _text.Length && _text[_pos] == '}')
            {
                _pos++;
                return JsonValue.From(obj);
            }
            while (true)
            {
                SkipWhitespace();
                if (_pos >= _text.Length || _text[_pos] != '"') throw Error("对象的键必须是字符串");
                string key = ParseString();
                SkipWhitespace();
                if (_pos >= _text.Length || _text[_pos] != ':') throw Error("键后缺少 ':'");
                _pos++;
                SkipWhitespace();
                JsonValue value = ParseValue();
                obj.Set(key, value);
                SkipWhitespace();
                if (_pos >= _text.Length) throw Error("对象未闭合");
                char next = _text[_pos++];
                if (next == '}') break;
                if (next != ',') throw Error("对象成员之间缺少 ','");
            }
            return JsonValue.From(obj);
        }

        private JsonValue ParseArray()
        {
            var list = new List<JsonValue>();
            _pos++; // [
            SkipWhitespace();
            if (_pos < _text.Length && _text[_pos] == ']')
            {
                _pos++;
                return JsonValue.From(list);
            }
            while (true)
            {
                SkipWhitespace();
                list.Add(ParseValue());
                SkipWhitespace();
                if (_pos >= _text.Length) throw Error("数组未闭合");
                char next = _text[_pos++];
                if (next == ']') break;
                if (next != ',') throw Error("数组元素之间缺少 ','");
            }
            return JsonValue.From(list);
        }

        private string ParseString()
        {
            _pos++; // opening quote
            var sb = new StringBuilder();
            while (true)
            {
                if (_pos >= _text.Length) throw Error("字符串未闭合");
                char c = _text[_pos++];
                if (c == '"') break;
                if (c != '\\')
                {
                    if (c < 0x20) throw Error("字符串中存在未转义的控制字符");
                    sb.Append(c);
                    continue;
                }
                if (_pos >= _text.Length) throw Error("转义序列不完整");
                char esc = _text[_pos++];
                switch (esc)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (_pos + 4 > _text.Length) throw Error("\\u 转义不完整");
                        string hex = _text.Substring(_pos, 4);
                        if (!ushort.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort code))
                            throw Error("\\u 转义不是合法的十六进制");
                        _pos += 4;
                        sb.Append((char)code);
                        break;
                    default:
                        throw Error($"未知转义 '\\{esc}'");
                }
            }
            return sb.ToString();
        }

        private JsonValue ParseNumber()
        {
            int start = _pos;
            if (_text[_pos] == '-') _pos++;
            if (_pos >= _text.Length) throw Error("数字不完整");
            if (_text[_pos] == '0')
            {
                _pos++;
            }
            else if (_text[_pos] >= '1' && _text[_pos] <= '9')
            {
                while (_pos < _text.Length && char.IsDigit(_text[_pos])) _pos++;
            }
            else
            {
                throw Error("数字格式错误");
            }
            if (_pos < _text.Length && _text[_pos] == '.')
            {
                _pos++;
                if (_pos >= _text.Length || !char.IsDigit(_text[_pos])) throw Error("小数点后缺少数字");
                while (_pos < _text.Length && char.IsDigit(_text[_pos])) _pos++;
            }
            if (_pos < _text.Length && (_text[_pos] == 'e' || _text[_pos] == 'E'))
            {
                _pos++;
                if (_pos < _text.Length && (_text[_pos] == '+' || _text[_pos] == '-')) _pos++;
                if (_pos >= _text.Length || !char.IsDigit(_text[_pos])) throw Error("指数缺少数字");
                while (_pos < _text.Length && char.IsDigit(_text[_pos])) _pos++;
            }
            string raw = _text.Substring(start, _pos - start);
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
                double.IsNaN(value) || double.IsInfinity(value))
                throw Error("数字超出范围");
            return JsonValue.From(value == 0 ? 0 : value);
        }
    }
}
