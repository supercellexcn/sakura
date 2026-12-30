using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Sakura.App.Pages;

namespace Sakura.App.Controls
{
    /// <summary>浏览器式圆角标签：点击激活、× 关闭、按住拖动可重排。</summary>
    public sealed class TabChip : Border
    {
        public const string DragFormat = "SakuraTabKey";

        private readonly TextBlock _title;
        private readonly Button _close;
        private Point _dragStart;
        private bool _pressed;
        private bool _active;

        public PageSpec Spec { get; }
        public string PageKey => Spec.Key;

        public event Action<TabChip> ActivateRequested;
        public event Action<TabChip> CloseRequested;

        public TabChip(PageSpec spec)
        {
            Spec = spec;
            Height = 30;
            Padding = new Thickness(11, 0, 5, 0);
            Margin = new Thickness(0, 0, 6, 4);
            VerticalAlignment = VerticalAlignment.Bottom;
            CornerRadius = new CornerRadius(9);
            BorderThickness = new Thickness(1);
            Cursor = Cursors.Hand;
            ToolTip = spec.Subtitle;
            AllowDrop = false;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _title = new TextBlock
            {
                Text = spec.Title,
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            _title.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text");
            Grid.SetColumn(_title, 0);
            grid.Children.Add(_title);

            _close = new Button
            {
                Width = 18,
                Height = 18,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                Tag = "close",
                Focusable = false,
                ToolTip = "关闭标签"
            };
            _close.SetResourceReference(StyleProperty, "Button.Icon");
            var glyph = new TextBlock
            {
                Text = "\uE8BB",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            glyph.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
            _close.Content = glyph;
            _close.Click += (s, e) =>
            {
                e.Handled = true;
                CloseRequested?.Invoke(this);
            };
            Grid.SetColumn(_close, 1);
            grid.Children.Add(_close);
            Child = grid;

            MouseLeftButtonDown += OnMouseLeftButtonDown;
            MouseMove += OnMouseMove;
            MouseLeftButtonUp += (s, e) => { _pressed = false; if (IsMouseCaptured) ReleaseMouseCapture(); };
            MouseEnter += (s, e) => { if (!_active) SetResourceReference(BackgroundProperty, "Brush.Hover"); };
            MouseLeave += (s, e) => { if (!_active) Background = Brushes.Transparent; };
            SetActive(false);
        }

        public void SetActive(bool active)
        {
            _active = active;
            if (active)
            {
                SetResourceReference(BackgroundProperty, "Brush.Card");
                SetResourceReference(BorderBrushProperty, "Brush.Accent");
                _title.FontWeight = FontWeights.SemiBold;
            }
            else
            {
                Background = Brushes.Transparent;
                SetResourceReference(BorderBrushProperty, "Brush.CardBorder");
                _title.FontWeight = FontWeights.Normal;
            }
        }

        private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _pressed = true;
            _dragStart = e.GetPosition(this);
            CaptureMouse();
            ActivateRequested?.Invoke(this);
            e.Handled = true;
        }

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (!_pressed || e.LeftButton != MouseButtonState.Pressed) return;
            Point now = e.GetPosition(this);
            if (Math.Abs(now.X - _dragStart.X) < 7 && Math.Abs(now.Y - _dragStart.Y) < 7) return;
            _pressed = false;
            ReleaseMouseCapture();
            var data = new DataObject(DragFormat, PageKey);
            DragDrop.DoDragDrop(this, data, DragDropEffects.Move);
        }
    }
}
