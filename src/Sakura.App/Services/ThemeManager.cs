using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Sakura.Core.Configuration;
using Sakura.Core.FileOps;
using Sakura.Core.Themes;
using Sakura.Platform;
using Sakura.Platform.Imaging;

namespace Sakura.App.Services
{
    /// <summary>
    /// 主题、背景与透明度中枢：把 ThemePalette 派生结果发布成 WPF 资源字典（Color.* / Brush.* / Radius.*），
    /// 并立即把改动写回 JSON 配置。界面其余部分只通过 DynamicResource 引用这些键。
    /// </summary>
    public sealed class ThemeManager
    {
        public const int DefaultContentOpacity = 80;
        public const int DefaultControlOpacity = 90;
        public const int ControlOpacityStep = 10;
        public const int MinOpacity = 50;
        public const int DefaultBlurRadius = 24;
        public const int MinBlurRadius = 0;
        public const int MaxBlurRadius = 60;

        private readonly ConfigStore _config;

        public ThemePalette Theme { get; private set; }
        public string Accent { get; private set; }
        public bool FollowSystem { get; private set; }
        public bool PlatformEffects { get; private set; }
        public string BackgroundPath { get; private set; }
        public int BlurRadius { get; private set; }
        public int ContentOpacity { get; private set; }
        public int ControlOpacity { get; private set; }
        public bool ControlLinked { get; private set; }
        public bool MicaActive { get; private set; }
        public bool HighContrast { get; private set; }

        public bool HasBackground => !string.IsNullOrEmpty(BackgroundPath) && !HighContrast;

        public event Action Changed;
        public event Action OpacityChanged;
        public event Action BlurChanged;
        public event Action BackgroundChanged;

        public ThemeManager(ConfigStore config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            FollowSystem = config.GetBool("appearance/follow_system", false);
            PlatformEffects = config.GetBool("appearance/platform_effects", true);
            string accent = config.GetString("appearance/accent", "").Trim();
            Accent = ThemeCatalog.IsValidColor(accent) ? ThemeCatalog.NormalizeColor(accent) : "";
            string savedKey = config.GetString("appearance/theme", ThemeCatalog.DefaultKey);
            if (FollowSystem)
            {
                bool? dark = SystemIntegration.SystemPrefersDark();
                if (dark.HasValue) savedKey = dark.Value ? "night" : "day";
            }
            Theme = ResolveTheme(savedKey);

            string savedBackground = config.GetString("appearance/background", "").Trim();
            BackgroundPath = IsValidImage(savedBackground) ? savedBackground : "";
            BlurRadius = Clamp(config.GetInt("appearance/blur_radius", DefaultBlurRadius), MinBlurRadius, MaxBlurRadius);
            ContentOpacity = Clamp(config.GetInt("appearance/content_opacity", DefaultContentOpacity), MinOpacity, 100);
            ControlOpacity = Clamp(config.GetInt("appearance/control_opacity", DefaultControlOpacity), MinOpacity, 100);
            ControlLinked = config.GetBool("appearance/control_linked", true);
            if (ControlLinked) ControlOpacity = LinkedControlOpacity(ContentOpacity);
            HighContrast = SystemIntegration.HighContrastEnabled();
        }

        public int LinkedControlOpacity(int contentOpacity)
        {
            return Math.Max(MinOpacity, Math.Min(100, contentOpacity + ControlOpacityStep));
        }

        private ThemePalette ResolveTheme(string key)
        {
            return string.IsNullOrEmpty(Accent) ? ThemeCatalog.Get(key) : ThemeCatalog.Derive(key, Accent);
        }

        public void SetMicaActive(bool active) => MicaActive = active;

        // ---------------- 系统融合 ----------------
        public void SetFollowSystem(bool enabled)
        {
            if (enabled == FollowSystem) return;
            FollowSystem = enabled;
            _config.Set("appearance/follow_system", enabled);
            if (enabled) ApplySystemTheme();
            Changed?.Invoke();
        }

        /// <summary>按系统深浅色刷新主题；无变化或不可判断时返回 false。</summary>
        public bool ApplySystemTheme()
        {
            if (!FollowSystem) return false;
            bool? dark = SystemIntegration.SystemPrefersDark();
            if (!dark.HasValue) return false;
            string key = dark.Value ? "night" : "day";
            if (key == Theme.Key) return false;
            Theme = ResolveTheme(key);
            Apply();
            return true;
        }

        /// <summary>结构性开关：无边框窗口与平台效果在下次启动时生效。</summary>
        public void SetPlatformEffects(bool enabled)
        {
            if (enabled == PlatformEffects) return;
            PlatformEffects = enabled;
            _config.Set("appearance/platform_effects", enabled);
            Changed?.Invoke();
        }

        public bool RefreshHighContrast()
        {
            bool hc = SystemIntegration.HighContrastEnabled();
            if (hc == HighContrast) return false;
            HighContrast = hc;
            Apply();
            return true;
        }

        // ---------------- 主题与强调色 ----------------
        public void SetTheme(string key)
        {
            if (!ThemeCatalog.IsKnownKey(key)) return;
            if (FollowSystem)
            {
                FollowSystem = false;
                _config.Set("appearance/follow_system", false, save: false);
            }
            if (Theme.Key == key)
            {
                if (_config.GetBool("appearance/follow_system", false))
                {
                    _config.Set("appearance/follow_system", false);
                    Apply();
                }
                return;
            }
            Theme = ResolveTheme(key);
            _config.Set("appearance/theme", key);
            Apply();
        }

        public void SetAccent(string color)
        {
            string value = (color ?? "").Trim();
            if (value.Length > 0 && !ThemeCatalog.IsValidColor(value)) return;
            value = value.Length > 0 ? ThemeCatalog.NormalizeColor(value) : "";
            if (value == Accent) return;
            Accent = value;
            _config.Set("appearance/accent", value);
            Theme = ResolveTheme(Theme.Key);
            Apply();
        }

        // ---------------- 背景 ----------------
        public bool SetBackground(string path)
        {
            if (!IsValidImage(path)) return false;
            BackgroundPath = path;
            _config.Set("appearance/background", path);
            Apply();
            BackgroundChanged?.Invoke();
            return true;
        }

        public void ClearBackground()
        {
            if (string.IsNullOrEmpty(BackgroundPath)) return;
            BackgroundPath = "";
            _config.Set("appearance/background", "");
            Apply();
            BackgroundChanged?.Invoke();
        }

        public void SetBlurRadius(int value)
        {
            value = Clamp(value, MinBlurRadius, MaxBlurRadius);
            if (value == BlurRadius) return;
            BlurRadius = value;
            _config.Set("appearance/blur_radius", value);
            BlurChanged?.Invoke();
        }

        // ---------------- 透明度 ----------------
        public void SetContentOpacity(int value)
        {
            value = Clamp(value, MinOpacity, 100);
            if (value == ContentOpacity) return;
            ContentOpacity = value;
            _config.Set("appearance/content_opacity", value, save: false);
            if (ControlLinked)
            {
                ControlOpacity = LinkedControlOpacity(value);
                _config.Set("appearance/control_opacity", ControlOpacity, save: true);
            }
            else
            {
                _config.Save();
            }
            Apply();
            OpacityChanged?.Invoke();
        }

        public void SetControlOpacity(int value)
        {
            value = Clamp(value, MinOpacity, 100);
            if (ControlLinked || value == ControlOpacity) return;
            ControlOpacity = value;
            _config.Set("appearance/control_opacity", value);
            Apply();
            OpacityChanged?.Invoke();
        }

        public void SetControlLinked(bool linked)
        {
            if (linked == ControlLinked) return;
            ControlLinked = linked;
            _config.Set("appearance/control_linked", linked, save: false);
            if (linked) ControlOpacity = LinkedControlOpacity(ContentOpacity);
            _config.Set("appearance/control_opacity", ControlOpacity, save: true);
            Apply();
            OpacityChanged?.Invoke();
        }

        private static int Clamp(int value, int min, int max) => Math.Max(min, Math.Min(max, value));

        private static bool IsValidImage(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Fs.FileExists(path)) return false;
            return WicImageDecoder.TryDecodeRgb(path, out _, out _);
        }

        // ---------------- 发布到 WPF 资源 ----------------
        public void Apply()
        {
            Application app = Application.Current;
            if (app == null) return;
            ResourceDictionary dict = BuildResources();
            var merged = app.Resources.MergedDictionaries;
            if (merged.Count > 0 && merged[0].Contains("SakuraThemeDictionaryMarker"))
                merged[0] = dict;
            else
                merged.Insert(0, dict);
            Changed?.Invoke();
        }

        public ResourceDictionary BuildResources()
        {
            var d = new ResourceDictionary();
            d["SakuraThemeDictionaryMarker"] = true;
            ThemePalette p = Theme;
            bool translucent = HasBackground && !HighContrast;
            byte contentAlpha = translucent ? (byte)Math.Round(ContentOpacity / 100.0 * 255.0) : (byte)255;
            byte controlAlpha = translucent ? (byte)Math.Round(ControlOpacity / 100.0 * 255.0) : (byte)255;

            AddColor(d, "Color.Window", p.Window);
            AddColor(d, "Color.Sidebar", p.Sidebar);
            AddColor(d, "Color.Card", p.Card);
            AddColor(d, "Color.CardBorder", p.CardBorder);
            AddColor(d, "Color.Text", p.Text);
            AddColor(d, "Color.TextMuted", p.TextMuted);
            AddColor(d, "Color.TextSoft", p.TextSoft);
            AddColor(d, "Color.IconMuted", p.IconMuted);
            AddColor(d, "Color.Accent", p.Accent);
            AddColor(d, "Color.AccentHover", p.AccentHover);
            AddColor(d, "Color.AccentPressed", p.AccentPressed);
            AddColor(d, "Color.OnAccent", p.OnAccent);
            AddColor(d, "Color.AccentSoft", p.AccentSoft);
            AddColor(d, "Color.AccentText", p.AccentText);
            AddColor(d, "Color.Hover", p.Hover);
            AddColor(d, "Color.InputBg", p.InputBg);
            AddColor(d, "Color.InputBorder", p.InputBorder);
            AddColor(d, "Color.Divider", p.Divider);
            AddColor(d, "Color.ChipBg", p.ChipBg);
            AddColor(d, "Color.ChipBorder", p.ChipBorder);
            AddColor(d, "Color.Scrollbar", p.Scrollbar);
            AddColor(d, "Color.ScrollbarHover", p.ScrollbarHover);
            AddColor(d, "Color.Overlay", p.Overlay);
            AddColor(d, "Color.SuccessBg", p.SuccessBg);
            AddColor(d, "Color.SuccessFg", p.SuccessFg);
            AddColor(d, "Color.InfoBg", p.InfoBg);
            AddColor(d, "Color.InfoFg", p.InfoFg);
            AddColor(d, "Color.WarningBg", p.WarningBg);
            AddColor(d, "Color.WarningFg", p.WarningFg);
            AddColor(d, "Color.DangerBg", p.DangerBg);
            AddColor(d, "Color.DangerFg", p.DangerFg);

            AddBrush(d, "Brush.Window", p.Window);
            AddBrush(d, "Brush.WindowOpaque", p.Window);
            AddBrush(d, "Brush.TitleBar", translucent ? p.Sidebar : p.Window, translucent ? contentAlpha : (byte)255);
            AddBrush(d, "Brush.Sidebar", p.Sidebar, contentAlpha);
            AddBrush(d, "Brush.Card", p.Card, contentAlpha);
            AddBrush(d, "Brush.CardBorder", p.CardBorder);
            AddBrush(d, "Brush.Text", p.Text);
            AddBrush(d, "Brush.TextMuted", p.TextMuted);
            AddBrush(d, "Brush.TextSoft", p.TextSoft);
            AddBrush(d, "Brush.IconMuted", p.IconMuted);
            AddBrush(d, "Brush.Accent", p.Accent);
            AddBrush(d, "Brush.AccentHover", p.AccentHover);
            AddBrush(d, "Brush.AccentPressed", p.AccentPressed);
            AddBrush(d, "Brush.OnAccent", p.OnAccent);
            AddBrush(d, "Brush.AccentSoft", p.AccentSoft);
            AddBrush(d, "Brush.AccentText", p.AccentText);
            AddBrush(d, "Brush.Hover", p.Hover, contentAlpha);
            AddBrush(d, "Brush.InputBg", p.InputBg, controlAlpha);
            AddBrush(d, "Brush.InputBorder", p.InputBorder);
            AddBrush(d, "Brush.Divider", p.Divider);
            AddBrush(d, "Brush.ChipBg", p.ChipBg, contentAlpha);
            AddBrush(d, "Brush.ChipBorder", p.ChipBorder);
            AddBrush(d, "Brush.Scrollbar", p.Scrollbar);
            AddBrush(d, "Brush.ScrollbarHover", p.ScrollbarHover);
            AddBrush(d, "Brush.Overlay", p.Overlay);
            AddBrush(d, "Brush.SuccessBg", p.SuccessBg);
            AddBrush(d, "Brush.SuccessFg", p.SuccessFg);
            AddBrush(d, "Brush.InfoBg", p.InfoBg);
            AddBrush(d, "Brush.InfoFg", p.InfoFg);
            AddBrush(d, "Brush.WarningBg", p.WarningBg);
            AddBrush(d, "Brush.WarningFg", p.WarningFg);
            AddBrush(d, "Brush.DangerBg", p.DangerBg);
            AddBrush(d, "Brush.DangerFg", p.DangerFg);

            d["Radius.Card"] = new CornerRadius(Scale.RadiusCard);
            d["Radius.Control"] = new CornerRadius(Scale.RadiusControl);
            d["Radius.Pill"] = new CornerRadius(Scale.RadiusPill);
            d["Radius.Small"] = new CornerRadius(Scale.RadiusSmall);
            d["Radius.Round"] = new CornerRadius(Scale.RadiusRound);
            return d;
        }

        private static void AddColor(ResourceDictionary d, string key, string hex)
        {
            d[key] = ParseColor(hex, 255);
        }

        private static void AddBrush(ResourceDictionary d, string key, string hex, byte alpha = 255)
        {
            var brush = new SolidColorBrush(ParseColor(hex, alpha));
            brush.Freeze();
            d[key] = brush;
        }

        public static Color ParseColor(string hex, byte alpha = 255)
        {
            if (!ThemeCatalog.IsValidColor(hex)) hex = "#000000";
            byte r = Convert.ToByte(hex.Substring(1, 2), 16);
            byte g = Convert.ToByte(hex.Substring(3, 2), 16);
            byte b = Convert.ToByte(hex.Substring(5, 2), 16);
            return Color.FromArgb(alpha, r, g, b);
        }
    }
}
