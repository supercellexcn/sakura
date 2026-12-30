using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;

namespace Sakura.App.Controls
{
    /// <summary>独立工具窗口的自绘外壳：无边框 + 可拖动缩放 + 与主窗口一致的圆角标题栏样式。</summary>
    internal static class WindowKit
    {
        public sealed class Shell
        {
            public Grid Root;
            public Border TitleBar;
            public RowDefinition TitleRow;
            public Grid Body;
            public Button CloseButton;
            public Button MaximizeButton;
            public TextBlock MaximizeGlyph;
        }

        public static Shell Attach(Window window, string title, Action onClose = null, bool resizable = true)
        {
            window.Title = title;
            window.WindowStyle = WindowStyle.None;
            window.ResizeMode = resizable ? ResizeMode.CanResize : ResizeMode.NoResize;
            window.SetResourceReference(Control.BackgroundProperty, "Brush.Window");
            window.UseLayoutRounding = true;
            window.SnapsToDevicePixels = true;
            window.FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI, Microsoft YaHei");
            window.FontSize = 13;
            TextOptions.SetTextFormattingMode(window, TextFormattingMode.Display);
            WindowChrome.SetWindowChrome(window, new WindowChrome
            {
                CaptionHeight = 40,
                ResizeBorderThickness = new Thickness(resizable ? 6 : 0),
                GlassFrameThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0),
                UseAeroCaptionButtons = false
            });

            var root = new Grid { ClipToBounds = true };
            var titleRow = new RowDefinition { Height = new GridLength(40) };
            root.RowDefinitions.Add(titleRow);
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var titleBar = new Border { BorderThickness = new Thickness(0, 0, 0, 1) };
            titleBar.SetResourceReference(Border.BackgroundProperty, "Brush.TitleBar");
            titleBar.SetResourceReference(Border.BorderBrushProperty, "Brush.Divider");
            var bar = new Grid();
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var icon = new Image
            {
                Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/sakura;component/Assets/sakura.png")),
                Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
            var titleText = new TextBlock
            {
                Text = title, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                FontSize = 13.5, FontWeight = FontWeights.SemiBold
            };
            titleText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text");
            left.Children.Add(icon);
            left.Children.Add(titleText);
            bar.Children.Add(left);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            Button minimize = MakeButton("Button.Window", "\uE921", "最小化", (s, e) => window.WindowState = WindowState.Minimized);
            Button maximize = MakeButton("Button.Window", "\uE922", "最大化", (s, e) => ToggleMaximize(window));
            Button close = MakeButton("Button.WindowClose", "\uE8BB", "关闭", (s, e) => { if (onClose != null) onClose(); else window.Close(); });
            buttons.Children.Add(minimize);
            buttons.Children.Add(maximize);
            buttons.Children.Add(close);
            if (!resizable)
            {
                minimize.Visibility = Visibility.Collapsed;
                maximize.Visibility = Visibility.Collapsed;
            }
            Grid.SetColumn(buttons, 2);
            bar.Children.Add(buttons);
            titleBar.Child = bar;
            root.Children.Add(titleBar);

            var body = new Grid();
            Grid.SetRow(body, 1);
            root.Children.Add(body);
            window.Content = root;

            TextBlock maximizeGlyph = (TextBlock)maximize.Content;
            window.StateChanged += (s, e) =>
            {
                if (maximizeGlyph != null)
                    maximizeGlyph.Text = window.WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
            };
            return new Shell
            {
                Root = root, TitleBar = titleBar, TitleRow = titleRow, Body = body,
                CloseButton = close, MaximizeButton = maximize, MaximizeGlyph = maximizeGlyph
            };
        }

        private static Button MakeButton(string styleKey, string glyph, string tooltip, RoutedEventHandler click)
        {
            var button = new Button
            {
                Style = Application.Current.TryFindResource(styleKey) as Style,
                ToolTip = tooltip,
                Focusable = false,
                Content = new TextBlock
                {
                    Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 10,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            };
            button.SetResourceReference(Control.ForegroundProperty, "Brush.TextMuted");
            button.Click += click;
            WindowChrome.SetIsHitTestVisibleInChrome(button, true);
            return button;
        }

        public static void ToggleMaximize(Window window)
        {
            window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
    }
}
