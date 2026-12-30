using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Sakura.App.Controls
{
    /// <summary>表格长文本：按可用宽度做中间省略（保留开头与结尾），悬停显示完整内容。</summary>
    public sealed class MiddleEllipsisTextBlock : Grid
    {
        public static readonly DependencyProperty FullTextProperty = DependencyProperty.Register(
            nameof(FullText), typeof(string), typeof(MiddleEllipsisTextBlock),
            new PropertyMetadata("", OnFullTextChanged));

        public static readonly DependencyProperty ToolTipTextProperty = DependencyProperty.Register(
            nameof(ToolTipText), typeof(string), typeof(MiddleEllipsisTextBlock),
            new PropertyMetadata("", OnFullTextChanged));

        private readonly TextBlock _text = new TextBlock
        {
            TextTrimming = TextTrimming.None,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        private bool _updating;
        private double _lastWidth = -1;
        private string _lastFull = null;

        public MiddleEllipsisTextBlock()
        {
            VerticalAlignment = VerticalAlignment.Center;
            Children.Add(_text);
        }

        public string FullText
        {
            get => (string)GetValue(FullTextProperty);
            set => SetValue(FullTextProperty, value);
        }

        public string ToolTipText
        {
            get => (string)GetValue(ToolTipTextProperty);
            set => SetValue(ToolTipTextProperty, value);
        }

        /// <summary>当前显示的（可能已中间省略的）文本。</summary>
        public string Text => _text.Text;

        public double FontSize
        {
            get => _text.FontSize;
            set => _text.FontSize = value;
        }

        private static void OnFullTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            MiddleEllipsisTextBlock block = (MiddleEllipsisTextBlock)d;
            block._lastWidth = -1;
            double width = block.ActualWidth;
            if (width <= 0 && !double.IsNaN(block.Width) && block.Width > 0) width = block.Width;
            block.UpdateDisplay(width);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double width = !double.IsNaN(Width) && Width > 0 ? Width : availableSize.Width;
            if (width > 0 && !double.IsInfinity(width)) UpdateDisplay(width);
            Size constraint = width > 0 && !double.IsInfinity(width) ? new Size(width, availableSize.Height) : availableSize;
            return base.MeasureOverride(constraint);
        }

        protected override Size ArrangeOverride(Size arrangeSize)
        {
            if (arrangeSize.Width > 0) UpdateDisplay(arrangeSize.Width);
            return base.ArrangeOverride(arrangeSize);
        }

        private void UpdateDisplay(double width)
        {
            if (_updating) return;
            string full = FullText ?? "";
            string tip = ToolTipText;
            if (_lastFull == full && Math.Abs(width - _lastWidth) < 0.5) return;
            _updating = true;
            try
            {
                ToolTip = !string.IsNullOrEmpty(tip) ? tip : (full.Length == 0 ? null : full);
                if (width <= 0 || string.IsNullOrEmpty(full))
                {
                    _text.Text = full;
                    _lastFull = full;
                    _lastWidth = Math.Max(0, width);
                    return;
                }
                double pixelsPerDip = 1.0;
                try { pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip; } catch (Exception) { }
                var typeface = new Typeface(_text.FontFamily, _text.FontStyle, _text.FontWeight, _text.FontStretch);
                double fullWidth = MeasureWidth(full, typeface, pixelsPerDip);
                if (fullWidth <= width + 0.5)
                {
                    _text.Text = full;
                    _lastFull = full;
                    _lastWidth = width;
                    return;
                }
                if (width < MeasureWidth("…", typeface, pixelsPerDip))
                {
                    _text.Text = "…";
                    _lastFull = full;
                    _lastWidth = width;
                    return;
                }
                int low = 0, high = full.Length - 1, best = 0;
                while (low <= high)
                {
                    int mid = (low + high) / 2;
                    int prefixLen = Math.Max(1, (int)Math.Round(mid * 0.58));
                    int suffixLen = Math.Max(0, mid - prefixLen);
                    string candidate = full.Substring(0, prefixLen) + "…" + (suffixLen > 0 ? full.Substring(full.Length - suffixLen) : "");
                    if (MeasureWidth(candidate, typeface, pixelsPerDip) <= width + 0.5)
                    {
                        best = mid;
                        low = mid + 1;
                    }
                    else
                    {
                        high = mid - 1;
                    }
                }
                if (best <= 1)
                {
                    _text.Text = "…";
                }
                else
                {
                    int keepPrefix = Math.Max(1, (int)Math.Round(best * 0.58));
                    int keepSuffix = Math.Max(0, best - keepPrefix);
                    keepSuffix = Math.Min(keepSuffix, full.Length - keepPrefix);
                    _text.Text = full.Substring(0, keepPrefix) + "…" + (keepSuffix > 0 ? full.Substring(full.Length - keepSuffix) : "");
                }
                _lastFull = full;
                _lastWidth = width;
            }
            finally
            {
                _updating = false;
            }
        }

        private double MeasureWidth(string text, Typeface typeface, double pixelsPerDip)
        {
            var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                typeface, _text.FontSize, Brushes.Black, pixelsPerDip);
            return formatted.WidthIncludingTrailingWhitespace;
        }
    }
}
