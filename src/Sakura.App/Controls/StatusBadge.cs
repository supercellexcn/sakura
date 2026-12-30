using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Sakura.App.Controls
{
    /// <summary>状态列圆角语义徽章：与 Python 版 StatusDelegate 的词表与语义色对应；文本过长时退化为彩色省略文字。</summary>
    public sealed class StatusBadge : Border
    {
        public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
            nameof(Text), typeof(string), typeof(StatusBadge),
            new PropertyMetadata("", OnTextChanged));

        private readonly TextBlock _text;
        private string _kind;

        public StatusBadge()
        {
            CornerRadius = new CornerRadius(10);
            Padding = new Thickness(8, 2, 8, 2);
            HorizontalAlignment = HorizontalAlignment.Left;
            VerticalAlignment = VerticalAlignment.Center;
            SnapsToDevicePixels = true;
            _text = new TextBlock
            {
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap
            };
            Child = _text;
            ApplyText();
        }

        public string Text
        {
            get => (string)GetValue(TextProperty);
            set => SetValue(TextProperty, value);
        }

        private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((StatusBadge)d).ApplyText();
        }

        internal static string KindOf(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            string[] wordsSuccess = { "已完成", "通过", "成功", "正常", "完成" };
            string[] wordsDanger = { "失败", "错误", "冲突", "损坏", "无法", "无效" };
            string[] wordsInfo = { "进行中", "加载", "修改中", "处理中", "校验中", "转码", "复制", "运行中" };
            string[] wordsWarning = { "等待", "待校验", "跳过", "预览", "暂停" };
            foreach (string w in wordsSuccess) if (text.IndexOf(w, StringComparison.Ordinal) >= 0) return "success";
            foreach (string w in wordsDanger) if (text.IndexOf(w, StringComparison.Ordinal) >= 0) return "danger";
            foreach (string w in wordsInfo) if (text.IndexOf(w, StringComparison.Ordinal) >= 0) return "info";
            foreach (string w in wordsWarning) if (text.IndexOf(w, StringComparison.Ordinal) >= 0) return "warning";
            return null;
        }

        private void ApplyText()
        {
            string text = (Text ?? "").Trim();
            _text.Text = text;
            ToolTip = text.Length == 0 ? null : text;
            _kind = KindOf(text);
            if (_kind == null)
            {
                // 无匹配语义词：与旧版一致按普通文本绘制（不画徽章）
                Background = Brushes.Transparent;
                Padding = new Thickness(0);
                CornerRadius = new CornerRadius(0);
                _text.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text");
                _text.TextTrimming = TextTrimming.CharacterEllipsis;
                return;
            }
            string bgKey, fgKey;
            switch (_kind)
            {
                case "success": bgKey = "Brush.SuccessBg"; fgKey = "Brush.SuccessFg"; break;
                case "info": bgKey = "Brush.InfoBg"; fgKey = "Brush.InfoFg"; break;
                case "warning": bgKey = "Brush.WarningBg"; fgKey = "Brush.WarningFg"; break;
                case "danger": bgKey = "Brush.DangerBg"; fgKey = "Brush.DangerFg"; break;
                default: bgKey = "Brush.ChipBg"; fgKey = "Brush.TextMuted"; break;
            }
            SetResourceReference(BackgroundProperty, bgKey);
            _text.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
            CornerRadius = new CornerRadius(10);
            Padding = new Thickness(8, 2, 8, 2);
            _text.TextTrimming = TextTrimming.CharacterEllipsis;
        }

        protected override Size MeasureOverride(Size constraint)
        {
            string text = (Text ?? "").Trim();
            if (_kind == null || text.Length == 0 || double.IsInfinity(constraint.Width) || constraint.Width <= 0)
                return base.MeasureOverride(constraint);
            // 文本过长时退化为彩色省略文字（与旧版一致）
            var typeface = new Typeface(_text.FontFamily, _text.FontStyle, _text.FontWeight, _text.FontStretch);
            double dip = 1.0;
            try { dip = VisualTreeHelper.GetDpi(this).PixelsPerDip; } catch (Exception) { }
            var formatted = new FormattedText(text, System.Globalization.CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, typeface, _text.FontSize, Brushes.Black, dip);
            bool tooLong = formatted.WidthIncludingTrailingWhitespace + 18 > constraint.Width;
            if (tooLong)
            {
                Background = Brushes.Transparent;
                Padding = new Thickness(0);
            }
            else if (Background == Brushes.Transparent && _kind != null)
            {
                Padding = new Thickness(8, 2, 8, 2);
                string bgKey = _kind == "success" ? "Brush.SuccessBg" : _kind == "info" ? "Brush.InfoBg" : _kind == "warning" ? "Brush.WarningBg" : "Brush.DangerBg";
                SetResourceReference(BackgroundProperty, bgKey);
            }
            return base.MeasureOverride(constraint);
        }
    }
}
