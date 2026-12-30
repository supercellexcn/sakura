using System.Collections.Generic;
using System.Text;

namespace Sakura.Core.Text
{
    /// <summary>文本归一化：NFKC + 接近 Unicode casefold 的折叠（补齐 ß、连字等 ToLowerInvariant 不处理的映射）。</summary>
    public static class CaseFold
    {
        private static readonly Dictionary<char, string> Expansions = new Dictionary<char, string>
        {
            { 'ß', "ss" }, { 'ẞ', "ss" }, { 'ς', "σ" },
            { 'ﬀ', "ff" }, { 'ﬁ', "fi" }, { 'ﬂ', "fl" }, { 'ﬃ', "ffi" }, { 'ﬄ', "ffl" },
            { 'ﬅ', "st" }, { 'ﬆ', "st" }, { 'ﬓ', "մն" }, { 'ﬔ', "մե" }, { 'ﬕ', "մի" },
            { 'ſ', "s" }, { 'ı', "ı" }, { 'İ', "i\u0307" },
            { 'ǰ', "j\u030c" }, { 'ΐ', "ι\u0308\u0301" }, { 'ΰ', "υ\u0308\u0301" },
            { 'և', "եւ" }, { 'ẖ', "h\u0331" }, { 'ẗ', "t\u0308" }, { 'ẘ', "w\u030a" }, { 'ẙ', "y\u030a" }
        };

        public static string Fold(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string normalized = text.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
            var sb = new StringBuilder(normalized.Length);
            foreach (char c in normalized)
            {
                if (Expansions.TryGetValue(c, out string replacement)) sb.Append(replacement);
                else sb.Append(c);
            }
            return sb.ToString().Normalize(NormalizationForm.FormKC);
        }
    }
}
