using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sakura.App.Controls;
using Sakura.App.Pages;
using Sakura.App.Services;

namespace Sakura.App
{
    /// <summary>整组图片对比窗口：所有视图共享缩放倍率与平移偏移，支持同步拖动、滚轮缩放与全屏。</summary>
    public sealed class ImageViewerWindow : Window
    {
        private const double MinFactor = 0.5;
        private const double MaxFactor = 4.0;
        private const int MaxDecodeEdge = 6000;

        private sealed class ImagePane : FrameworkElement
        {
            private readonly BitmapSource _bitmap;
            private double _factor = 1.0;
            private double _offsetX, _offsetY;
            private bool _dragging;
            private Point _last;

            public event Action<double, double> Panned;
            public event Action<double> ZoomRequested;
            public event Action FitRequested;

            public ImagePane(BitmapSource bitmap)
            {
                _bitmap = bitmap;
                ClipToBounds = true;
                Focusable = false;
                Cursor = Cursors.Hand;
                RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
            }

            public void SetTransform(double factor, double offsetX, double offsetY)
            {
                _factor = factor;
                _offsetX = offsetX;
                _offsetY = offsetY;
                InvalidateVisual();
            }

            private double BaseScale()
            {
                if (_bitmap == null || _bitmap.PixelWidth <= 0 || _bitmap.PixelHeight <= 0) return 1.0;
                double w = Math.Max(1.0, ActualWidth - 16.0);
                double h = Math.Max(1.0, ActualHeight - 16.0);
                double scale = Math.Min(w / _bitmap.PixelWidth, h / _bitmap.PixelHeight);
                return Math.Max(0.01, Math.Min(20.0, scale));
            }

            protected override void OnRender(DrawingContext dc)
            {
                double w = ActualWidth, h = ActualHeight;
                if (w <= 0 || h <= 0) return;
                if (_bitmap == null)
                {
                    var text = new FormattedText("无法加载图片", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        new Typeface("Microsoft YaHei UI"), 13, Brushes.Gray, 1.0);
                    dc.DrawText(text, new Point(Math.Max(0, (w - text.Width) / 2), Math.Max(0, (h - text.Height) / 2)));
                    return;
                }
                double scale = BaseScale() * _factor;
                double dw = _bitmap.PixelWidth * scale;
                double dh = _bitmap.PixelHeight * scale;
                double x = w / 2.0 + _offsetX - dw / 2.0;
                double y = h / 2.0 + _offsetY - dh / 2.0;
                dc.DrawImage(_bitmap, new Rect(x, y, dw, dh));
            }

            protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
            {
                base.OnMouseLeftButtonDown(e);
                if (e.ClickCount == 2)
                {
                    FitRequested?.Invoke();
                    e.Handled = true;
                    return;
                }
                _dragging = true;
                _last = e.GetPosition(this);
                CaptureMouse();
                Cursor = Cursors.SizeAll;
                e.Handled = true;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (!_dragging) return;
                Point now = e.GetPosition(this);
                Panned?.Invoke(now.X - _last.X, now.Y - _last.Y);
                _last = now;
            }

            protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
            {
                base.OnMouseLeftButtonUp(e);
                if (!_dragging) return;
                _dragging = false;
                ReleaseMouseCapture();
                Cursor = Cursors.Hand;
            }

            protected override void OnMouseWheel(MouseWheelEventArgs e)
            {
                base.OnMouseWheel(e);
                ZoomRequested?.Invoke(e.Delta > 0 ? 1.25 : 1.0 / 1.25);
                e.Handled = true;
            }
        }

        private readonly WindowKit.Shell _shell;
        private readonly List<ImagePane> _views = new List<ImagePane>();
        private readonly TextBlock _zoomValue;
        private readonly Slider _slider;
        private readonly Button _fullButton;
        private double _factor = 1.0;
        private double _offsetX, _offsetY;
        private bool _syncing;
        private bool _fullscreen;
        private WindowState _prevState = WindowState.Normal;
        private Rect _prevBounds;

        public ImageViewerWindow(IList<string> paths, IList<string> roles = null, IList<BitmapSource> fallbacks = null)
        {
            List<string> pathList = paths != null ? paths.ToList() : new List<string>();
            var roleList = roles != null ? roles.ToList() : Enumerable.Repeat("图片", pathList.Count).ToList();
            string title = $"图片对比 · 共 {pathList.Count} 张 — sakura";
            Title = title;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            double sw = SystemParameters.WorkArea.Width;
            double sh = SystemParameters.WorkArea.Height;
            Width = Math.Max(1000, sw * 0.9);
            Height = Math.Max(680, sh * 0.9);
            MinWidth = 1000;
            MinHeight = 680;
            _shell = WindowKit.Attach(this, title, Close);
            try { Icon = BitmapFrame.Create(new Uri("pack://application:,,,/sakura;component/Assets/sakura.ico")); } catch { }

            var root = new Grid { Margin = new Thickness(14, 12, 14, 12) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var heading = PageKit.Text($"本组共 {pathList.Count} 张图片，缩放与拖动同步，便于逐处对比", 14, true);
            heading.Margin = new Thickness(0, 0, 0, 8);
            root.Children.Add(heading);

            var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int rows = Math.Max(1, (pathList.Count + 1) / 2);
            for (int r = 0; r < rows; r++) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            if (pathList.Count == 0)
            {
                var empty = PageKit.Text("没有可显示的图片。", 13, false, "Brush.TextMuted");
                empty.HorizontalAlignment = HorizontalAlignment.Center;
                empty.VerticalAlignment = VerticalAlignment.Center;
                grid.Children.Add(empty);
            }
            for (int index = 0; index < pathList.Count; index++)
            {
                string path = pathList[index];
                BitmapSource loaded = ImageLoader.LoadThumbnail(path, MaxDecodeEdge);
                if (loaded == null && fallbacks != null && index < fallbacks.Count) loaded = fallbacks[index];
                var pane = new ImagePane(loaded) { MinHeight = 200, MinWidth = 260 };
                pane.Panned += (dx, dy) => { _offsetX += dx; _offsetY += dy; Apply(); };
                pane.ZoomRequested += multiplier => SetFactor(_factor * multiplier);
                pane.FitRequested += Fit;
                _views.Add(pane);

                var holder = new Border { CornerRadius = (CornerRadius)Application.Current.FindResource("Radius.Control"), ClipToBounds = true, Child = pane };
                holder.SetResourceReference(Border.BackgroundProperty, "Brush.InputBg");
                holder.SetResourceReference(Border.BorderBrushProperty, "Brush.InputBorder");
                holder.BorderThickness = new Thickness(1);
                Grid.SetRow(holder, 0); // 占位，随后加到 cell

                var cell = new Grid { Margin = new Thickness(index % 2 == 0 ? 0 : 5, index / 2 == 0 ? 0 : 5, index % 2 == 0 ? 5 : 0, 0) };
                cell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                cell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                cell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                cell.Children.Add(holder);
                string role = index < roleList.Count ? roleList[index] : "图片";
                var roleLabel = PageKit.Text(role, 12, false, "Brush.TextMuted");
                roleLabel.Margin = new Thickness(0, 4, 0, 0);
                Grid.SetRow(roleLabel, 1);
                cell.Children.Add(roleLabel);
                var pathLabel = new TextBlock
                {
                    Text = path, TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0), ToolTip = path
                };
                pathLabel.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
                Grid.SetRow(pathLabel, 2);
                cell.Children.Add(pathLabel);
                Grid.SetRow(cell, index / 2);
                Grid.SetColumn(cell, (index % 2) * 2);
                grid.Children.Add(cell);
            }
            Grid.SetRow(grid, 1);
            root.Children.Add(grid);

            var tools = new Grid();
            tools.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tools.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tools.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var zoomPanel = new StackPanel { Orientation = Orientation.Horizontal };
            var zoomLabel = PageKit.Caption("缩放");
            zoomLabel.VerticalAlignment = VerticalAlignment.Center;
            zoomLabel.Margin = new Thickness(0, 0, 10, 0);
            zoomPanel.Children.Add(zoomLabel);
            Button smaller = PageKit.Secondary("缩小", (s, e) => SetFactor(_factor / 1.25), 72);
            smaller.Margin = new Thickness(0, 0, 8, 0);
            zoomPanel.Children.Add(smaller);
            _slider = new Slider { Minimum = 50, Maximum = 400, Value = 100, Width = 240, VerticalAlignment = VerticalAlignment.Center, SmallChange = 5, LargeChange = 25 };
            _slider.Margin = new Thickness(0, 0, 8, 0);
            _slider.ValueChanged += (s, e) => { if (_syncing) return; SetFactor(e.NewValue / 100.0); };
            zoomPanel.Children.Add(_slider);
            Button larger = PageKit.Secondary("放大", (s, e) => SetFactor(_factor * 1.25), 72);
            larger.Margin = new Thickness(0, 0, 10, 0);
            zoomPanel.Children.Add(larger);
            _zoomValue = PageKit.Text("100%", 12.5, true);
            _zoomValue.Width = 58;
            _zoomValue.TextAlignment = TextAlignment.Center;
            _zoomValue.VerticalAlignment = VerticalAlignment.Center;
            zoomPanel.Children.Add(_zoomValue);
            tools.Children.Add(zoomPanel);

            var rightButtons = new StackPanel { Orientation = Orientation.Horizontal };
            Button fitButton = PageKit.Secondary("适应窗口", (s, e) => Fit(), 84, 0);
            _fullButton = PageKit.Secondary("全屏", (s, e) => ToggleFullscreen(), 72, 8);
            Button closeButton = PageKit.Secondary("关闭", (s, e) => Close(), 64, 8);
            fitButton.Margin = new Thickness(0, 0, 8, 0);
            rightButtons.Children.Add(fitButton);
            rightButtons.Children.Add(_fullButton);
            rightButtons.Children.Add(closeButton);
            Grid.SetColumn(rightButtons, 2);
            tools.Children.Add(rightButtons);
            Grid.SetRow(tools, 2);
            root.Children.Add(tools);

            var hint = PageKit.Caption("拖动任意一张，其余图片同步移动 · 滚轮 / 滑杆同步缩放 · 双击回到适应窗口 · F11 全屏 · Esc 退出全屏或关闭");
            hint.Margin = new Thickness(0, 8, 0, 0);
            Grid.SetRow(hint, 3);
            root.Children.Add(hint);

            _shell.Body.Children.Add(root);
            PreviewKeyDown += OnPreviewKeyDown;
        }

        protected override void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);
            Fit();
        }

        private void Apply()
        {
            foreach (ImagePane view in _views) view.SetTransform(_factor, _offsetX, _offsetY);
            int percent = Math.Max(50, Math.Min(400, (int)Math.Round(_factor * 100.0)));
            _zoomValue.Text = percent.ToString(CultureInfo.InvariantCulture) + "%";
            _syncing = true;
            _slider.Value = percent;
            _syncing = false;
        }

        private void SetFactor(double factor)
        {
            factor = Math.Max(MinFactor, Math.Min(MaxFactor, factor));
            double ratio = factor / Math.Max(_factor, 1e-6);
            _offsetX *= ratio;
            _offsetY *= ratio;
            _factor = factor;
            Apply();
        }

        private void Fit()
        {
            _factor = 1.0;
            _offsetX = 0.0;
            _offsetY = 0.0;
            Apply();
        }

        private void ToggleFullscreen()
        {
            _fullscreen = !_fullscreen;
            _shell.TitleBar.Visibility = _fullscreen ? Visibility.Collapsed : Visibility.Visible;
            _shell.TitleRow.Height = _fullscreen ? new GridLength(0) : new GridLength(40);
            _fullButton.Content = _fullscreen ? "退出全屏" : "全屏";
            if (_fullscreen)
            {
                _prevState = WindowState;
                _prevBounds = WindowState == WindowState.Normal
                    ? new Rect(Left, Top, Width, Height)
                    : RestoreBounds;
                WindowState = WindowState.Maximized;
            }
            else
            {
                WindowState = WindowState.Normal;
                if (_prevState == WindowState.Maximized)
                {
                    WindowState = WindowState.Maximized;
                }
                else if (!_prevBounds.IsEmpty && _prevBounds.Width > 0)
                {
                    Left = _prevBounds.Left; Top = _prevBounds.Top;
                    Width = _prevBounds.Width; Height = _prevBounds.Height;
                }
            }
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F11)
            {
                ToggleFullscreen();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                if (_fullscreen) ToggleFullscreen();
                else Close();
                e.Handled = true;
            }
        }

        // ===================== 供界面冒烟测试查询的状态 =====================
        internal int ViewCount => _views.Count;
        internal double Factor => _factor;
        internal bool IsFullscreen => _fullscreen;
        internal void TestZoom(double multiplier) => SetFactor(_factor * multiplier);
        internal void TestFit() => Fit();
        internal void TestToggleFullscreen() => ToggleFullscreen();
    }
}
