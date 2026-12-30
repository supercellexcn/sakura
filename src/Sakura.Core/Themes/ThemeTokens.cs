using System;
using System.Collections.Generic;

namespace Sakura.Core.Themes
{
    /// <summary>完整调色板。字段名与旧版 tokens.py 的 Theme 一致。</summary>
    public sealed class ThemePalette
    {
        public string Key { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string Mode { get; set; }

        public string Window { get; set; }
        public string Sidebar { get; set; }
        public string Card { get; set; }
        public string CardBorder { get; set; }

        public string Text { get; set; }
        public string TextMuted { get; set; }
        public string TextSoft { get; set; }
        public string IconMuted { get; set; }

        public string Accent { get; set; }
        public string AccentHover { get; set; }
        public string AccentPressed { get; set; }
        public string OnAccent { get; set; }
        public string AccentSoft { get; set; }
        public string AccentText { get; set; }

        public string Hover { get; set; }
        public string InputBg { get; set; }
        public string InputBorder { get; set; }
        public string Divider { get; set; }
        public string ChipBg { get; set; }
        public string ChipBorder { get; set; }

        public string Scrollbar { get; set; }
        public string ScrollbarHover { get; set; }

        public string Overlay { get; set; }
        public int OverlayAlpha { get; set; }

        public string SuccessBg { get; set; }
        public string SuccessFg { get; set; }
        public string InfoBg { get; set; }
        public string InfoFg { get; set; }
        public string WarningBg { get; set; }
        public string WarningFg { get; set; }
        public string DangerBg { get; set; }
        public string DangerFg { get; set; }

        public bool IsDark => Mode == "dark";
    }

    /// <summary>主题派生引擎：每套主题只声明 6 个基色，其余颜色按旧版规则生成。</summary>
    public static class ThemeCatalog
    {
        private const string White = "#FFFFFF";
        private const string Ink = "#101218";

        private sealed class ThemeSpec
        {
            public string Key, Name, Description, Mode, Window, Sidebar, Card, Border, Text, Accent;
            public int OverlayAlpha;
        }

        private static readonly ThemeSpec[] Specs =
        {
            new ThemeSpec
            {
                Key = "night", Name = "夜", Description = "深色低亮，适合夜间使用", Mode = "dark",
                Window = "#14161C", Sidebar = "#191C24", Card = "#1C1F28", Border = "#2B3040",
                Text = "#E9EBF3", Accent = "#F0729F", OverlayAlpha = 118
            },
            new ThemeSpec
            {
                Key = "day", Name = "昼", Description = "明亮清爽的浅色主题", Mode = "light",
                Window = "#F6F7FB", Sidebar = "#FFFFFF", Card = "#FFFFFF", Border = "#E7EAF2",
                Text = "#1B2130", Accent = "#B8326A", OverlayAlpha = 140
            },
            new ThemeSpec
            {
                Key = "sakura", Name = "樱花", Description = "柔和粉色，落樱与晨光的颜色", Mode = "light",
                Window = "#FFF6F9", Sidebar = "#FFF0F5", Card = "#FFFCFD", Border = "#F0D9E3",
                Text = "#4C2B36", Accent = "#C0456F", OverlayAlpha = 132
            }
        };

        public const string DefaultKey = "night";

        private static readonly Dictionary<string, ThemePalette> BuiltIn = BuildAll();
        public static readonly string[] Keys = { "night", "day", "sakura" };

        private static Dictionary<string, ThemePalette> BuildAll()
        {
            var map = new Dictionary<string, ThemePalette>(StringComparer.Ordinal);
            foreach (ThemeSpec spec in Specs) map[spec.Key] = Derive(spec);
            return map;
        }

        public static bool IsKnownKey(string key)
        {
            return !string.IsNullOrEmpty(key) && Array.IndexOf(Keys, key) >= 0;
        }

        public static ThemePalette Get(string key)
        {
            if (key != null && BuiltIn.TryGetValue(key, out ThemePalette theme)) return theme;
            return BuiltIn[DefaultKey];
        }

        /// <summary>按主题 key 重新派生；传入 accent 可生成自定义强调色版本。</summary>
        public static ThemePalette Derive(string key, string accent = null)
        {
            ThemeSpec baseSpec = null;
            foreach (ThemeSpec spec in Specs)
                if (spec.Key == key) { baseSpec = spec; break; }
            if (baseSpec == null) baseSpec = Specs[0];
            if (!string.IsNullOrEmpty(accent) && IsValidColor(accent))
                baseSpec = new ThemeSpec
                {
                    Key = baseSpec.Key, Name = baseSpec.Name, Description = baseSpec.Description,
                    Mode = baseSpec.Mode, Window = baseSpec.Window, Sidebar = baseSpec.Sidebar,
                    Card = baseSpec.Card, Border = baseSpec.Border, Text = baseSpec.Text,
                    Accent = accent, OverlayAlpha = baseSpec.OverlayAlpha
                };
            return Derive(baseSpec);
        }

        public static bool IsValidColor(string color)
        {
            if (string.IsNullOrEmpty(color) || color.Length != 7 || color[0] != '#') return false;
            for (int i = 1; i < 7; i++)
            {
                char c = color[i];
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            return true;
        }

        public static string NormalizeColor(string color)
        {
            return IsValidColor(color) ? color.ToUpperInvariant() : "";
        }

        // ---------------- 颜色工具 ----------------
        private static void Channels(string color, out int r, out int g, out int b)
        {
            if (!IsValidColor(color)) throw new ArgumentException("非法颜色：" + color);
            r = Convert.ToInt32(color.Substring(1, 2), 16);
            g = Convert.ToInt32(color.Substring(3, 2), 16);
            b = Convert.ToInt32(color.Substring(5, 2), 16);
        }

        private static string FromChannels(double r, double g, double b)
        {
            int ir = Math.Max(0, Math.Min(255, (int)Math.Round(r, MidpointRounding.ToEven)));
            int ig = Math.Max(0, Math.Min(255, (int)Math.Round(g, MidpointRounding.ToEven)));
            int ib = Math.Max(0, Math.Min(255, (int)Math.Round(b, MidpointRounding.ToEven)));
            return "#" + ir.ToString("X2") + ig.ToString("X2") + ib.ToString("X2");
        }

        /// <summary>按 RGB 线性混合，t=0 返回 a，t=1 返回 b；round 采用银行家舍入（与 Python round 一致）。</summary>
        public static string Mix(string a, string b, double t)
        {
            double ratio = Math.Max(0.0, Math.Min(1.0, t));
            Channels(a, out int ar, out int ag, out int ab);
            Channels(b, out int br, out int bg, out int bb);
            return FromChannels(ar + (br - ar) * ratio, ag + (bg - ag) * ratio, ab + (bb - ab) * ratio);
        }

        public static string Lighten(string color, double t) => Mix(color, White, t);
        public static string Darken(string color, double t) => Mix(color, Ink, t);

        private static double Luminance(string color)
        {
            Channels(color, out int r, out int g, out int b);
            return 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(b);
        }

        private static double Linear(int value)
        {
            double v = value / 255.0;
            return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        public static double ContrastRatio(string a, string b)
        {
            double la = Luminance(a), lb = Luminance(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        public static string ReadableMuted(string text, string baseColor, double target = 4.5, double start = 0.44)
        {
            double ratio = start;
            while (ratio > 0.08)
            {
                string candidate = Mix(text, baseColor, ratio);
                if (ContrastRatio(candidate, baseColor) >= target) return candidate;
                ratio -= 0.02;
            }
            return Mix(text, baseColor, 0.08);
        }

        /// <summary>返回 (实际按钮底色, 其上文字色)，保证主按钮达到 AA 对比度。</summary>
        public static void ButtonColors(string accent, out string background, out string foreground, double target = 4.6)
        {
            double white = ContrastRatio(accent, White);
            double ink = ContrastRatio(accent, Ink);
            if (Math.Max(white, ink) >= target)
            {
                background = accent;
                foreground = white >= ink ? White : Ink;
                return;
            }
            string candidate = accent;
            for (int i = 0; i < 24; i++)
            {
                candidate = Darken(candidate, 0.04);
                if (ContrastRatio(candidate, White) >= target)
                {
                    background = candidate;
                    foreground = White;
                    return;
                }
            }
            background = Darken(accent, 0.6);
            foreground = White;
        }

        public static string ReadableAccentText(string accent, string background, bool dark, double target = 4.6)
        {
            for (int step = 0; step < 26; step++)
            {
                double ratio = step * 0.04;
                string candidate = dark ? Lighten(accent, ratio) : Darken(accent, ratio);
                if (ContrastRatio(candidate, background) >= target) return candidate;
            }
            return dark ? White : Ink;
        }

        private static ThemePalette Derive(ThemeSpec spec)
        {
            bool dark = spec.Mode == "dark";
            string baseColor = spec.Window;
            string card = spec.Card;
            string border = spec.Border;
            string text = spec.Text;
            ButtonColors(spec.Accent, out string accent, out string onAccent);

            string textMuted = ReadableMuted(text, baseColor);
            string textSoft = Mix(text, baseColor, 0.24);
            string iconMuted = ReadableMuted(text, baseColor, 3.0, 0.38);

            string inputBg = Mix(card, baseColor, 0.35);
            string inputBorder = Mix(border, baseColor, 0.10);
            string divider = Mix(border, baseColor, 0.38);
            string hover = Mix(card, accent, dark ? 0.07 : 0.05);
            string chipBorder = Mix(border, baseColor, 0.12);
            string scrollbar = Mix(text, baseColor, 0.80);
            string scrollbarHover = Mix(text, baseColor, 0.68);

            string accentHover, accentPressed;
            if (onAccent == White)
            {
                accentHover = Darken(accent, 0.08);
                accentPressed = Darken(accent, 0.16);
            }
            else
            {
                accentHover = Lighten(accent, 0.08);
                accentPressed = Darken(accent, 0.03);
            }
            string accentSoft = Mix(accent, baseColor, dark ? 0.86 : 0.88);
            string accentText = ReadableAccentText(accent, accentSoft, dark);
            string overlay = dark ? Darken(baseColor, 0.35) : Lighten(baseColor, 0.45);

            string successFg, infoFg, warningFg, dangerFg;
            if (dark)
            {
                successFg = "#5DCAA5"; infoFg = "#85B7EB"; warningFg = "#EF9F27"; dangerFg = "#F09595";
            }
            else
            {
                successFg = "#0F6E56"; infoFg = "#185FA5"; warningFg = "#854F0B"; dangerFg = "#A32D2D";
            }
            double stateRatio = dark ? 0.86 : 0.88;

            return new ThemePalette
            {
                Key = spec.Key, Name = spec.Name, Description = spec.Description, Mode = spec.Mode,
                Window = baseColor, Sidebar = spec.Sidebar, Card = card, CardBorder = border,
                Text = text, TextMuted = textMuted, TextSoft = textSoft, IconMuted = iconMuted,
                Accent = accent, AccentHover = accentHover, AccentPressed = accentPressed,
                OnAccent = onAccent, AccentSoft = accentSoft, AccentText = accentText,
                Hover = hover, InputBg = inputBg, InputBorder = inputBorder, Divider = divider,
                ChipBg = card, ChipBorder = chipBorder, Scrollbar = scrollbar, ScrollbarHover = scrollbarHover,
                Overlay = overlay, OverlayAlpha = spec.OverlayAlpha,
                SuccessBg = Mix(successFg, baseColor, stateRatio), SuccessFg = successFg,
                InfoBg = Mix(infoFg, baseColor, stateRatio), InfoFg = infoFg,
                WarningBg = Mix(warningFg, baseColor, stateRatio), WarningFg = warningFg,
                DangerBg = Mix(dangerFg, baseColor, stateRatio), DangerFg = dangerFg
            };
        }
    }
}
