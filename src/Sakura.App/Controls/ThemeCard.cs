using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Sakura.Core.Themes;

namespace Sakura.App.Controls
{
    /// <summary>主题预览卡：用代码绘制迷你界面（对应旧版 ThemeCard.paintEvent），点击即切换主题。</summary>
    public sealed class ThemeCard : RadioButton
    {
        private ThemePalette _theme;

        public ThemePalette Theme
        {
            get => _theme;
            set
            {
                _theme = value;
                ToolTip = value.Description;
                InvalidateVisual();
            }
        }

        public ThemeCard()
        {
            Width = 120;
            Height = 102;
            Margin = new Thickness(0, 0, 10, 0);
            Cursor = System.Windows.Input.Cursors.Hand;
            FocusVisualStyle = null;
            Checked += (s, e) => InvalidateVisual();
            Unchecked += (s, e) => InvalidateVisual();
            MouseEnter += (s, e) => InvalidateVisual();
            MouseLeave += (s, e) => InvalidateVisual();
        }

        private static SolidColorBrush Brush(string hex)
        {
            var b = new SolidColorBrush(ColorFromHex(hex));
            b.Freeze();
            return b;
        }

        private static Color ColorFromHex(string hex)
        {
            return Color.FromRgb(Convert.ToByte(hex.Substring(1, 2), 16), Convert.ToByte(hex.Substring(3, 2), 16), Convert.ToByte(hex.Substring(5, 2), 16));
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            ThemePalette theme = _theme;
            if (theme == null) return;
            bool active = IsChecked == true;
            bool hover = IsMouseOver;
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var outer = new Rect(1.5, 1.5, ActualWidth - 3, ActualHeight - 3);

            Brush border = active ? Brush(theme.Accent) : (hover ? Brush(theme.AccentHover) : Brush(theme.CardBorder));
            var pen = new Pen(border, active ? 2.0 : 1.0);
            dc.DrawRoundedRectangle(Brush(theme.Window), pen, outer, 12, 12);

            var preview = new Rect(outer.Left + 9, outer.Top + 9, outer.Width - 18, outer.Height - 42);
            dc.DrawRoundedRectangle(Brush(theme.Card), new Pen(Brush(theme.CardBorder), 1), preview, 7, 7);

            dc.PushClip(new RectangleGeometry(preview, 7, 7));
            double stripW = preview.Width * 0.32;
            var strip = new Rect(preview.Left, preview.Top, stripW, preview.Height);
            dc.DrawRectangle(Brush(theme.Sidebar), null, strip);
            dc.DrawRoundedRectangle(Brush(theme.Accent), null, new Rect(strip.Left + 5, strip.Top + 9, strip.Width - 10, 5), 2.5, 2.5);
            dc.DrawRoundedRectangle(Brush(theme.IconMuted), null, new Rect(strip.Left + 5, strip.Top + 19, strip.Width - 14, 4), 2, 2);
            dc.DrawRoundedRectangle(Brush(theme.IconMuted), null, new Rect(strip.Left + 5, strip.Top + 27, strip.Width - 18, 4), 2, 2);

            double left = strip.Right + 7;
            dc.DrawRoundedRectangle(Brush(theme.Hover), null, new Rect(left, preview.Top + 8, preview.Width * 0.26, 8), 3, 3);
            dc.DrawRoundedRectangle(Brush(theme.CardBorder), null, new Rect(left, preview.Top + 24, preview.Width * 0.48, 4), 2, 2);
            dc.DrawRoundedRectangle(Brush(theme.CardBorder), null, new Rect(left, preview.Top + 33, preview.Width * 0.36, 4), 2, 2);
            dc.DrawRoundedRectangle(Brush(theme.AccentSoft), new Pen(Brush(theme.Accent), 1),
                new Rect(left, preview.Bottom - 20, preview.Width * 0.28, 10), 5, 5);
            dc.Pop();

            var typeface = new Typeface(new FontFamily("Microsoft YaHei UI, Segoe UI"), FontStyles.Normal,
                active ? FontWeights.SemiBold : FontWeights.Medium, FontStretches.Normal);
            var text = new FormattedText(theme.Name, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                typeface, 12.5, Brush(theme.Text), dpi);
            dc.DrawText(text, new Point(outer.Left + 12, preview.Bottom + 8));

            if (active)
                dc.DrawEllipse(Brush(theme.Accent), null, new Point(outer.Right - 15, preview.Bottom + 17), 4, 4);

            if (IsKeyboardFocused)
            {
                var focusPen = new Pen(Brush(theme.Accent), 1) { DashStyle = new DashStyle(new double[] { 2, 2 }, 0) };
                dc.DrawRoundedRectangle(null, focusPen, new Rect(3, 3, ActualWidth - 6, ActualHeight - 6), 10, 10);
            }
        }
    }
}
