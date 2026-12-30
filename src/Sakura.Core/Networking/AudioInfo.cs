using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Sakura.Core.Networking
{
    /// <summary>网络请求或页面解析失败（对应旧版 AudioInfoError）。</summary>
    public sealed class AudioInfoException : Exception
    {
        public AudioInfoException(string message) : base(message) { }
        public AudioInfoException(string message, Exception inner) : base(message, inner) { }
    }

    public sealed class WorkInfo
    {
        public List<string> VoiceActors { get; set; } = new List<string>();
        public bool AllAges { get; set; }
        public string Title { get; set; } = "";
        public string JpCode { get; set; } = "";
        public string CnCode { get; set; } = "";
        public bool AgeKnown { get; set; }
    }

    /// <summary>DLsite 作品页解析、语言版本与文件夹名生成（对应旧版 core/audio_info.py）。</summary>
    public static class DlsiteAudioInfo
    {
        public const string TestRj = "RJ01755831";
        public const string PageUrlTemplate = "https://www.dlsite.com/{section}/work/=/product_id/{rj}.html";
        public const string ApiUrlTemplate = "https://www.dlsite.com/maniax/api/=/product.json?workno={rj}";
        public static readonly string[] Sections = { "maniax", "home" };

        public static readonly Regex RjPattern = new Regex("(?:RJ|RE|VJ|BJ)\\d{6,8}", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex JunkNames = new Regex("お支払い|クーポン|ランキング|キャンペーン|メルマガ|特集|すべて見る|もっと見る", RegexOptions.Compiled);
        private static readonly Regex Whitespace = new Regex(@"\s+", RegexOptions.Compiled);
        private static readonly string[] VoiceKeys = { "声優", "声优", "聲優", "CV", "キャスト", "出演" };
        private static readonly string[] AgeKeys = { "年齢指定", "年龄指定", "年齡指定" };

        public static string ExtractRjCode(string folderName)
        {
            Match match = RjPattern.Match(folderName ?? "");
            return match.Success ? match.Value.ToUpperInvariant() : null;
        }

        public static bool ShouldMarkAllAges(bool enabled, WorkInfo info) => enabled && info != null && info.AllAges;

        /// <summary>批量的产品 JSON 语言版本 →（日文编号，中文编号）；中文优先简体，其次繁体。</summary>
        public static Tuple<string, string> CodesFromApiEditions(Json.JsonValue editions)
        {
            IEnumerable<Json.JsonValue> list;
            if (editions == null || editions.IsNull)
                list = Enumerable.Empty<Json.JsonValue>();
            else if (editions.Kind == Json.JsonValue.ValueKind.Object)
                list = editions.ObjectValue.Select(pair => pair.Value).ToList();
            else if (editions.Kind == Json.JsonValue.ValueKind.Array)
                list = editions.ArrayValue;
            else
                list = Enumerable.Empty<Json.JsonValue>();

            string jpCode = "", simplified = "", traditional = "";
            foreach (Json.JsonValue item in list)
            {
                if (item == null || item.Kind != Json.JsonValue.ValueKind.Object) continue;
                Json.JsonObject edition = item.ObjectValue;
                string workno = AsPythonString(edition, "workno");
                string lang = AsPythonString(edition, "lang");
                string label = AsPythonString(edition, "label");
                if (workno.Length == 0) continue;
                if (jpCode.Length == 0 && (lang == "JPN" || label.IndexOf("日本語", StringComparison.Ordinal) >= 0))
                    jpCode = workno;
                else if (simplified.Length == 0 && lang == "CHI_HANS")
                    simplified = workno;
                else if (traditional.Length == 0 && lang == "CHI_HANT")
                    traditional = workno;
            }
            return Tuple.Create(jpCode, simplified.Length > 0 ? simplified : traditional);
        }

        private static string AsPythonString(Json.JsonObject obj, string key)
        {
            if (obj == null || !obj.TryGetValue(key, out Json.JsonValue value) || value == null || value.IsNull) return "";
            switch (value.Kind)
            {
                case Json.JsonValue.ValueKind.String: return value.StringValue ?? "";
                case Json.JsonValue.ValueKind.Boolean: return value.BooleanValue ? "True" : "False";
                case Json.JsonValue.ValueKind.Number:
                    double d = value.NumberValue;
                    if (Math.Floor(d) == d && d >= long.MinValue && d <= long.MaxValue)
                        return ((long)d).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    return d.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                default: return "";
            }
        }

        public static string StatusError(int status)
        {
            if (status == 200) return null;
            if (status == 403) return "HTTP 403：站点拒绝了请求，可能需要更换代理节点";
            if (status == 404) return "HTTP 404：作品不存在或已下架";
            if (status == 407) return "HTTP 407：代理需要认证";
            if (status == 429) return "HTTP 429：请求过于频繁";
            if (status >= 500 && status < 600) return $"HTTP {status}：站点或代理网关异常";
            return $"HTTP {status}";
        }

        public static string BuildFolderName(
            string jpCode, string cnCode, IEnumerable<string> voiceActors, bool allAges,
            string voiceSeparator, string allAgesSeparator)
        {
            var cleaned = new List<string>();
            if (voiceActors != null)
            {
                foreach (string actor in voiceActors)
                {
                    string cleanName = FileOps.Naming.SanitizeComponent(actor);
                    if (cleanName.Length > 0 && !cleaned.Contains(cleanName)) cleaned.Add(cleanName);
                }
            }
            if (cleaned.Count == 0) return null;

            string name = jpCode ?? "";
            if (!string.IsNullOrEmpty(cnCode) && !string.Equals(cnCode, jpCode, StringComparison.OrdinalIgnoreCase))
                name += "+中文+" + cnCode;
            if (allAges) name += (allAgesSeparator ?? "") + "全年龄";
            name += (voiceSeparator ?? "") + string.Join(voiceSeparator ?? "", cleaned);
            name = FileOps.Naming.SanitizeComponent(name);
            return name.Length == 0 ? null : name;
        }

        public static WorkInfo ParseWorkInfo(string html)
        {
            var parser = new ProductPageParser();
            try
            {
                parser.Feed(html ?? "");
                parser.Close();
            }
            catch (Exception ex)
            {
                throw new AudioInfoException("解析 DLsite 页面失败：" + ex.Message, ex);
            }
            Tuple<string, string> codes = EditionCodes(parser.Editions);
            bool ageKnown;
            bool allAges = AllAges(parser.Fields, out ageKnown);
            return new WorkInfo
            {
                VoiceActors = VoiceActorsOf(parser.Fields),
                AllAges = allAges,
                Title = parser.Headline.Length > 0 ? parser.Headline : TitleFromDocument(parser.DocTitle),
                JpCode = codes.Item1,
                CnCode = codes.Item2,
                AgeKnown = ageKnown
            };
        }

        private static string Clean(string text)
        {
            return Whitespace.Replace((text ?? "").Trim(), " ");
        }

        internal static string TitleFromDocument(string docTitle)
        {
            string title = (docTitle ?? "").Split(new[] { " | " }, StringSplitOptions.None)[0].Trim();
            if (title.EndsWith("]", StringComparison.Ordinal) && title.Contains(" ["))
                title = title.Substring(0, title.LastIndexOf(" [", StringComparison.Ordinal)).Trim();
            return title;
        }

        private static List<string> VoiceActorsOf(List<KeyValuePair<string, FieldValue>> fields)
        {
            foreach (KeyValuePair<string, FieldValue> pair in fields)
            {
                if (!VoiceKeys.Any(key => pair.Key.Contains(key))) continue;
                List<string> candidates = pair.Value.Links.Count > 0
                    ? pair.Value.Links
                    : Regex.Split(pair.Value.Text, "[/、・,]").ToList();
                var names = new List<string>();
                foreach (string candidate in candidates)
                {
                    string name = (candidate ?? "").Trim();
                    if (name.Length < 2 || JunkNames.IsMatch(name) || names.Contains(name)) continue;
                    names.Add(name);
                }
                if (names.Count > 0) return names;
            }
            return new List<string>();
        }

        private static bool AllAges(List<KeyValuePair<string, FieldValue>> fields, out bool ageKnown)
        {
            foreach (KeyValuePair<string, FieldValue> pair in fields)
            {
                if (!AgeKeys.Any(key => pair.Key.Contains(key))) continue;
                string text = pair.Value.Text ?? "";
                ageKnown = true;
                return text.Contains("全年齢") || text.ToLowerInvariant().Contains("all ages");
            }
            ageKnown = false;
            return false;
        }

        private static Tuple<string, string> EditionCodes(List<Tuple<string, string>> editions)
        {
            string jpCode = "", simplified = "", traditional = "";
            foreach (Tuple<string, string> edition in editions)
            {
                string label = edition.Item1 ?? "";
                string code = edition.Item2 ?? "";
                if (jpCode.Length == 0 && (label.Contains("日本語") || label.Contains("日语") || label.Contains("日語")))
                    jpCode = code;
                else if (simplified.Length == 0 && (label.Contains("簡体") || label.Contains("简体") || label.Contains("简中")))
                    simplified = code;
                else if (traditional.Length == 0 && (label.Contains("繁体") || label.Contains("繁體") || label.Contains("繁中")))
                    traditional = code;
            }
            return Tuple.Create(jpCode, simplified.Length > 0 ? simplified : traditional);
        }

        private sealed class FieldValue
        {
            public string Text = "";
            public List<string> Links = new List<string>();
        }

        /// <summary>与旧版 _ProductPageParser 相同的 HTML 状态机（兼容 dt/dd 与旧 th/td 规格表）。</summary>
        private sealed class ProductPageParser
        {
            public string Headline = "";
            public string DocTitle = "";
            public readonly List<KeyValuePair<string, FieldValue>> Fields = new List<KeyValuePair<string, FieldValue>>();
            public readonly List<Tuple<string, string>> Editions = new List<Tuple<string, string>>();

            private readonly HashSet<string> _fieldKeys = new HashSet<string>(StringComparer.Ordinal);
            private readonly List<string> _headlineParts = new List<string>();
            private readonly List<string> _docTitleParts = new List<string>();
            private bool _inHeadline, _inDocTitle;

            private string _key; // null 表示还没有遇到 dt/th；空串是合法的清洗后 key
            private readonly List<string> _keyParts = new List<string>();
            private bool _inValue;
            private readonly List<string> _valueParts = new List<string>();
            private readonly List<string> _valueLinks = new List<string>();

            private List<string> _linkParts;
            private bool _inEdition;
            private string _editionHref = "";
            private readonly List<string> _editionLabelParts = new List<string>();
            private bool _inEditionLabel;

            public void Feed(string html)
            {
                int index = 0;
                int length = html.Length;
                while (index < length)
                {
                    int lt = html.IndexOf('<', index);
                    if (lt < 0)
                    {
                        HandleData(html.Substring(index));
                        break;
                    }
                    if (lt > index) HandleData(html.Substring(index, lt - index));

                    if (lt + 3 < length && string.CompareOrdinal(html, lt, "<!--", 0, 4) == 0)
                    {
                        int endComment = html.IndexOf("-->", lt + 4, StringComparison.Ordinal);
                        if (endComment < 0) break;
                        index = endComment + 3;
                        continue;
                    }
                    if (lt + 1 < length && (html[lt + 1] == '!' || html[lt + 1] == '?'))
                    {
                        int endDecl = html.IndexOf('>', lt + 2);
                        if (endDecl < 0) break;
                        index = endDecl + 1;
                        continue;
                    }
                    if (lt + 1 < length && html[lt + 1] == '/')
                    {
                        int gt = html.IndexOf('>', lt + 2);
                        if (gt < 0)
                        {
                            HandleData(html.Substring(lt));
                            break;
                        }
                        string rawName = html.Substring(lt + 2, gt - lt - 2).Trim();
                        int ws = IndexOfWhitespace(rawName);
                        if (ws >= 0) rawName = rawName.Substring(0, ws);
                        HandleEndTag(rawName.ToLowerInvariant());
                        index = gt + 1;
                        continue;
                    }

                    int cursor = lt + 1;
                    char quote = '\0';
                    while (cursor < length)
                    {
                        char c = html[cursor];
                        if (quote != '\0')
                        {
                            if (c == quote) quote = '\0';
                        }
                        else if (c == '"' || c == '\'')
                        {
                            quote = c;
                        }
                        else if (c == '>') break;
                        cursor++;
                    }
                    if (cursor >= length)
                    {
                        HandleData(html.Substring(lt));
                        break;
                    }
                    string inner = html.Substring(lt + 1, cursor - lt - 1);
                    ParseStartTag(inner, out string tagName, out Dictionary<string, string> attrs, out bool selfClosing);
                    index = cursor + 1;
                    if (tagName.Length == 0) continue;
                    HandleStartTag(tagName, attrs);
                    if (selfClosing)
                    {
                        HandleEndTag(tagName);
                    }
                    else if (tagName == "script" || tagName == "style")
                    {
                        int close = IndexOfClosingTag(html, index, tagName);
                        if (close < 0)
                        {
                            HandleData(html.Substring(index));
                            break;
                        }
                        if (close > index) HandleData(html.Substring(index, close - index));
                        index = close;
                    }
                }
            }

            public void Close() { }

            private static int IndexOfWhitespace(string text)
            {
                for (int i = 0; i < text.Length; i++) if (char.IsWhiteSpace(text[i])) return i;
                return -1;
            }

            private static int IndexOfClosingTag(string html, int start, string tagName)
            {
                string pattern = "</" + tagName;
                int i = start;
                while (true)
                {
                    int found = html.IndexOf(pattern, i, StringComparison.OrdinalIgnoreCase);
                    if (found < 0) return -1;
                    int after = found + pattern.Length;
                    if (after >= html.Length) return found;
                    char c = html[after];
                    if (char.IsWhiteSpace(c) || c == '>') return found;
                    i = after;
                }
            }

            private static void ParseStartTag(string inner, out string tagName, out Dictionary<string, string> attrs, out bool selfClosing)
            {
                attrs = new Dictionary<string, string>(StringComparer.Ordinal);
                selfClosing = false;
                int pos = 0;
                int length = inner.Length;
                while (pos < length && char.IsWhiteSpace(inner[pos])) pos++;
                int nameStart = pos;
                while (pos < length && !char.IsWhiteSpace(inner[pos]) && inner[pos] != '/' && inner[pos] != '>') pos++;
                tagName = inner.Substring(nameStart, pos - nameStart).ToLowerInvariant();
                while (pos < length)
                {
                    while (pos < length && char.IsWhiteSpace(inner[pos])) pos++;
                    if (pos >= length) break;
                    if (inner[pos] == '/')
                    {
                        selfClosing = true;
                        pos++;
                        continue;
                    }
                    int attrStart = pos;
                    while (pos < length && !char.IsWhiteSpace(inner[pos]) && inner[pos] != '=' && inner[pos] != '/' && inner[pos] != '>') pos++;
                    string attrName = inner.Substring(attrStart, pos - attrStart).ToLowerInvariant();
                    while (pos < length && char.IsWhiteSpace(inner[pos])) pos++;
                    string value = "";
                    if (pos < length && inner[pos] == '=')
                    {
                        pos++;
                        while (pos < length && char.IsWhiteSpace(inner[pos])) pos++;
                        if (pos < length && (inner[pos] == '"' || inner[pos] == '\''))
                        {
                            char quote = inner[pos++];
                            int valueStart = pos;
                            while (pos < length && inner[pos] != quote) pos++;
                            value = inner.Substring(valueStart, pos - valueStart);
                            if (pos < length) pos++;
                        }
                        else
                        {
                            int valueStart = pos;
                            while (pos < length && !char.IsWhiteSpace(inner[pos]) && inner[pos] != '/' && inner[pos] != '>') pos++;
                            value = inner.Substring(valueStart, pos - valueStart);
                        }
                    }
                    if (attrName.Length > 0) attrs[attrName] = WebUtility.HtmlDecode(value);
                    if (pos >= length) break;
                }
            }

            private static bool HasClass(Dictionary<string, string> attrs, string name)
            {
                if (!attrs.TryGetValue("class", out string classes)) return false;
                foreach (string token in classes.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    if (string.Equals(token, name, StringComparison.Ordinal)) return true;
                return false;
            }

            private void HandleData(string raw)
            {
                string data = WebUtility.HtmlDecode(raw);
                if (_inHeadline) _headlineParts.Add(data);
                if (_inDocTitle) _docTitleParts.Add(data);
                if (_keyParts != null && !_inValue) _keyParts.Add(data);
                if (_inValue) _valueParts.Add(data);
                if (_linkParts != null) _linkParts.Add(data);
                if (_inEditionLabel) _editionLabelParts.Add(data);
            }

            private void HandleStartTag(string tag, Dictionary<string, string> attrs)
            {
                if (tag == "h1" && attrs.TryGetValue("id", out string id) && id == "work_name")
                {
                    _inHeadline = true;
                    _headlineParts.Clear();
                    return;
                }
                if (tag == "title")
                {
                    _inDocTitle = true;
                    _docTitleParts.Clear();
                    return;
                }

                if (tag == "dt" && HasClass(attrs, "c-productInfo__key"))
                {
                    _key = null;
                    _keyParts.Clear();
                }
                else if (tag == "th")
                {
                    _key = null;
                    _keyParts.Clear();
                }
                else if (tag == "dd" && HasClass(attrs, "c-productInfo__value"))
                {
                    BeginValue();
                }
                else if (tag == "td" && !string.IsNullOrEmpty(_key))
                {
                    BeginValue();
                }

                if (tag == "a")
                {
                    if (HasClass(attrs, "c-workEdition__item"))
                    {
                        _inEdition = true;
                        _editionHref = attrs.TryGetValue("href", out string href) ? href : "";
                        _editionLabelParts.Clear();
                    }
                    if (_inValue) _linkParts = new List<string>();
                }
                else if (tag == "span" && HasClass(attrs, "c-workEdition__itemLabel"))
                {
                    _inEditionLabel = true;
                }
            }

            private void HandleEndTag(string tag)
            {
                if (tag == "h1" && _inHeadline)
                {
                    _inHeadline = false;
                    Headline = Clean(string.Concat(_headlineParts));
                    return;
                }
                if (tag == "title" && _inDocTitle)
                {
                    _inDocTitle = false;
                    DocTitle = Clean(string.Concat(_docTitleParts));
                    return;
                }

                if (tag == "dt" || tag == "th")
                {
                    _key = Clean(string.Concat(_keyParts));
                    _keyParts.Clear();
                }
                else if ((tag == "dd" || tag == "td") && _inValue)
                {
                    _inValue = false;
                    string key = _key ?? "";
                    if (key.Length > 0 && !_fieldKeys.Contains(key))
                    {
                        _fieldKeys.Add(key);
                        Fields.Add(new KeyValuePair<string, FieldValue>(key, new FieldValue
                        {
                            Text = Clean(string.Concat(_valueParts)),
                            Links = new List<string>(_valueLinks)
                        }));
                    }
                    _valueParts.Clear();
                    _valueLinks.Clear();
                    _linkParts = null;
                }
                else if (tag == "a")
                {
                    if (_linkParts != null)
                    {
                        string name = Clean(string.Concat(_linkParts));
                        if (name.Length > 0 && !_valueLinks.Contains(name)) _valueLinks.Add(name);
                        _linkParts = null;
                    }
                    if (_inEdition) FinishEdition();
                }
                else if (tag == "span" && _inEditionLabel)
                {
                    _inEditionLabel = false;
                }
            }

            private void BeginValue()
            {
                _inValue = true;
                _valueParts.Clear();
                _valueLinks.Clear();
            }

            private void FinishEdition()
            {
                _inEdition = false;
                _inEditionLabel = false;
                string label = Clean(string.Concat(_editionLabelParts));
                Match match = RjPattern.Match(_editionHref ?? "");
                if (label.Length > 0 && match.Success)
                    Editions.Add(Tuple.Create(label, match.Value.ToUpperInvariant()));
            }
        }
    }
}
