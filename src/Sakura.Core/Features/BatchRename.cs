using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Sakura.Core.FileOps;
using Sakura.Core.Json;
using Sakura.Core.Text;

namespace Sakura.Core.Features
{
    public sealed class RuleError : Exception
    {
        public RuleError(string message) : base(message) { }
    }

    public sealed class FieldSpec
    {
        public string Key { get; set; }
        public string Label { get; set; }
        public string Type { get; set; } = "text"; // text | combo | spin | check
        public object Default { get; set; } = "";
        public string[][] Options { get; set; } = new string[0][];
        public int Min { get; set; } = 0;
        public int Max { get; set; } = 9999;
        public string Placeholder { get; set; } = "";
        public string Tooltip { get; set; } = "";
    }

    public sealed class RuleSpec
    {
        public string Kind { get; set; }
        public string Label { get; set; }
        public string Description { get; set; }
        public FieldSpec[] Fields { get; set; } = new FieldSpec[0];
    }

    public sealed class Rule
    {
        public string Kind { get; set; }
        public bool Enabled { get; set; } = true;
        public Dictionary<string, object> Params { get; set; } = new Dictionary<string, object>(StringComparer.Ordinal);

        public string GetString(string key)
        {
            return Get(key)?.ToString() ?? "";
        }

        public int GetInt(string key, int fallback = 0)
        {
            object value = Get(key);
            if (value == null) return fallback;
            if (value is bool b) return b ? 1 : 0;
            try { return Convert.ToInt32(value, CultureInfo.InvariantCulture); } catch { return fallback; }
        }

        public bool GetBool(string key, bool fallback = false)
        {
            object value = Get(key);
            if (value == null) return fallback;
            if (value is bool b) return b;
            if (value is string s) return s == "true" || s == "1" || s == "True";
            try { return Convert.ToDouble(value, CultureInfo.InvariantCulture) != 0; } catch { return fallback; }
        }

        private object Get(string key)
        {
            if (Params.TryGetValue(key, out object value) && value != null) return value;
            foreach (FieldSpec field in BatchRename.RuleSpecOf(Kind).Fields)
                if (field.Key == key) return field.Default;
            return null;
        }
    }

    public sealed class RenameOptions
    {
        public bool Recursive { get; set; }
        public bool IncludeDirs { get; set; }
        public string IncludeExt { get; set; } = "";
        public string ExcludeExt { get; set; } = "";
        public string NameRegex { get; set; } = "";
        public string SortBy { get; set; } = "name";
        public bool Descending { get; set; }
        public string ConflictPolicy { get; set; } = "skip";
        public int NumberStart { get; set; } = 1;
        public int NumberStep { get; set; } = 1;
        public int NumberWidth { get; set; } = 0;
        public string NumberStyle { get; set; } = "number";
        public string NumberCase { get; set; } = "lower";
        public bool GroupNumbering { get; set; }
        public string ListFile { get; set; } = "";
        public string ListDelimiter { get; set; } = "line";
        public bool ListHeader { get; set; }
    }

    public sealed class RenameItem
    {
        public string Source { get; set; }
        public string OriginalName { get; set; }
        public string TargetName { get; set; }
        public string Status { get; set; } = BatchRename.StatusOk;
        public string Reason { get; set; } = "";
        public bool Selected { get; set; } = true;
        public bool Locked { get; set; }
        public bool IsDir { get; set; }
        public int Index { get; set; }
        public int GroupIndex { get; set; }
        public long SignatureSize { get; set; }
        public long SignatureTicks { get; set; }

        public bool IsError => Status.StartsWith("无效", StringComparison.Ordinal) || Status.StartsWith("冲突", StringComparison.Ordinal) || Status.StartsWith("失败", StringComparison.Ordinal);
        public bool Active => Selected && Status == BatchRename.StatusOk && TargetName != OriginalName;
        public string TargetPath => Path.Combine(Path.GetDirectoryName(Source) ?? "", TargetName);
    }

    public sealed class ApplyResult
    {
        public List<RenameItem> Applied { get; set; } = new List<RenameItem>();
        public List<string> Errors { get; set; } = new List<string>();
        public bool Cancelled { get; set; }
        public bool Ok => Errors.Count == 0 && !Cancelled;
    }

    internal sealed class NameContext
    {
        public string Source, Root, OriginalStem, OriginalExt;
        public string Stem, Ext;
        public int Index, GroupIndex, Total, GroupTotal;
        public long Size;
        public DateTime Mtime, Ctime;
        public bool HasStat;
        public string[] RelativeParts;
        public List<List<string>> ListValues;
        public int NumberValue, GroupNumberValue, AutoWidth, GroupAutoWidth;
        public string OverrideFull;
    }

    /// <summary>批量重命名核心（对应旧版 core/batch_rename.py）。</summary>
    public static class BatchRename
    {
        public const string StatusOk = "可重命名";
        public const string StatusSame = "无变化";
        public const string StatusSkip = "跳过";
        public const string StatusDone = "已完成";
        private const int MaxNameLength = 240;
        private const string TempPrefix = ".__sakura_tmp_";
        private const long HashSizeLimit = 64L * 1024 * 1024;

        public static readonly string[][] SortChoices = Choices(("文件名称", "name"), ("名称（自然排序）", "natural"), ("修改时间", "mtime"), ("创建时间", "ctime"), ("文件大小", "size"), ("扩展名", "ext"));
        public static readonly string[][] ConflictChoices = Choices(("跳过冲突项", "skip"), ("自动追加序号", "suffix"), ("覆盖已存在文件（危险）", "overwrite"));
        public static readonly string[][] ScopeChoices = Choices(("文件名主体", "stem"), ("扩展名", "ext"), ("完整文件名", "full"));
        public static readonly string[][] PositionChoices = Choices(("开头", "head"), ("结尾", "tail"), ("指定位置", "at"));
        public static readonly string[][] StyleChoices = Choices(("数字", "number"), ("字母", "letter"), ("罗马数字", "roman"));
        public static readonly string[][] CaseChoices = Choices(("小写", "lower"), ("大写", "upper"));

        private static string[][] Choices(params (string label, string value)[] items)
        {
            return items.Select(i => new[] { i.label, i.value }).ToArray();
        }

        private static FieldSpec Text(string key, string label, string def = "", string placeholder = "", string tooltip = "")
            => new FieldSpec { Key = key, Label = label, Type = "text", Default = def, Placeholder = placeholder, Tooltip = tooltip };
        private static FieldSpec Combo(string key, string label, string[][] options, string def)
            => new FieldSpec { Key = key, Label = label, Type = "combo", Default = def, Options = options };
        private static FieldSpec Spin(string key, string label, int def = 0, int min = 0, int max = 9999, string tooltip = "")
            => new FieldSpec { Key = key, Label = label, Type = "spin", Default = def, Min = min, Max = max, Tooltip = tooltip };
        private static FieldSpec Check(string key, string label, bool def = false, string tooltip = "")
            => new FieldSpec { Key = key, Label = label, Type = "check", Default = def, Min = 0, Max = 1, Tooltip = tooltip };

        private static readonly FieldSpec[] NumberFields =
        {
            Combo("position", "序号位置", PositionChoices, "head"),
            Spin("at", "插入位置", 0, 0, 9999),
            Spin("start", "起始序号", 1, 0, 999999),
            Spin("step", "步长", 1, 1, 99999),
            Spin("width", "补零位数", 0, 0, 12, "0 = 按文件数量自动决定位数"),
            Combo("style", "序号样式", StyleChoices, "number"),
            Combo("case", "字母大小写", CaseChoices, "lower"),
            Text("connector", "连接符", "_", "例如 _ 或 -，可留空"),
            Check("group", "按父目录重新编号", false, "递归处理时每个子文件夹从起始序号重新开始")
        };

        public static readonly RuleSpec[] RuleSpecs =
        {
            new RuleSpec { Kind = "replace", Label = "替换", Description = "把查找到的文本换成新文本，支持正则与捕获组", Fields = new[]
            {
                Text("find", "查找内容", "", "必填，支持正则"),
                Text("replace", "替换为", "", "可留空表示删除；正则模式支持 \\1 等捕获组"),
                Check("regex", "正则表达式"),
                Check("case_sensitive", "区分大小写"),
                Combo("scope", "作用范围", ScopeChoices, "stem"),
                Check("all_matches", "替换全部匹配", true)
            }},
            new RuleSpec { Kind = "insert", Label = "新增", Description = "在主体开头 / 结尾 / 指定位置插入内容，支持占位符", Fields = new[]
            {
                Text("text", "插入内容", "", "支持 {name} {num} {date} 等占位符"),
                Combo("position", "插入位置", PositionChoices, "head"),
                Spin("at", "字符位置", 0, 0, 9999),
                Text("connector", "连接符", "_", "可留空")
            }},
            new RuleSpec { Kind = "delete", Label = "删除", Description = "按字符数、位置、正则或字符集删除主体中的内容", Fields = new[]
            {
                Combo("mode", "删除方式", Choices(("前 N 个字符", "first"), ("后 N 个字符", "last"), ("指定范围", "range"), ("正则匹配", "regex"), ("指定字符集", "chars")), "first"),
                Spin("count", "字符数", 1, 0, 9999),
                Spin("start", "起始位置", 0, 0, 9999),
                Spin("length", "删除长度", 1, 0, 9999),
                Text("pattern", "正则 / 字符集", "", "regex 填表达式，chars 填要删除的字符"),
                Check("case_sensitive", "区分大小写")
            }},
            new RuleSpec { Kind = "number", Label = "编号", Description = "按排序结果分配序号，可分组重置", Fields = NumberFields },
            new RuleSpec { Kind = "case", Label = "大小写", Description = "转换主体或扩展名的大小写", Fields = new[]
            {
                Combo("mode", "转换方式", Choices(("主体全部大写", "upper"), ("主体全部小写", "lower"), ("主体词首大写", "title"), ("主体句首大写", "sentence"), ("扩展名小写", "ext_lower"), ("扩展名大写", "ext_upper")), "lower")
            }},
            new RuleSpec { Kind = "extension", Label = "扩展名", Description = "设置、转换或移除扩展名", Fields = new[]
            {
                Combo("mode", "操作", Choices(("设为指定值", "set"), ("转小写", "lower"), ("转大写", "upper"), ("移除", "remove")), "lower"),
                Text("value", "新扩展名", "", "例如 .flac，留空表示不设置")
            }},
            new RuleSpec { Kind = "template", Label = "模板", Description = "用占位符拼出完整文件名，最灵活的命名方式", Fields = new[]
            {
                Text("template", "命名模板", "{name}{ext}", "{name} {current} {ext} {num} {index} {group} {letter} {roman} {parent} {folder:1} {date:%Y%m%d} {mtime:%Y} {size} {size:MB} {line} {hash:md5:8} {uuid}", "含 {ext} 时渲染结果即完整文件名；否则自动保留当前扩展名")
            }},
            new RuleSpec { Kind = "clean", Label = "清理", Description = "去除首尾空白、合并空格、替换非法字符、全角转半角", Fields = new[]
            {
                Check("trim", "去除首尾空白", true),
                Check("collapse", "合并连续空格", true),
                Check("illegal", "非法字符替换为 _", true),
                Check("fullwidth", "全角转半角"),
                Text("strip_chars", "额外去除首尾字符", " -_.", "可留空")
            }},
            new RuleSpec { Kind = "hash", Label = "哈希", Description = "用文件名或内容的哈希值命名", Fields = new[]
            {
                Combo("algo", "算法", Choices(("MD5", "md5"), ("SHA-1", "sha1"), ("SHA-256", "sha256")), "md5"),
                Spin("length", "截取长度", 12, 1, 64),
                Combo("source", "哈希来源", Choices(("文件名", "name"), ("文件内容", "content")), "name"),
                Check("keep_name", "保留原名并追加", true)
            }},
            new RuleSpec { Kind = "list", Label = "列表映射", Description = "按顺序从外部列表 / CSV 取新名字（列表文件在上方范围区选择）", Fields = new[]
            {
                Spin("column", "取第几列", 1, 1, 99),
                Combo("fallback", "列表不足时", Choices(("跳过该文件", "skip"), ("保留原名", "keep")), "skip")
            }}
        };

        private static readonly Dictionary<string, RuleSpec> SpecByKind = RuleSpecs.ToDictionary(s => s.Kind, StringComparer.Ordinal);

        public static RuleSpec RuleSpecOf(string kind)
        {
            return kind != null && SpecByKind.TryGetValue(kind, out RuleSpec spec) ? spec : RuleSpecs[0];
        }

        public static Dictionary<string, object> DefaultParams(string kind)
        {
            var result = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (FieldSpec field in RuleSpecOf(kind).Fields) result[field.Key] = field.Default;
            return result;
        }

        public static Rule NewRule(string kind, Dictionary<string, object> overrides = null)
        {
            Dictionary<string, object> merged = DefaultParams(kind);
            if (overrides != null) foreach (var pair in overrides) merged[pair.Key] = pair.Value;
            return new Rule { Kind = kind, Enabled = true, Params = merged };
        }

        public static Rule NewRule(string kind, params object[] keyValues)
        {
            var overrides = new Dictionary<string, object>(StringComparer.Ordinal);
            for (int i = 0; i + 1 < keyValues.Length; i += 2) overrides[keyValues[i].ToString()] = keyValues[i + 1];
            return NewRule(kind, overrides);
        }

        public static Dictionary<string, List<Rule>> BuiltinPresets()
        {
            var presets = new Dictionary<string, List<Rule>>(StringComparer.Ordinal);
            presets["统一编号 + 保留原名"] = new List<Rule> { NewRule("clean"), NewRule("number", "position", "head", "connector", "_", "width", 0, "start", 1) };
            presets["清空重编号"] = new List<Rule> { NewRule("template", "template", "{num:3}{ext}") };
            presets["音声规范化"] = new List<Rule>
            {
                NewRule("clean", "fullwidth", true),
                NewRule("replace", "find", "\\s+", "replace", "_", "regex", true),
                NewRule("extension", "mode", "lower")
            };
            presets["扩展名小写"] = new List<Rule> { NewRule("extension", "mode", "lower") };
            presets["日期前缀"] = new List<Rule> { NewRule("insert", "text", "{date:%Y%m%d}", "position", "head", "connector", "_") };
            return presets;
        }

        // ---------------- 序列化 ----------------
        public static string RulesToJson(IEnumerable<Rule> rules)
        {
            var list = new List<JsonValue>();
            foreach (Rule rule in rules)
            {
                var entry = new JsonObject { ["kind"] = rule.Kind, ["enabled"] = rule.Enabled };
                var p = new JsonObject();
                foreach (var pair in rule.Params)
                {
                    if (pair.Value is bool b) p[pair.Key] = b;
                    else if (pair.Value is int i) p[pair.Key] = i;
                    else if (pair.Value is long l) p[pair.Key] = l;
                    else if (pair.Value is double d) p[pair.Key] = d;
                    else p[pair.Key] = pair.Value?.ToString() ?? "";
                }
                entry["params"] = p;
                list.Add(entry);
            }
            return JsonWriter.Serialize(list);
        }

        public static List<Rule> RulesFromJson(string text)
        {
            var result = new List<Rule>();
            JsonValue root;
            try { root = JsonParser.Parse(string.IsNullOrWhiteSpace(text) ? "[]" : text); }
            catch (Exception ex) { throw new RuleError("规则 JSON 无效：" + ex.Message); }
            if (root.Kind != JsonValue.ValueKind.Array) return result;
            foreach (JsonValue item in root.ArrayValue)
            {
                if (item.Kind != JsonValue.ValueKind.Object) continue;
                JsonObject entry = item.ObjectValue;
                string kind = entry.GetString("kind", "");
                if (!SpecByKind.ContainsKey(kind)) continue;
                Dictionary<string, object> defaults = DefaultParams(kind);
                var supplied = entry["params"]?.Kind == JsonValue.ValueKind.Object ? entry["params"].ObjectValue : null;
                if (supplied != null)
                {
                    foreach (var pair in supplied)
                    {
                        if (!defaults.ContainsKey(pair.Key)) continue;
                        JsonValue v = pair.Value;
                        if (v.Kind == JsonValue.ValueKind.Boolean) defaults[pair.Key] = v.BooleanValue;
                        else if (v.Kind == JsonValue.ValueKind.String) defaults[pair.Key] = v.StringValue;
                        else if (v.Kind == JsonValue.ValueKind.Number)
                        {
                            double d = v.NumberValue;
                            defaults[pair.Key] = Math.Floor(d) == d && d >= int.MinValue && d <= int.MaxValue ? (object)(int)d : d;
                        }
                    }
                }
                result.Add(new Rule { Kind = kind, Enabled = entry.GetBool("enabled", true), Params = defaults });
            }
            return result;
        }

        // ---------------- 基础辅助 ----------------
        private static string Letters(int number)
        {
            if (number < 1) return "";
            var sb = new StringBuilder();
            while (number > 0)
            {
                number--;
                sb.Insert(0, (char)('A' + number % 26));
                number /= 26;
            }
            return sb.ToString();
        }

        private static string Roman(int number)
        {
            if (number < 1 || number > 3999) return number.ToString(CultureInfo.InvariantCulture);
            int[] values = { 1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1 };
            string[] symbols = { "M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I" };
            var sb = new StringBuilder();
            for (int i = 0; i < values.Length; i++)
                while (number >= values[i]) { sb.Append(symbols[i]); number -= values[i]; }
            return sb.ToString();
        }

        private static string FormatLabel(int value, int width, string style, string letterCase)
        {
            string label;
            if (style == "letter") label = Letters(value);
            else if (style == "roman") label = Roman(value);
            else label = width > 0 ? value.ToString("D" + width, CultureInfo.InvariantCulture) : value.ToString(CultureInfo.InvariantCulture);
            if (letterCase == "lower" && style != "number") label = label.ToLowerInvariant();
            return label;
        }

        private static int AutoWidth(int start, int step, int count) => Math.Max(1, (start + Math.Max(0, count - 1) * step).ToString(CultureInfo.InvariantCulture).Length);

        private static void SplitName(string name, bool isDir, out string stem, out string ext)
        {
            if (isDir) { stem = name; ext = ""; return; }
            int dot = name.LastIndexOf('.');
            if (dot > 0) { stem = name.Substring(0, dot); ext = name.Substring(dot); }
            else { stem = name; ext = ""; }
        }

        private static HashSet<string> ExtSet(string values)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            foreach (string raw in Regex.Split((values ?? "").Trim(), @"[,;\s]+"))
            {
                string token = (raw ?? "").Trim().ToLowerInvariant();
                if (token.Length == 0) continue;
                result.Add(token.StartsWith(".", StringComparison.Ordinal) ? token : "." + token);
            }
            return result;
        }

        private static Regex Compile(string pattern, bool caseSensitive)
        {
            try
            {
                return new Regex(pattern, caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
            catch (Exception ex)
            {
                throw new RuleError("正则表达式无效：" + ex.Message);
            }
        }

        private static string Strftime(DateTime value, string fmt)
        {
            string format = string.IsNullOrEmpty(fmt) ? "%Y%m%d" : fmt;
            var sb = new StringBuilder();
            for (int i = 0; i < format.Length; i++)
            {
                char c = format[i];
                if (c != '%' || i + 1 >= format.Length) { sb.Append(c); continue; }
                char t = format[++i];
                switch (t)
                {
                    case '%': sb.Append('%'); break;
                    case 'Y': sb.Append(value.ToString("yyyy", CultureInfo.InvariantCulture)); break;
                    case 'y': sb.Append(value.ToString("yy", CultureInfo.InvariantCulture)); break;
                    case 'm': sb.Append(value.ToString("MM", CultureInfo.InvariantCulture)); break;
                    case 'd': sb.Append(value.ToString("dd", CultureInfo.InvariantCulture)); break;
                    case 'H': sb.Append(value.ToString("HH", CultureInfo.InvariantCulture)); break;
                    case 'M': sb.Append(value.ToString("mm", CultureInfo.InvariantCulture)); break;
                    case 'S': sb.Append(value.ToString("ss", CultureInfo.InvariantCulture)); break;
                    case 'f': sb.Append(value.ToString("ffffff", CultureInfo.InvariantCulture)); break;
                    case 'j': sb.Append(value.DayOfYear.ToString("D3", CultureInfo.InvariantCulture)); break;
                    default: sb.Append('%').Append(t); break;
                }
            }
            return sb.ToString();
        }

        private static string HashOf(NameContext ctx, string algo, string source, int length)
        {
            HashAlgorithm hasher;
            switch ((algo ?? "md5").ToLowerInvariant())
            {
                case "md5": hasher = MD5.Create(); break;
                case "sha1": hasher = SHA1.Create(); break;
                case "sha256": hasher = SHA256.Create(); break;
                default: throw new RuleError("不支持的哈希算法：" + algo);
            }
            using (hasher)
            {
                byte[] data = Encoding.UTF8.GetBytes(ctx.OriginalStem + ctx.OriginalExt);
                if (source == "content" && ctx.HasStat && ctx.Size <= HashSizeLimit)
                {
                    try { data = Fs.ReadAllBytes(ctx.Source); }
                    catch { }
                }
                byte[] digest = hasher.ComputeHash(data);
                var sb = new StringBuilder(digest.Length * 2);
                foreach (byte b in digest) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString(0, Math.Max(1, Math.Min(64, length)));
            }
        }

        private static readonly Regex TokenRegex = new Regex(@"\{([a-zA-Z_]+)(?::([^{}]*))?\}", RegexOptions.Compiled);

        internal static string RenderTemplate(string template, NameContext ctx, RenameOptions options)
        {
            return TokenRegex.Replace(template ?? "", match =>
            {
                string key = match.Groups[1].Value.ToLowerInvariant();
                string arg = match.Groups[2].Success ? match.Groups[2].Value : "";
                switch (key)
                {
                    case "name": return ctx.OriginalStem;
                    case "current":
                    case "stem": return ctx.Stem;
                    case "ext": return ctx.Ext;
                    case "extname": return ctx.Ext.TrimStart('.');
                    case "num":
                    case "index":
                    {
                        int width = int.TryParse(arg, out int a) ? a : (options.NumberWidth > 0 ? options.NumberWidth : ctx.AutoWidth);
                        return FormatLabel(ctx.NumberValue, width, "number", options.NumberCase);
                    }
                    case "group":
                    {
                        int width = int.TryParse(arg, out int a) ? a : (options.NumberWidth > 0 ? options.NumberWidth : ctx.GroupAutoWidth);
                        return FormatLabel(ctx.GroupNumberValue, width, "number", options.NumberCase);
                    }
                    case "letter": return FormatLabel(ctx.NumberValue, 0, "letter", options.NumberCase);
                    case "roman": return FormatLabel(ctx.NumberValue, 0, "roman", options.NumberCase);
                    case "parent": return Path.GetFileName(Path.GetDirectoryName(ctx.Source) ?? "");
                    case "folder":
                    {
                        int depth = int.TryParse(arg, out int d) ? d : 1;
                        return depth >= 1 && depth <= ctx.RelativeParts.Length ? ctx.RelativeParts[depth - 1] : "";
                    }
                    case "date": return Strftime(DateTime.Now, arg);
                    case "mtime": return ctx.HasStat ? Strftime(ctx.Mtime, arg) : "";
                    case "ctime": return ctx.HasStat ? Strftime(ctx.Ctime, arg) : "";
                    case "size":
                    {
                        long size = ctx.HasStat ? ctx.Size : 0;
                        string unit = arg.ToUpperInvariant();
                        if (unit == "KB") return Math.Round(size / 1024.0, MidpointRounding.ToEven).ToString("F0", CultureInfo.InvariantCulture);
                        if (unit == "MB") return (size / 1024.0 / 1024.0).ToString("F1", CultureInfo.InvariantCulture);
                        return size.ToString(CultureInfo.InvariantCulture);
                    }
                    case "line":
                    {
                        int pos = ctx.Index - 1;
                        if (pos < 0 || pos >= ctx.ListValues.Count || ctx.ListValues[pos].Count == 0) return "";
                        return ctx.ListValues[pos][0];
                    }
                    case "hash":
                    {
                        string[] bits = arg.Split(':');
                        string algo = bits.Length > 0 && bits[0].Length > 0 ? bits[0] : "md5";
                        int len = bits.Length > 1 && int.TryParse(bits[1], out int n) ? n : 12;
                        return HashOf(ctx, algo, "name", len);
                    }
                    case "uuid": return Guid.NewGuid().ToString("N").Substring(0, 8);
                    default: return match.Value;
                }
            });
        }

        private static List<List<string>> ListRows(RenameOptions options)
        {
            string pathText = (options.ListFile ?? "").Trim();
            if (pathText.Length == 0) return new List<List<string>>();
            if (!Fs.FileExists(pathText)) throw new RuleError("列表映射文件不存在，请在「范围与排序」中重新选择。");
            string raw;
            try
            {
                byte[] bytes = Fs.ReadAllBytes(pathText);
                int offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
                raw = new UTF8Encoding(false, true).GetString(bytes, offset, bytes.Length - offset);
            }
            catch (DecoderFallbackException)
            {
                raw = Encoding.GetEncoding(936).GetString(Fs.ReadAllBytes(pathText));
            }
            catch (Exception ex)
            {
                throw new RuleError("无法读取列表文件：" + ex.Message);
            }

            var rows = new List<List<string>>();
            if (options.ListDelimiter == "line")
            {
                foreach (string line in Regex.Split(raw, "\r\n|\n|\r"))
                {
                    string trimmed = line.Trim();
                    if (trimmed.Length > 0) rows.Add(new List<string> { trimmed });
                }
            }
            else
            {
                string delimiter = options.ListDelimiter == "tab" ? "\t" : options.ListDelimiter == "semicolon" ? ";" : ",";
                foreach (string line in Regex.Split(raw, "\r\n|\n|\r"))
                {
                    if (line.Length == 0) continue; // 对应 splitlines()：末尾换行不产生额外空行
                    rows.Add(ParseDelimitedLine(line, delimiter[0]));
                }
            }
            if (options.ListHeader && rows.Count > 0) rows.RemoveAt(0);
            return rows;
        }

        private static List<string> ParseDelimitedLine(string line, char delimiter)
        {
            var row = new List<string>();
            var current = new StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"') { current.Append('"'); i++; }
                        else inQuotes = false;
                    }
                    else current.Append(c);
                }
                else if (c == '"' && current.Length == 0) inQuotes = true;
                else if (c == delimiter) { row.Add(current.ToString()); current.Clear(); }
                else current.Append(c);
            }
            row.Add(current.ToString());
            return row;
        }

        // ---------------- 规则执行 ----------------
        private static string ApplyInsert(string stem, string text, string position, int at, string connector)
        {
            string piece = position == "head" ? text + connector : (position == "tail" ? connector + text : text);
            if (position == "head") return piece + stem;
            if (position == "tail") return stem + piece;
            int offset = Math.Max(0, Math.Min(stem.Length, at));
            return stem.Substring(0, offset) + piece + stem.Substring(offset);
        }

        private static string PythonReplacement(string replacement)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < replacement.Length; i++)
            {
                char c = replacement[i];
                if (c != '\\' || i + 1 >= replacement.Length) { sb.Append(c); continue; }
                char next = replacement[i + 1];
                if (next >= '1' && next <= '9')
                {
                    int j = i + 1;
                    while (j < replacement.Length && char.IsDigit(replacement[j])) j++;
                    sb.Append('$').Append(replacement, i + 1, j - i - 1);
                    i = j - 1;
                }
                else if (next == 'g' && i + 2 < replacement.Length && replacement[i + 2] == '<')
                {
                    int end = replacement.IndexOf('>', i + 3);
                    if (end > 0) { sb.Append("${").Append(replacement, i + 3, end - i - 3).Append('}'); i = end; }
                    else { sb.Append(c); }
                }
                else if (next == '\\') { sb.Append('\\'); i++; }
                else { sb.Append(c); }
            }
            return sb.ToString();
        }

        private static string PythonTitle(string text)
        {
            var chars = text.ToCharArray();
            bool prevLetter = false;
            for (int i = 0; i < chars.Length; i++)
            {
                char c = chars[i];
                if (char.IsLetter(c))
                {
                    chars[i] = prevLetter ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c);
                    prevLetter = true;
                }
                else
                {
                    prevLetter = false;
                }
            }
            return new string(chars);
        }

        private static void ApplyRule(NameContext ctx, Rule rule, RenameOptions options)
        {
            string kind = rule.Kind;
            switch (kind)
            {
                case "replace":
                {
                    string find = rule.GetString("find");
                    if (find.Length == 0) return;
                    string replacement = rule.GetString("replace");
                    string scope = rule.GetString("scope");
                    bool all = rule.GetBool("all_matches", true);
                    bool regex = rule.GetBool("regex");
                    bool sensitive = rule.GetBool("case_sensitive");
                    string pattern = regex ? find : Regex.Escape(find);
                    Regex compiled = Compile(pattern, sensitive);
                    Func<string, string> render;
                    if (regex)
                    {
                        string netReplacement = PythonReplacement(replacement);
                        render = value =>
                        {
                            try { return all ? compiled.Replace(value, netReplacement) : compiled.Replace(value, netReplacement, 1); }
                            catch (Exception ex) { throw new RuleError("替换文本中的捕获组引用无效：" + ex.Message); }
                        };
                    }
                    else
                    {
                        render = value => all ? compiled.Replace(value, _ => replacement) : compiled.Replace(value, _ => replacement, 1);
                    }
                    if (scope == "stem") ctx.Stem = render(ctx.Stem);
                    else if (scope == "ext") ctx.Ext = render(ctx.Ext);
                    else SplitName(render(ctx.Stem + ctx.Ext), false, out ctx.Stem, out ctx.Ext);
                    break;
                }
                case "insert":
                {
                    string text = RenderTemplate(rule.GetString("text"), ctx, options);
                    ctx.Stem = ApplyInsert(ctx.Stem, text, rule.GetString("position"), rule.GetInt("at"), rule.GetString("connector"));
                    break;
                }
                case "delete":
                {
                    string mode = rule.GetString("mode");
                    string stem = ctx.Stem;
                    if (mode == "first") stem = stem.Substring(Math.Min(stem.Length, Math.Max(0, rule.GetInt("count", 1))));
                    else if (mode == "last") { int count = Math.Max(0, rule.GetInt("count", 1)); stem = count > 0 ? stem.Substring(0, Math.Max(0, stem.Length - count)) : stem; }
                    else if (mode == "range") { int start = Math.Max(0, rule.GetInt("start")); int length = Math.Max(0, rule.GetInt("length", 1)); string before = stem.Substring(0, Math.Min(start, stem.Length)); string after = start + length < stem.Length ? stem.Substring(start + length) : ""; stem = before + after; }
                    else if (mode == "regex") { string pattern = rule.GetString("pattern"); if (pattern.Length > 0) stem = Compile(pattern, rule.GetBool("case_sensitive")).Replace(stem, ""); }
                    else if (mode == "chars") { var chars = new HashSet<char>(rule.GetString("pattern")); stem = new string(stem.Where(c => !chars.Contains(c)).ToArray()); }
                    ctx.Stem = stem;
                    break;
                }
                case "number":
                {
                    bool grouped = rule.GetBool("group") || options.GroupNumbering;
                    int start = rule.Params.ContainsKey("start") ? rule.GetInt("start", options.NumberStart) : options.NumberStart;
                    int step = Math.Max(1, rule.Params.ContainsKey("step") ? rule.GetInt("step", options.NumberStep) : options.NumberStep);
                    int ordinal = grouped ? ctx.GroupIndex : ctx.Index;
                    int count = grouped ? ctx.GroupTotal : ctx.Total;
                    int value = start + (ordinal - 1) * step;
                    int width = rule.GetInt("width");
                    if (width <= 0) width = AutoWidth(start, step, count);
                    string label = FormatLabel(value, width, rule.GetString("style"), rule.GetString("case"));
                    ctx.Stem = ApplyInsert(ctx.Stem, label, rule.GetString("position"), rule.GetInt("at"), rule.GetString("connector"));
                    break;
                }
                case "case":
                {
                    string mode = rule.GetString("mode");
                    if (mode == "upper") ctx.Stem = ctx.Stem.ToUpperInvariant();
                    else if (mode == "lower") ctx.Stem = ctx.Stem.ToLowerInvariant();
                    else if (mode == "title") ctx.Stem = PythonTitle(ctx.Stem);
                    else if (mode == "sentence") ctx.Stem = (ctx.Stem.Length > 0 ? ctx.Stem.Substring(0, 1).ToUpperInvariant() : "") + ctx.Stem.Substring(Math.Min(1, ctx.Stem.Length)).ToLowerInvariant();
                    else if (mode == "ext_lower") ctx.Ext = ctx.Ext.ToLowerInvariant();
                    else if (mode == "ext_upper") ctx.Ext = ctx.Ext.ToUpperInvariant();
                    break;
                }
                case "extension":
                {
                    string mode = rule.GetString("mode");
                    if (mode == "set")
                    {
                        string value = rule.GetString("value").Trim();
                        if (value.Length > 0 && !value.StartsWith(".", StringComparison.Ordinal)) value = "." + value;
                        ctx.Ext = value;
                    }
                    else if (mode == "lower") ctx.Ext = ctx.Ext.ToLowerInvariant();
                    else if (mode == "upper") ctx.Ext = ctx.Ext.ToUpperInvariant();
                    else if (mode == "remove") ctx.Ext = "";
                    break;
                }
                case "template":
                {
                    string template = rule.GetString("template");
                    if (template.Length == 0) template = "{name}{ext}";
                    string rendered = RenderTemplate(template, ctx, options);
                    if (template.Contains("{ext}") || template.Contains("{extname")) ctx.OverrideFull = rendered;
                    else SplitName(rendered, false, out ctx.Stem, out ctx.Ext);
                    break;
                }
                case "clean":
                {
                    string stem = ctx.Stem;
                    if (rule.GetBool("fullwidth")) stem = stem.Normalize(NormalizationForm.FormKC);
                    if (rule.GetBool("illegal", true)) stem = new string(stem.Select(c => Naming.IsInvalidChar(c) ? '_' : c).ToArray());
                    if (rule.GetBool("collapse", true)) stem = Regex.Replace(stem, @"\s+", " ");
                    if (rule.GetBool("trim", true)) stem = stem.Trim();
                    string extra = rule.GetString("strip_chars");
                    if (extra.Length > 0) stem = stem.Trim(extra.ToCharArray());
                    ctx.Stem = stem;
                    break;
                }
                case "hash":
                {
                    string label = HashOf(ctx, rule.GetString("algo"), rule.GetString("source"), rule.GetInt("length", 12));
                    ctx.Stem = rule.GetBool("keep_name", true) ? ctx.Stem + "_" + label : label;
                    break;
                }
                case "list":
                {
                    int column = Math.Max(1, rule.GetInt("column", 1)) - 1;
                    int position = ctx.Index - 1;
                    if (position >= 0 && position < ctx.ListValues.Count)
                    {
                        List<string> row = ctx.ListValues[position];
                        string value = column >= 0 && column < row.Count ? row[column].Trim() : "";
                        if (value.Length > 0) ctx.Stem = value;
                    }
                    else if (rule.GetString("fallback") == "skip") ctx.Stem = "";
                    break;
                }
            }
        }

        private static string ApplyRules(NameContext ctx, IEnumerable<Rule> rules, RenameOptions options)
        {
            foreach (Rule rule in rules) if (rule.Enabled) ApplyRule(ctx, rule, options);
            return ctx.OverrideFull ?? (ctx.Stem + ctx.Ext);
        }

        // ---------------- 扫描、排序、生成计划 ----------------
        private static void CollectEntries(string dir, bool recursive, List<string> entries)
        {
            string[] items;
            try { items = Fs.GetFileSystemEntries(dir); }
            catch (Exception) { return; }
            foreach (string item in items)
            {
                entries.Add(item);
                if (recursive && Fs.DirectoryExists(item)) CollectEntries(item, true, entries);
            }
        }

        private static List<string> CollectPaths(string folder, RenameOptions options)
        {
            var all = new List<string>();
            CollectEntries(folder, options.Recursive, all);
            HashSet<string> include = ExtSet(options.IncludeExt);
            HashSet<string> exclude = ExtSet(options.ExcludeExt);
            Regex matcher = string.IsNullOrWhiteSpace(options.NameRegex) ? null : Compile(options.NameRegex.Trim(), false);
            var result = new List<string>();
            foreach (string path in all)
            {
                string name = Path.GetFileName(path);
                if (name.StartsWith(TempPrefix, StringComparison.Ordinal) || name.StartsWith(".__sakura_rollback_", StringComparison.Ordinal)) continue;
                bool isDir = Fs.DirectoryExists(path);
                if (isDir && !options.IncludeDirs) continue;
                string suffix = isDir ? "" : (Path.GetExtension(path) ?? "").ToLowerInvariant();
                if (include.Count > 0 && !include.Contains(suffix)) continue;
                if (exclude.Count > 0 && exclude.Contains(suffix)) continue;
                if (matcher != null && !matcher.IsMatch(name)) continue;
                result.Add(path);
            }
            return result;
        }

        private static string ParentPosix(string path)
        {
            return CaseFold.Fold((Path.GetDirectoryName(path) ?? "").Replace('\\', '/'));
        }

        private static int NaturalCompare(string a, string b)
        {
            string[] pa = Regex.Split(a ?? "", @"(\d+)");
            string[] pb = Regex.Split(b ?? "", @"(\d+)");
            int n = Math.Max(pa.Length, pb.Length);
            for (int i = 0; i < n; i++)
            {
                if (i >= pa.Length) return -1;
                if (i >= pb.Length) return 1;
                string x = pa[i], y = pb[i];
                bool xd = x.Length > 0 && x.All(char.IsDigit), yd = y.Length > 0 && y.All(char.IsDigit);
                if (xd && yd)
                {
                    string xt = x.TrimStart('0'), yt = y.TrimStart('0');
                    if (xt.Length != yt.Length) return xt.Length.CompareTo(yt.Length);
                    int cmp = string.CompareOrdinal(xt, yt);
                    if (cmp != 0) return cmp;
                }
                else
                {
                    int cmp = string.CompareOrdinal(CaseFold.Fold(x), CaseFold.Fold(y));
                    if (cmp != 0) return cmp;
                }
            }
            return 0;
        }

        private sealed class SortKey
        {
            public string Primary;
            public string Name;
            public string Natural;
            public long Number;
            public string SortBy;
        }

        private static int CompareSortKeys(SortKey x, SortKey y)
        {
            string mode = x.SortBy;
            if (mode == "natural")
            {
                int p = string.CompareOrdinal(x.Primary, y.Primary);
                if (p != 0) return p;
                int nameCmp = NaturalCompare(x.Name, y.Name);
                if (nameCmp != 0) return nameCmp;
                return 0;
            }
            if (mode == "mtime" || mode == "ctime" || mode == "size")
            {
                int num = x.Number.CompareTo(y.Number);
                if (num != 0) return num;
            }
            int c = string.CompareOrdinal(x.Primary, y.Primary);
            if (c != 0) return c;
            return string.CompareOrdinal(x.Natural, y.Natural);
        }

        private static List<string> SortPaths(List<string> paths, RenameOptions options)
        {
            var map = new Dictionary<string, SortKey>(StringComparer.Ordinal);
            foreach (string path in paths)
            {
                string name = Path.GetFileName(path);
                string nameFold = CaseFold.Fold(name);
                bool isDir = Fs.DirectoryExists(path);
                var key = new SortKey { SortBy = options.SortBy, Name = name, Natural = nameFold };
                switch (options.SortBy)
                {
                    case "natural": key.Primary = ParentPosix(path); break;
                    case "ext": key.Primary = isDir ? "" : CaseFold.Fold(Path.GetExtension(path) ?? ""); break;
                    case "mtime":
                    case "ctime":
                    case "size":
                        if (options.SortBy == "size")
                        {
                            key.Primary = "";
                            try { key.Number = isDir ? 0 : Fs.GetFileLength(path); } catch { key.Number = 0; }
                        }
                        else
                        {
                            key.Primary = "";
                            try
                            {
                                key.Number = options.SortBy == "mtime"
                                    ? Fs.GetLastWriteTimeUtc(path).Ticks
                                    : Fs.GetCreationTimeUtc(path).Ticks;
                            }
                            catch { key.Number = 0; }
                        }
                        break;
                    default: key.Primary = ParentPosix(path); break;
                }
                map[path] = key;
            }
            IOrderedEnumerable<string> ordered = options.Descending
                ? paths.OrderByDescending(p => map[p], Comparer<SortKey>.Create(CompareSortKeys))
                : paths.OrderBy(p => map[p], Comparer<SortKey>.Create(CompareSortKeys));
            return ordered.ToList();
        }

        private static void StatOf(string path, out long size, out long ticks, out DateTime mtime, out DateTime ctime, out bool exists)
        {
            try
            {
                if (Fs.DirectoryExists(path)) { size = 0; ticks = Fs.GetLastWriteTimeUtc(path).Ticks; mtime = Fs.GetLastWriteTime(path); ctime = Fs.GetCreationTime(path); exists = true; }
                else
                {
                    exists = Fs.FileExists(path);
                    size = exists ? Fs.GetFileLength(path) : 0;
                    ticks = exists ? Fs.GetLastWriteTimeUtc(path).Ticks : 0;
                    mtime = exists ? Fs.GetLastWriteTime(path) : DateTime.MinValue;
                    ctime = exists ? Fs.GetCreationTime(path) : DateTime.MinValue;
                }
            }
            catch { size = 0; ticks = 0; mtime = DateTime.MinValue; ctime = DateTime.MinValue; exists = false; }
        }

        // ---------------- 计划与冲突 ----------------
        public static List<RenameItem> BuildPlan(string folder, List<Rule> rules, RenameOptions options = null)
        {
            options = options ?? new RenameOptions();
            if (string.IsNullOrWhiteSpace(folder) || !Fs.DirectoryExists(folder)) throw new RuleError("所选文件夹不存在。");
            string root = PathUtil.NormalizeDirectory(folder);
            List<Rule> enabled = rules.Where(r => r.Enabled).ToList();
            bool usesList = enabled.Any(r => r.Kind == "list");
            List<List<string>> values = usesList ? ListRows(options) : new List<List<string>>();

            List<string> paths = SortPaths(CollectPaths(root, options), options);
            int total = paths.Count;
            var groupTotals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in paths)
            {
                string parent = Path.GetDirectoryName(path) ?? "";
                groupTotals.TryGetValue(parent, out int c);
                groupTotals[parent] = c + 1;
            }
            var groupSeen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int autoWidth = AutoWidth(options.NumberStart, options.NumberStep, total);
            var items = new List<RenameItem>();

            for (int position = 0; position < paths.Count; position++)
            {
                string path = paths[position];
                bool isDir = Fs.DirectoryExists(path);
                string name = Path.GetFileName(path);
                SplitName(name, isDir, out string stem, out string ext);
                StatOf(path, out long size, out long ticks, out DateTime mtime, out DateTime ctime, out bool _);
                string parent = Path.GetDirectoryName(path) ?? "";
                groupSeen.TryGetValue(parent, out int gi);
                gi++;
                groupSeen[parent] = gi;
                int groupTotal = groupTotals[parent];
                int index = position + 1;
                int numberValue = options.NumberStart + (index - 1) * options.NumberStep;
                int groupNumberValue = options.NumberStart + (gi - 1) * options.NumberStep;
                string rel = PathUtil.RelativeUnder(root, path) ?? name;
                string relDir = Path.GetDirectoryName(rel) ?? "";
                string[] relativeParts = relDir.Length == 0 ? new string[0] : relDir.Split('\\');

                var ctx = new NameContext
                {
                    Source = path, Root = root, OriginalStem = stem, OriginalExt = ext, Stem = stem, Ext = ext,
                    Index = index, GroupIndex = gi, Total = total, GroupTotal = groupTotal,
                    HasStat = true, Size = size, Mtime = mtime, Ctime = ctime,
                    RelativeParts = relativeParts, ListValues = values,
                    NumberValue = numberValue, GroupNumberValue = groupNumberValue,
                    AutoWidth = autoWidth,
                    GroupAutoWidth = AutoWidth(options.NumberStart, options.NumberStep, groupTotal)
                };
                string target = ApplyRules(ctx, enabled, options);
                var item = new RenameItem
                {
                    Source = path, OriginalName = name, TargetName = target, IsDir = isDir,
                    Index = index, GroupIndex = gi, SignatureSize = size, SignatureTicks = ticks
                };
                if (usesList && string.IsNullOrWhiteSpace(target))
                {
                    item.Status = StatusSkip; item.Reason = "列表行不足，已跳过"; item.Selected = false;
                }
                items.Add(item);
            }
            return ResolvePlan(items, options);
        }

        private static void Revalidate(RenameItem item)
        {
            string name = item.TargetName ?? "";
            if (string.IsNullOrWhiteSpace(name)) { item.Status = "无效：名称为空"; item.Reason = "规则生成了空文件名"; return; }
            if (name.Length > MaxNameLength) { item.Status = "无效：名称过长"; item.Reason = "超过 " + MaxNameLength + " 个字符"; return; }
            string error = Naming.ValidateFilename(name);
            if (error != null) { item.Status = "无效：" + error; item.Reason = error; return; }
            if (name == item.OriginalName) { item.Status = StatusSame; item.Reason = ""; return; }
            item.Status = StatusOk; item.Reason = "";
        }

        private static string UniqueSuffix(string stem, string ext, HashSet<string> reserved)
        {
            for (int n = 1; n < 1000; n++)
            {
                string candidate = stem + " (" + n + ")" + ext;
                if (!reserved.Contains(CaseFold.Fold(candidate))) return candidate;
            }
            return stem + " (" + Guid.NewGuid().ToString("N").Substring(0, 6) + ")" + ext;
        }

        public static List<RenameItem> ResolvePlan(List<RenameItem> items, RenameOptions options)
        {
            options = options ?? new RenameOptions();
            var occupied = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string parent in items.Select(i => Path.GetDirectoryName(i.Source) ?? "").Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try { occupied[parent] = new HashSet<string>(Fs.GetFileSystemEntries(parent).Select(Path.GetFileName).Select(CaseFold.Fold), StringComparer.Ordinal); }
                catch { occupied[parent] = new HashSet<string>(StringComparer.Ordinal); }
            }
            List<RenameItem> mutable = items.Where(i => i.Status != StatusSkip && i.Status != StatusDone).ToList();
            string policy = options.ConflictPolicy;

            for (int round = 0; round < 4; round++)
            {
                foreach (RenameItem item in mutable)
                {
                    if (!item.Selected && item.IsError) continue;
                    item.Status = StatusOk; item.Reason = "";
                }
                foreach (RenameItem item in mutable)
                {
                    if (!item.Selected && item.IsError) continue;
                    Revalidate(item);
                    if (item.Locked && item.Status == StatusOk) item.Reason = "手工指定";
                }
                List<RenameItem> candidates = mutable.Where(i => i.Selected && i.Status == StatusOk && i.TargetName != i.OriginalName).ToList();
                var released = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                var originals = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (RenameItem item in candidates)
                {
                    string parent = Path.GetDirectoryName(item.Source) ?? "";
                    if (!released.TryGetValue(parent, out HashSet<string> r)) released[parent] = r = new HashSet<string>(StringComparer.Ordinal);
                    r.Add(CaseFold.Fold(item.OriginalName));
                    if (!originals.TryGetValue(parent, out HashSet<string> o)) originals[parent] = o = new HashSet<string>(StringComparer.Ordinal);
                    o.Add(CaseFold.Fold(item.OriginalName));
                }
                var taken = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var pair in occupied)
                {
                    var set = new HashSet<string>(pair.Value, StringComparer.Ordinal);
                    if (released.TryGetValue(pair.Key, out HashSet<string> rel)) set.ExceptWith(rel);
                    taken[pair.Key] = set;
                }
                var assigned = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                bool changed = false;

                foreach (RenameItem item in candidates)
                {
                    string parent = Path.GetDirectoryName(item.Source) ?? "";
                    string key = CaseFold.Fold(item.TargetName);
                    string ownKey = CaseFold.Fold(item.OriginalName);
                    if (!taken.TryGetValue(parent, out HashSet<string> takenSet)) taken[parent] = takenSet = new HashSet<string>(StringComparer.Ordinal);
                    if (!assigned.TryGetValue(parent, out HashSet<string> assignedSet)) assigned[parent] = assignedSet = new HashSet<string>(StringComparer.Ordinal);
                    bool diskBusy = takenSet.Contains(key) && key != ownKey;
                    bool planBusy = assignedSet.Contains(key);
                    if (!(diskBusy || planBusy)) { assignedSet.Add(key); continue; }

                    if (policy == "suffix")
                    {
                        var reserved = new HashSet<string>(takenSet, StringComparer.Ordinal);
                        reserved.UnionWith(assignedSet);
                        if (originals.TryGetValue(parent, out HashSet<string> orig)) reserved.UnionWith(orig);
                        SplitName(item.TargetName, item.IsDir, out string stem, out string ext);
                        item.TargetName = UniqueSuffix(stem, ext, reserved);
                        Revalidate(item);
                        if (item.Status == StatusOk) { item.Reason = "已自动追加序号消解冲突"; assignedSet.Add(CaseFold.Fold(item.TargetName)); }
                        changed = true;
                    }
                    else if (policy == "overwrite" && diskBusy && !planBusy)
                    {
                        item.Reason = "将覆盖磁盘上已存在的同名文件";
                        assignedSet.Add(key);
                    }
                    else
                    {
                        item.Status = diskBusy ? "冲突：目标已存在" : "冲突：目标重名";
                        item.Reason = "调整规则、就地改名或更改冲突策略后重试";
                        item.Selected = false;
                        changed = true;
                    }
                }
                if (!changed) break;
            }
            return items;
        }

        public static List<string> VerifySnapshot(List<RenameItem> items)
        {
            var problems = new List<string>();
            foreach (RenameItem item in items)
            {
                if (item.Status != StatusOk || !item.Selected) continue;
                if (!Fs.Exists(item.Source)) { problems.Add(item.OriginalName + "：源文件已不存在"); continue; }
                StatOf(item.Source, out long size, out long ticks, out _, out _, out _);
                if (size != item.SignatureSize || ticks != item.SignatureTicks) problems.Add(item.OriginalName + "：文件在预览后发生变化");
            }
            return problems;
        }

        // ---------------- 执行与撤销 ----------------
        private static string TempPath(string parent) => Path.Combine(parent, TempPrefix + Guid.NewGuid().ToString("N"));

        private static void MovePath(string source, string target)
        {
            if (Fs.DirectoryExists(source)) Fs.MoveDirectory(source, target);
            else Fs.MoveFile(source, target);
        }

        private static void ReplacePath(string temp, string target)
        {
            if (Fs.DirectoryExists(target))
            {
                Fs.DeleteDirectory(target, true);
                Fs.MoveDirectory(temp, target);
            }
            else if (Fs.FileExists(target))
            {
                Fs.ReplaceFile(temp, target, null);
            }
            else
            {
                MovePath(temp, target);
            }
        }

        private static List<string> RestorePairs(List<Tuple<string, string>> pairs)
        {
            var errors = new List<string>();
            for (int i = pairs.Count - 1; i >= 0; i--)
            {
                string current = pairs[i].Item1, original = pairs[i].Item2;
                if (!Fs.Exists(current)) continue;
                try { MovePath(current, original); }
                catch (Exception ex) { errors.Add($"{Path.GetFileName(current)} -> {Path.GetFileName(original)} 还原失败：{ex.Message}"); }
            }
            return errors;
        }

        public static ApplyResult ApplyPlan(List<RenameItem> items, RenameOptions options = null, Action<int, int, string> progress = null, Func<bool> cancelled = null)
        {
            options = options ?? new RenameOptions();
            List<RenameItem> changes = items.Where(i => i.Status == StatusOk && i.Selected && i.TargetName != i.OriginalName).ToList();
            var result = new ApplyResult();
            if (changes.Count == 0) return result;
            int total = changes.Count;
            var temporary = new List<Tuple<RenameItem, string>>();
            var errors = new List<string>();
            bool interrupted = false;

            for (int i = 0; i < changes.Count; i++)
            {
                RenameItem item = changes[i];
                if (cancelled != null && cancelled()) { interrupted = true; break; }
                string temp = TempPath(Path.GetDirectoryName(item.Source) ?? "");
                try { MovePath(item.Source, temp); temporary.Add(Tuple.Create(item, temp)); }
                catch (Exception ex) { errors.Add($"{item.OriginalName} -> 临时名失败：{ex.Message}"); break; }
                progress?.Invoke(i + 1, total, item.OriginalName);
            }
            if (errors.Count > 0 || interrupted)
            {
                errors.AddRange(RestorePairs(temporary.Select(t => Tuple.Create(t.Item2, t.Item1.Source)).ToList()));
                result.Errors = errors; result.Cancelled = interrupted && errors.Count == 0;
                return result;
            }

            var processed = new List<Tuple<string, string>>(); // (target, temp)
            foreach (var pair in temporary)
            {
                RenameItem item = pair.Item1; string temp = pair.Item2;
                if (cancelled != null && cancelled()) { interrupted = true; break; }
                string target = Path.Combine(Path.GetDirectoryName(item.Source) ?? "", item.TargetName);
                try
                {
                    if (options.ConflictPolicy == "overwrite" && Fs.Exists(target)) ReplacePath(temp, target);
                    else MovePath(temp, target);
                    processed.Add(Tuple.Create(target, temp));
                    result.Applied.Add(item);
                }
                catch (Exception ex) { errors.Add($"{item.OriginalName} -> {item.TargetName} 失败：{ex.Message}"); break; }
            }
            if (errors.Count > 0 || interrupted)
            {
                for (int i = processed.Count - 1; i >= 0; i--)
                {
                    string target = processed[i].Item1, temp = processed[i].Item2;
                    if (Fs.Exists(target))
                    {
                        try { MovePath(target, temp); } catch { }
                    }
                }
                errors.AddRange(RestorePairs(temporary.Select(t => Tuple.Create(t.Item2, t.Item1.Source)).ToList()));
                result.Applied.Clear();
                result.Errors = errors; result.Cancelled = interrupted && errors.Count == 0;
                return result;
            }
            return result;
        }

        private static bool SamePath(string a, string b)
        {
            return string.Equals(PathUtil.NormalizeDirectory(a), PathUtil.NormalizeDirectory(b), StringComparison.OrdinalIgnoreCase);
        }

        public static ApplyResult UndoRename(List<RenameItem> applied, Action<int, int, string> progress = null, Func<bool> cancelled = null)
        {
            var result = new ApplyResult();
            List<RenameItem> entries = applied.Where(i => i.TargetName != i.OriginalName).ToList();
            if (entries.Count == 0) return result;
            var targets = entries.Select(i => Path.Combine(Path.GetDirectoryName(i.Source) ?? "", i.TargetName)).ToList();
            for (int i = 0; i < entries.Count; i++)
            {
                RenameItem item = entries[i]; string target = targets[i];
                if (!Fs.Exists(target)) result.Errors.Add($"{item.TargetName}：目标文件已不存在，无法撤销");
                else if (Fs.Exists(item.Source) && !SamePath(item.Source, target)) result.Errors.Add($"{item.OriginalName}：原名已被占用，无法撤销");
            }
            if (result.Errors.Count > 0) return result;

            int total = entries.Count;
            var staged = new List<Tuple<string, string, string>>(); // temp, target, source
            for (int i = 0; i < entries.Count; i++)
            {
                if (cancelled != null && cancelled()) { result.Cancelled = true; break; }
                RenameItem item = entries[i]; string target = targets[i];
                string temp = TempPath(Path.GetDirectoryName(target) ?? "");
                try { MovePath(target, temp); staged.Add(Tuple.Create(temp, target, item.Source)); }
                catch (Exception ex) { result.Errors.Add($"{item.TargetName} -> 临时名失败：{ex.Message}"); break; }
                progress?.Invoke(i + 1, total, item.TargetName);
            }
            var done = new List<Tuple<string, string, string>>(); // source, temp, target
            foreach (var entry in staged)
            {
                if (cancelled != null && cancelled()) { result.Cancelled = true; break; }
                try { MovePath(entry.Item1, entry.Item3); done.Add(Tuple.Create(entry.Item3, entry.Item1, entry.Item2)); }
                catch (Exception ex) { result.Errors.Add($"{Path.GetFileName(entry.Item2)} -> {Path.GetFileName(entry.Item3)} 还原失败：{ex.Message}"); break; }
            }
            if (result.Errors.Count > 0 || result.Cancelled)
            {
                for (int i = done.Count - 1; i >= 0; i--)
                {
                    try { MovePath(done[i].Item1, done[i].Item2); }
                    catch (Exception ex) { result.Errors.Add($"{Path.GetFileName(done[i].Item1)} 回滚失败：{ex.Message}"); }
                }
                for (int i = staged.Count - 1; i >= 0; i--)
                {
                    if (!Fs.Exists(staged[i].Item1)) continue;
                    try { MovePath(staged[i].Item1, staged[i].Item2); }
                    catch (Exception ex) { result.Errors.Add($"{Path.GetFileName(staged[i].Item1)} 回滚失败：{ex.Message}"); }
                }
                return result;
            }
            result.Applied = entries.ToList();
            return result;
        }

        public static void ExportManifest(string path, List<RenameItem> applied, string folder, List<Rule> rules, RenameOptions options)
        {
            var payload = new JsonObject
            {
                ["created_at"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                ["folder"] = folder ?? "",
                ["rules"] = RulesToJson(rules ?? new List<Rule>())
            };
            payload["options"] = new JsonObject
            {
                ["recursive"] = options.Recursive, ["sort_by"] = options.SortBy, ["conflict_policy"] = options.ConflictPolicy
            };
            var entries = new List<JsonValue>();
            foreach (RenameItem item in applied)
            {
                entries.Add(new JsonObject
                {
                    ["from"] = item.Source,
                    ["to"] = Path.Combine(Path.GetDirectoryName(item.Source) ?? "", item.TargetName),
                    ["original_name"] = item.OriginalName,
                    ["target_name"] = item.TargetName
                });
            }
            payload["entries"] = entries;
            string parent = Path.GetDirectoryName(PathUtil.FullPath(path));
            if (!string.IsNullOrEmpty(parent)) Fs.CreateDirectory(parent);
            Fs.WriteAllText(path, JsonWriter.Serialize(payload, pretty: true), new UTF8Encoding(false));
        }

        public static List<RenameItem> LoadManifest(string path)
        {
            JsonValue root;
            try { root = JsonParser.Parse(Fs.ReadAllText(path, Encoding.UTF8)); }
            catch (Exception ex) { throw new RuleError("撤销清单无法解析：" + ex.Message); }
            var result = new List<RenameItem>();
            JsonObject data = root.Kind == JsonValue.ValueKind.Object ? root.ObjectValue : null;
            List<JsonValue> entries = data?.GetArray("entries");
            if (entries == null) return result;
            foreach (JsonValue value in entries)
            {
                if (value.Kind != JsonValue.ValueKind.Object) continue;
                JsonObject entry = value.ObjectValue;
                string to = entry.GetString("to", ""), from = entry.GetString("from", "");
                if (string.IsNullOrEmpty(to) || to == "." || string.IsNullOrEmpty(from) || from == ".") continue;
                string sourceName = Path.GetFileName(from.TrimEnd('\\', '/'));
                string targetName = Path.GetFileName(to.TrimEnd('\\', '/'));
                result.Add(new RenameItem
                {
                    Source = from,
                    OriginalName = entry.GetString("original_name", sourceName),
                    TargetName = entry.GetString("target_name", targetName),
                    Status = StatusDone
                });
            }
            return result;
        }

        public static ApplyResult UndoManifest(List<RenameItem> items, Action<int, int, string> progress = null, Func<bool> cancelled = null)
            => UndoRename(items, progress, cancelled);
    }
}
