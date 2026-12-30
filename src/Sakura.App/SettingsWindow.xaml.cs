using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Sakura.App.Controls;
using Sakura.App.Dialogs;
using Sakura.App.Pages;
using Sakura.App.Services;
using Sakura.Core.FileOps;
using Sakura.Core.Themes;
using Sakura.Platform;

namespace Sakura.App
{
    /// <summary>非模态设置窗口：修改立即生效并保存到 JSON 配置。</summary>
    public partial class SettingsWindow : Window
    {
        private static readonly string[][] NavSections =
        {
            new[] { "外观", "palette", "appearance" },
            new[] { "背景", "imagefile", "background" },
            new[] { "透明度", "opacity", "opacity" },
            new[] { "日志", "log", "log" },
            new[] { "FFmpeg", "tool", "ffmpeg" },
            new[] { "退出确认", "power", "exit" }
        };

        private static readonly string[][] AccentPresets =
        {
            new[] { "默认", "" }, new[] { "樱红", "#B8326A" }, new[] { "靛蓝", "#4F6FE0" },
            new[] { "青绿", "#0F6E56" }, new[] { "琥珀", "#BA7517" }, new[] { "紫罗兰", "#7F77DD" }
        };

        private sealed class AccentSwatch
        {
            public string Color;
            public Border Ring;
            public Border Fill;
            public TextBlock Label;
        }

        private readonly ThemeManager _manager;
        private readonly AppServices _services;
        private bool _loading = true;
        private bool _syncingSliders;

        private readonly Dictionary<string, ThemeCard> _themeCards = new Dictionary<string, ThemeCard>(StringComparer.Ordinal);
        private readonly List<AccentSwatch> _accentSwatches = new List<AccentSwatch>();
        private readonly Dictionary<string, FrameworkElement> _sections = new Dictionary<string, FrameworkElement>(StringComparer.Ordinal);
        private readonly Dictionary<string, RadioButton> _navButtons = new Dictionary<string, RadioButton>(StringComparer.Ordinal);

        private readonly DispatcherTimer _blurTimer;
        private readonly DispatcherTimer _contentTimer;
        private readonly DispatcherTimer _controlTimer;

        public SettingsWindow(ThemeManager manager, AppServices services)
        {
            _manager = manager;
            _services = services;
            InitializeComponent();

            _blurTimer = MakeTimer(() => _manager.SetBlurRadius((int)Math.Round(BlurSlider.Value)));
            _contentTimer = MakeTimer(() => _manager.SetContentOpacity((int)Math.Round(ContentOpacitySlider.Value)));
            _controlTimer = MakeTimer(() => _manager.SetControlOpacity((int)Math.Round(ControlOpacitySlider.Value)));

            _sections["appearance"] = SectionAppearance;
            _sections["background"] = SectionBackground;
            _sections["opacity"] = SectionOpacity;
            _sections["log"] = SectionLog;
            _sections["ffmpeg"] = SectionFfmpeg;
            _sections["exit"] = SectionExit;

            BuildNav();
            BuildThemeCards();
            BuildAccents();
            LoadState();

            _manager.Changed += Manager_Changed;
            _manager.OpacityChanged += Manager_OpacityChanged;
            _manager.BackgroundChanged += Manager_BackgroundChanged;
            Closed += OnClosedHandler;
        }

        private static DispatcherTimer MakeTimer(Action action)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(240) };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                action();
            };
            return timer;
        }

        private void OnClosedHandler(object sender, EventArgs e)
        {
            _blurTimer.Stop();
            _contentTimer.Stop();
            _controlTimer.Stop();
            _manager.Changed -= Manager_Changed;
            _manager.OpacityChanged -= Manager_OpacityChanged;
            _manager.BackgroundChanged -= Manager_BackgroundChanged;
        }

        // ---------------- 构建导航 / 主题卡 / 强调色 ----------------
        private void BuildNav()
        {
            foreach (string[] item in NavSections)
            {
                string key = item[2];
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                content.Children.Add(Icons.Make(item[1], 15, null));
                content.Children.Add(new TextBlock { Text = item[0], Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
                var button = new RadioButton
                {
                    Content = content,
                    GroupName = "settingsNav",
                    Tag = key,
                    Style = (Style)FindResource("SettingsNav")
                };
                button.Checked += (s, e) => ScrollToSection((string)button.Tag);
                _navButtons[key] = button;
                NavPanel.Children.Add(button);
            }
        }

        private ThemePalette PreviewTheme(string key)
        {
            return string.IsNullOrEmpty(_manager.Accent) ? ThemeCatalog.Get(key) : ThemeCatalog.Derive(key, _manager.Accent);
        }

        private void BuildThemeCards()
        {
            foreach (string key in ThemeCatalog.Keys)
            {
                var card = new ThemeCard { GroupName = "themeCards", Tag = key, Theme = PreviewTheme(key) };
                card.Checked += (s, e) =>
                {
                    if (_loading) return;
                    _manager.SetTheme((string)card.Tag);
                };
                _themeCards[key] = card;
                ThemeCardsPanel.Children.Add(card);
            }
        }

        private void BuildAccents()
        {
            foreach (string[] preset in AccentPresets)
            {
                string name = preset[0], color = preset[1];
                var fill = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Margin = new Thickness(5) };
                var ring = new Border
                {
                    Width = 34,
                    Height = 34,
                    CornerRadius = new CornerRadius(17),
                    BorderThickness = new Thickness(1),
                    Child = fill
                };
                var label = new TextBlock { Text = name, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
                var stack = new StackPanel();
                stack.Children.Add(ring);
                stack.Children.Add(label);
                var button = new Button
                {
                    Content = stack,
                    Tag = color,
                    Style = (Style)FindResource("Button.Ghost"),
                    Padding = new Thickness(6, 4, 6, 4),
                    MinWidth = 54,
                    Focusable = true,
                    ToolTip = name == "默认" ? "使用主题默认强调色" : name
                };
                button.Click += (s, e) =>
                {
                    if (_loading) return;
                    _manager.SetAccent((string)button.Tag);
                };
                _accentSwatches.Add(new AccentSwatch { Color = color, Ring = ring, Fill = fill, Label = label });
                AccentPanel.Children.Add(button);
            }
        }

        // ---------------- 状态同步 ----------------
        private void LoadState()
        {
            _loading = true;
            FollowSystemCheck.IsChecked = _manager.FollowSystem;
            PlatformEffectsCheck.IsChecked = _manager.PlatformEffects;
            BlurSlider.Value = _manager.BlurRadius;
            BlurValueText.Text = _manager.BlurRadius + " px";
            ContentOpacitySlider.Value = _manager.ContentOpacity;
            ContentOpacityText.Text = _manager.ContentOpacity + "%";
            ControlOpacitySlider.IsEnabled = !_manager.ControlLinked;
            ControlOpacitySlider.Value = _manager.ControlOpacity;
            ControlOpacityText.Text = _manager.ControlOpacity + "%";
            ControlLinkedCheck.IsChecked = _manager.ControlLinked;
            ConfirmExitCheck.IsChecked = _services.ConfirmExit;
            LogDirBox.Text = _services.LogDirectory;
            LogDirHint.Text = "默认目录：" + _services.DefaultLogDirectory;
            FfmpegBox.Text = _services.FfmpegPath;
            FfmpegStatusText.Text = _services.FfmpegStatusText();
            BackgroundPathBox.Text = string.IsNullOrEmpty(_manager.BackgroundPath) ? "未设置" : _manager.BackgroundPath;
            RefreshBackgroundPreview();
            _loading = false;

            RefreshThemeCards();
            RefreshAccents();
            UpdateSystemStatus();
            if (_navButtons.ContainsKey("appearance")) _navButtons["appearance"].IsChecked = true;
        }

        private void RefreshThemeCards()
        {
            bool old = _loading;
            _loading = true;
            foreach (var pair in _themeCards)
            {
                pair.Value.Theme = PreviewTheme(pair.Key);
                pair.Value.IsChecked = pair.Key == _manager.Theme.Key;
            }
            _loading = old;
        }

        private void RefreshAccents()
        {
            string defaultAccent = PreviewTheme(_manager.Theme.Key).Accent;
            Application app = Application.Current;
            foreach (AccentSwatch swatch in _accentSwatches)
            {
                bool selected = string.Equals(swatch.Color, _manager.Accent, StringComparison.OrdinalIgnoreCase);
                swatch.Ring.SetResourceReference(Border.BorderBrushProperty, selected ? "Brush.Accent" : "Brush.CardBorder");
                swatch.Ring.BorderThickness = new Thickness(selected ? 2 : 1);
                string fillColor = string.IsNullOrEmpty(swatch.Color) ? defaultAccent : swatch.Color;
                swatch.Fill.Background = new SolidColorBrush(ThemeManager.ParseColor(fillColor));
                if (selected) swatch.Label.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text");
                else swatch.Label.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
                swatch.Label.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        private void UpdateSystemStatus()
        {
            string dwm = _manager.PlatformEffects
                ? (_manager.MicaActive ? "DWM Mica 属性已接受，圆角已请求" : "DWM 平台属性不可用或已回退")
                : "已关闭，使用系统标题栏";
            SystemStatusText.Text = "平台效果：" + dwm + " · 高对比度：" + (_manager.HighContrast ? "开启" : "关闭");
        }

        private void Manager_Changed()
        {
            RefreshThemeCards();
            RefreshAccents();
            UpdateSystemStatus();
            BackgroundPathBox.Text = string.IsNullOrEmpty(_manager.BackgroundPath) ? "未设置" : _manager.BackgroundPath;
            RefreshBackgroundPreview();
            bool old = _loading;
            _loading = true;
            FollowSystemCheck.IsChecked = _manager.FollowSystem;
            PlatformEffectsCheck.IsChecked = _manager.PlatformEffects;
            _loading = old;
        }

        private void Manager_OpacityChanged()
        {
            _syncingSliders = true;
            try
            {
                ContentOpacitySlider.IsEnabled = true;
                ContentOpacitySlider.Value = _manager.ContentOpacity;
                ContentOpacityText.Text = _manager.ContentOpacity + "%";
                ControlOpacitySlider.IsEnabled = !_manager.ControlLinked;
                ControlOpacitySlider.Value = _manager.ControlOpacity;
                ControlOpacityText.Text = _manager.ControlOpacity + "%";
            }
            finally
            {
                _syncingSliders = false;
            }
        }

        private void Manager_BackgroundChanged()
        {
            BackgroundPathBox.Text = string.IsNullOrEmpty(_manager.BackgroundPath) ? "未设置" : _manager.BackgroundPath;
            RefreshBackgroundPreview();
        }

        private void RefreshBackgroundPreview()
        {
            if (BackgroundPreviewImage == null) return;
            string path = _manager.BackgroundPath;
            if (string.IsNullOrEmpty(path) || !Fs.FileExists(path))
            {
                BackgroundPreviewImage.Source = null;
                BackgroundPreviewPlaceholder.Text = "无背景";
                BackgroundPreviewPlaceholder.Visibility = Visibility.Visible;
                return;
            }
            try
            {
                var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bitmap.CreateOptions = System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile;
                bitmap.UriSource = new Uri(path, UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();
                BackgroundPreviewImage.Source = bitmap;
                BackgroundPreviewPlaceholder.Visibility = Visibility.Collapsed;
            }
            catch (Exception)
            {
                BackgroundPreviewImage.Source = null;
                BackgroundPreviewPlaceholder.Text = "无法预览";
                BackgroundPreviewPlaceholder.Visibility = Visibility.Visible;
            }
        }

        // ---------------- 分区定位 ----------------
        private void ScrollToSection(string key)
        {
            if (_sections.TryGetValue(key, out FrameworkElement element)) element.BringIntoView();
        }

        public void FocusSection(string section)
        {
            string key = string.IsNullOrEmpty(section) ? "appearance" : section;
            if (!_sections.ContainsKey(key)) key = "appearance";
            foreach (var pair in _navButtons)
            {
                if (pair.Key == key)
                {
                    if (pair.Value.IsChecked != true) pair.Value.IsChecked = true;
                    else ScrollToSection(key);
                }
            }
            if (key == "ffmpeg")
            {
                FfmpegBox.Focus();
                Keyboard.Focus(FfmpegBox);
                FfmpegBox.SelectAll();
            }
        }

        public void ResetScroll()
        {
            foreach (var pair in _navButtons)
            {
                if (pair.Key == "appearance")
                {
                    if (pair.Value.IsChecked != true) pair.Value.IsChecked = true;
                    else ScrollToSection("appearance");
                }
            }
            Scroll.ScrollToTop();
        }

        // ---------------- 外观 ----------------
        private void FollowSystem_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            _manager.SetFollowSystem(FollowSystemCheck.IsChecked == true);
        }

        private void PlatformEffects_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            _manager.SetPlatformEffects(PlatformEffectsCheck.IsChecked == true);
            UpdateSystemStatus();
        }

        // ---------------- 背景与滑块 ----------------
        private void BlurSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (BlurValueText == null) return;
            int value = (int)Math.Round(e.NewValue);
            BlurValueText.Text = value + " px";
            if (_loading || _syncingSliders) return;
            _blurTimer.Stop();
            _blurTimer.Start();
        }

        private void ContentOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (ContentOpacityText == null) return;
            int value = (int)Math.Round(e.NewValue);
            ContentOpacityText.Text = value + "%";
            if (_loading || _syncingSliders) return;
            _contentTimer.Stop();
            _contentTimer.Start();
        }

        private void ControlOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (ControlOpacityText == null) return;
            int value = (int)Math.Round(e.NewValue);
            ControlOpacityText.Text = value + "%";
            if (_loading || _syncingSliders || _manager.ControlLinked) return;
            _controlTimer.Stop();
            _controlTimer.Start();
        }

        private void ControlLinked_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            _manager.SetControlLinked(ControlLinkedCheck.IsChecked == true);
        }

        private void PickBackground_Click(object sender, RoutedEventArgs e)
        {
            string path = NativeFileDialog.PickFile(this, "选择背景图片", new[]
            {
                new NativeFileDialog.Filter("图片文件", "*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.tif;*.tiff"),
                new NativeFileDialog.Filter("所有文件", "*.*")
            });
            if (string.IsNullOrEmpty(path)) return;
            if (!_manager.SetBackground(path))
                MessageDialog.Warn(this, "无法使用该图片", "图片无法读取，或格式不受支持。");
        }

        private void ClearBackground_Click(object sender, RoutedEventArgs e)
        {
            _manager.ClearBackground();
        }

        // ---------------- 日志 / FFmpeg / 退出确认 ----------------
        private void CommitLogDirectory()
        {
            string value = (LogDirBox.Text ?? "").Trim();
            if (value.Length > 0 && string.Equals(value, _services.DefaultLogDirectory, StringComparison.OrdinalIgnoreCase))
                value = "";
            _services.SetLogDirectory(value);
            LogDirBox.Text = _services.LogDirectory;
        }

        private void LogDirBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            CommitLogDirectory();
        }

        private void BrowseLogDir_Click(object sender, RoutedEventArgs e)
        {
            string path = NativeFileDialog.PickFolder(this, "选择日志目录");
            if (string.IsNullOrEmpty(path)) return;
            LogDirBox.Text = path;
            CommitLogDirectory();
        }

        private void ResetLogDir_Click(object sender, RoutedEventArgs e)
        {
            LogDirBox.Text = "";
            CommitLogDirectory();
        }

        private void OpenLogDir_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string dir = _services.LogDirectory;
                Fs.CreateDirectory(dir);
                ExplorerHelper.OpenFolder(dir);
            }
            catch (Exception ex) { MessageDialog.Warn(this, "无法打开日志目录", ex.Message); }
        }

        private void CommitFfmpegPath()
        {
            _services.SetFfmpegPath(FfmpegBox.Text ?? "");
            FfmpegBox.Text = _services.FfmpegPath;
            FfmpegStatusText.Text = _services.FfmpegStatusText();
        }

        private void FfmpegBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            CommitFfmpegPath();
        }

        private void BrowseFfmpeg_Click(object sender, RoutedEventArgs e)
        {
            string path = NativeFileDialog.PickFile(this, "选择 ffmpeg.exe", new[]
            {
                new NativeFileDialog.Filter("FFmpeg (ffmpeg.exe)", "ffmpeg.exe"),
                new NativeFileDialog.Filter("可执行文件 (*.exe)", "*.exe"),
                new NativeFileDialog.Filter("所有文件 (*.*)", "*.*")
            });
            if (string.IsNullOrEmpty(path)) return;
            FfmpegBox.Text = path;
            CommitFfmpegPath();
        }

        private void ResetFfmpeg_Click(object sender, RoutedEventArgs e)
        {
            FfmpegBox.Text = "";
            CommitFfmpegPath();
        }

        private void ConfirmExit_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            _services.SetConfirmExit(ConfirmExitCheck.IsChecked == true);
        }

        // ---------------- 窗口交互 ----------------
        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        }
    }
}
