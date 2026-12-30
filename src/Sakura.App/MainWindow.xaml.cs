using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using System.Threading.Tasks;
using Sakura.App.Controls;
using Sakura.App.Dialogs;
using Sakura.App.Pages;
using Sakura.App.Services;
using Sakura.Core.Themes;
using Sakura.Platform;

namespace Sakura.App
{
    public partial class MainWindow : Window
    {
        private sealed class TabEntry
        {
            public PageSpec Spec;
            public TabChip Chip;
        }

        private sealed class NavEntry
        {
            public PageSpec Spec;
            public RadioButton Button;
            public TextBlock Label;
        }

        private sealed class CategoryUi
        {
            public string Key;
            public Button Header;
            public TextBlock Title;
            public TextBlock Chevron;
            public StackPanel Panel;
        }

        private sealed class PaletteEntry
        {
            public string Kind { get; set; }
            public string Key { get; set; }
            public string Title { get; set; }
            public string Subtitle { get; set; }
            public string IconGlyph { get; set; }
        }

        private readonly ThemeManager _themeManager;
        private readonly AppServices _services;
        private readonly Dictionary<string, PageSpec> _specs;
        private readonly Dictionary<string, FrameworkElement> _pages = new Dictionary<string, FrameworkElement>(StringComparer.Ordinal);
        private readonly List<TabEntry> _tabs = new List<TabEntry>();
        private readonly List<NavEntry> _navEntries = new List<NavEntry>();
        private readonly Dictionary<string, CategoryUi> _categoryUis = new Dictionary<string, CategoryUi>(StringComparer.Ordinal);
        private readonly HashSet<string> _collapsedGroups = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, RadioButton> _themeSegments = new Dictionary<string, RadioButton>(StringComparer.Ordinal);
        private readonly List<PaletteEntry> _paletteEntries = new List<PaletteEntry>();
        private List<PaletteEntry> _paletteFiltered = new List<PaletteEntry>();

        private SettingsWindow _settingsWindow;
        private DispatcherTimer _systemWatch;
        private string _activeKey;
        private bool _sidebarCollapsed;
        private bool _syncingNav;
        private bool _syncingTheme;
        private bool _closeApproved;
        private bool _closingWait;

        public MainWindow(ThemeManager themeManager, AppServices services)
        {
            _themeManager = themeManager ?? throw new ArgumentNullException(nameof(themeManager));
            _services = services ?? throw new ArgumentNullException(nameof(services));
            _specs = PageRegistry.Map();
            InitializeComponent();

            ApplyWindowChrome();
            BuildSidebar();
            BuildThemeSegments();
            BuildPaletteEntries();

            _themeManager.Changed += OnThemeChanged;
            _themeManager.BackgroundChanged += OnBackgroundChanged;
            _themeManager.BlurChanged += OnBlurChanged;
            _services.OpenSettingsRequested += OnOpenSettingsRequested;
            StateChanged += (s, e) => UpdateMaximizeGlyph();
            SourceInitialized += OnSourceInitialized;
            Closed += (s, e) =>
            {
                if (_systemWatch != null) _systemWatch.Stop();
                if (_settingsWindow != null) _settingsWindow.Close();
            };

            UpdateMaximizeGlyph();
            SyncThemeSegments();
            ApplyBackgroundImage();
            UpdateBackgroundAppearance();

            _systemWatch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _systemWatch.Tick += (s, e) =>
            {
                _themeManager.ApplySystemTheme();
                _themeManager.RefreshHighContrast();
            };
            _systemWatch.Start();

            ShowPage("audio.info");
        }

        // ===================== 窗口外观 =====================
        private void ApplyWindowChrome()
        {
            if (_themeManager.PlatformEffects)
            {
                WindowChrome.SetWindowChrome(this, new WindowChrome
                {
                    CaptionHeight = 40,
                    ResizeBorderThickness = new Thickness(6),
                    GlassFrameThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(0),
                    UseAeroCaptionButtons = false
                });
            }
            else
            {
                WindowStyle = WindowStyle.SingleBorderWindow;
                WindowChrome.SetWindowChrome(this, null);
                TitleBar.Visibility = Visibility.Collapsed;
                TitleRow.Height = new GridLength(0);
            }
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            SystemIntegration.SetImmersiveDark(hwnd, _themeManager.Theme.IsDark);
            if (_themeManager.PlatformEffects)
            {
                bool mica = SystemIntegration.EnableMica(hwnd);
                SystemIntegration.EnableRoundedCorners(hwnd);
                _themeManager.SetMicaActive(mica);
            }
        }

        private void UpdateMaximizeGlyph()
        {
            if (MaximizeGlyph == null) return;
            MaximizeGlyph.Text = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
            if (MaximizeButton != null) MaximizeButton.ToolTip = WindowState == WindowState.Maximized ? "还原" : "最大化";
        }

        private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void Maximize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        // ===================== 背景 =====================
        private void OnBackgroundChanged()
        {
            ApplyBackgroundImage();
            UpdateBackgroundAppearance();
        }

        private void OnBlurChanged()
        {
            BackgroundBlur.Radius = _themeManager.BlurRadius;
        }

        private void ApplyBackgroundImage()
        {
            if (!_themeManager.HasBackground)
            {
                BackgroundImage.Source = null;
                return;
            }
            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bitmap.UriSource = new Uri(Path.GetFullPath(_themeManager.BackgroundPath), UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();
                BackgroundImage.Source = bitmap;
            }
            catch
            {
                BackgroundImage.Source = null;
            }
        }

        private void UpdateBackgroundAppearance()
        {
            bool show = _themeManager.HasBackground && BackgroundImage.Source != null;
            if (show)
            {
                BackgroundImage.Visibility = Visibility.Visible;
                BackgroundTint.Visibility = Visibility.Visible;
                RootGrid.Background = Brushes.Transparent;
                BackgroundBlur.Radius = _themeManager.BlurRadius;
                ThemePalette p = _themeManager.Theme;
                BackgroundTint.Background = new SolidColorBrush(ThemeManager.ParseColor(p.Overlay, (byte)Math.Max(0, Math.Min(255, p.OverlayAlpha))));
            }
            else
            {
                BackgroundImage.Visibility = Visibility.Collapsed;
                BackgroundTint.Visibility = Visibility.Collapsed;
                RootGrid.SetResourceReference(Panel.BackgroundProperty, "Brush.Window");
            }
        }

        // ===================== 主题变化 =====================
        private void OnThemeChanged()
        {
            SyncThemeSegments();
            UpdateBackgroundAppearance();
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            SystemIntegration.SetImmersiveDark(hwnd, _themeManager.Theme.IsDark);
        }

        private void SyncThemeSegments()
        {
            _syncingTheme = true;
            try
            {
                foreach (var pair in _themeSegments) pair.Value.IsChecked = pair.Key == _themeManager.Theme.Key;
            }
            finally
            {
                _syncingTheme = false;
            }
        }

        private void BuildThemeSegments()
        {
            string[][] items = { new[] { "night", "夜" }, new[] { "day", "昼" }, new[] { "sakura", "樱花" } };
            foreach (string[] item in items)
            {
                string key = item[0];
                var button = new RadioButton
                {
                    Content = item[1],
                    GroupName = "themeSegment",
                    Tag = key,
                    Style = (Style)FindResource("SegmentButton"),
                    Focusable = false,
                    ToolTip = ThemeCatalog.Get(key).Description
                };
                button.Checked += (s, e) =>
                {
                    if (_syncingTheme) return;
                    _themeManager.SetTheme(key);
                };
                _themeSegments[key] = button;
                ThemeSegmentPanel.Children.Add(button);
            }
            var cycle = new TextBlock
            {
                Text = Icons.Glyph("palette"),
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 16,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            cycle.SetResourceReference(TextBlock.ForegroundProperty, "Brush.IconMuted");
            CollapsedThemeButton.Content = cycle;
        }

        private void CycleTheme_Click(object sender, RoutedEventArgs e)
        {
            string[] keys = ThemeCatalog.Keys;
            int index = Array.IndexOf(keys, _themeManager.Theme.Key);
            _themeManager.SetTheme(keys[(index + 1) % keys.Length]);
        }

        // ===================== 侧边栏 =====================
        private void BuildSidebar()
        {
            IList<CategorySpec> categories = PageRegistry.Categories;
            for (int categoryIndex = 0; categoryIndex < categories.Count; categoryIndex++)
            {
                CategorySpec category = categories[categoryIndex];
                var headerContent = new Grid();
                headerContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                headerContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                headerContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                TextBlock icon = Icons.Make(category.Icon, 18, null);
                TextBlock title = new TextBlock
                {
                    Text = category.Title,
                    FontSize = 12,
                    Margin = new Thickness(10, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                TextBlock chevron = new TextBlock
                {
                    Text = Icons.Glyph("chevron_down"),
                    FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    FontSize = 9,
                    VerticalAlignment = VerticalAlignment.Center
                };
                chevron.SetResourceReference(TextBlock.ForegroundProperty, "Brush.IconMuted");
                Grid.SetColumn(icon, 0);
                Grid.SetColumn(title, 1);
                Grid.SetColumn(chevron, 2);
                headerContent.Children.Add(icon);
                headerContent.Children.Add(title);
                headerContent.Children.Add(chevron);

                var header = new Button
                {
                    Content = headerContent,
                    Tag = category.Key,
                    Style = (Style)FindResource("Button.Sidebar"),
                    Height = 32,
                    Padding = new Thickness(8, 0, 8, 0),
                    Margin = new Thickness(0, 4, 0, 2),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Focusable = false
                };
                header.Click += (s, e) => ToggleCategory((string)header.Tag);
                CategoryPanel.Children.Add(header);

                var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
                foreach (PageSpec spec in category.Pages)
                {
                    var itemGrid = new Grid();
                    itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    TextBlock itemIcon = Icons.Make(spec.Icon, 15, null);
                    var label = new TextBlock
                    {
                        Text = spec.Title,
                        FontSize = 13,
                        Margin = new Thickness(10, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    Grid.SetColumn(itemIcon, 0);
                    Grid.SetColumn(label, 1);
                    itemGrid.Children.Add(itemIcon);
                    itemGrid.Children.Add(label);

                    var nav = new RadioButton
                    {
                        Content = itemGrid,
                        GroupName = "sidebarNav",
                        Tag = spec.Key,
                        Style = (Style)FindResource("NavItem"),
                        Padding = new Thickness(10, 8, 10, 8),
                        HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Focusable = false,
                        ToolTip = spec.Subtitle
                    };
                    PageSpec captured = spec;
                    nav.Checked += (s, e) =>
                    {
                        if (_syncingNav) return;
                        ShowPage(captured.Key);
                    };
                    panel.Children.Add(nav);
                    _navEntries.Add(new NavEntry { Spec = spec, Button = nav, Label = label });
                }
                CategoryPanel.Children.Add(panel);
                _categoryUis[category.Key] = new CategoryUi { Key = category.Key, Header = header, Title = title, Chevron = chevron, Panel = panel };
                if (categoryIndex < categories.Count - 1)
                {
                    var divider = new Border { Height = 1, Margin = new Thickness(0, 4, 0, 6), SnapsToDevicePixels = true };
                    divider.SetResourceReference(Border.BackgroundProperty, "Brush.Divider");
                    CategoryPanel.Children.Add(divider);
                }
            }
        }

        private void ToggleCategory(string key)
        {
            if (_sidebarCollapsed)
            {
                SetSidebarCollapsed(false);
                return;
            }
            if (_collapsedGroups.Contains(key)) _collapsedGroups.Remove(key);
            else _collapsedGroups.Add(key);
            RefreshCategoryVisibility();
        }

        private void RefreshCategoryVisibility()
        {
            foreach (CategoryUi ui in _categoryUis.Values)
            {
                bool collapsed = _collapsedGroups.Contains(ui.Key);
                ui.Panel.Visibility = (_sidebarCollapsed || collapsed) ? Visibility.Collapsed : Visibility.Visible;
                ui.Chevron.Text = Icons.Glyph(collapsed ? "chevron_right" : "chevron_down");
            }
        }

        internal void ToggleSidebar() => SetSidebarCollapsed(!_sidebarCollapsed);

        private void SetSidebarCollapsed(bool collapsed)
        {
            _sidebarCollapsed = collapsed;
            SidebarHost.Width = collapsed ? 64 : 232;
            SidebarSearchText.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            SidebarSearchHint.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            SidebarSearchButton.Width = collapsed ? 40 : double.NaN;
            SidebarSearchButton.HorizontalAlignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;

            foreach (NavEntry entry in _navEntries)
            {
                entry.Label.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
                entry.Button.Padding = collapsed ? new Thickness(0, 8, 0, 8) : new Thickness(10, 8, 10, 8);
                entry.Button.HorizontalContentAlignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
                entry.Button.ToolTip = entry.Spec.Title;
            }
            foreach (CategoryUi ui in _categoryUis.Values)
            {
                ui.Title.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
                ui.Chevron.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
                ui.Header.Height = collapsed ? 40 : 32;
                ui.Header.Padding = collapsed ? new Thickness(0, 0, 0, 0) : new Thickness(8, 0, 8, 0);
                ui.Header.HorizontalContentAlignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
                ui.Header.ToolTip = collapsed ? ui.Title.Text : null;
            }
            ThemeSegmentPanel.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            CollapsedThemeButton.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
            SettingsLabel.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            SettingsButton.HorizontalAlignment = HorizontalAlignment.Stretch;
            SettingsButton.HorizontalContentAlignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            SettingsButton.Padding = collapsed ? new Thickness(0, 8, 0, 8) : new Thickness(10, 8, 10, 8);
            SettingsButton.ToolTip = "设置 (Ctrl ,)";
            RefreshCategoryVisibility();
        }

        private void SelectNav(string key)
        {
            _syncingNav = true;
            try
            {
                foreach (NavEntry entry in _navEntries)
                    entry.Button.IsChecked = !string.IsNullOrEmpty(key) && entry.Spec.Key == key;
            }
            finally
            {
                _syncingNav = false;
            }
        }

        // ===================== 标签页与页面 =====================
        private TabEntry FindTab(string key)
        {
            foreach (TabEntry tab in _tabs) if (tab.Spec.Key == key) return tab;
            return null;
        }

        private FrameworkElement EnsurePage(PageSpec spec)
        {
            if (_pages.TryGetValue(spec.Key, out FrameworkElement page)) return page;
            page = spec.Factory != null ? spec.Factory(_services) : new PlaceholderPage(spec);
            page.Visibility = Visibility.Collapsed;
            PageHost.Children.Add(page);
            _pages[spec.Key] = page;
            return page;
        }

        public void ShowPage(string key)
        {
            if (string.IsNullOrEmpty(key) || !_specs.TryGetValue(key, out PageSpec spec)) return;
            TabEntry tab = FindTab(key);
            if (tab == null)
            {
                tab = new TabEntry { Spec = spec, Chip = new TabChip(spec) };
                tab.Chip.ActivateRequested += chip => ActivateTab(FindTab(chip.PageKey));
                tab.Chip.CloseRequested += chip => CloseTab(FindTab(chip.PageKey));
                _tabs.Add(tab);
                TabPanel.Children.Add(tab.Chip);
            }
            TabRowHost.Visibility = Visibility.Visible;
            ActivateTab(tab);
        }

        private void ActivateTab(TabEntry tab)
        {
            if (tab == null) return;
            _activeKey = tab.Spec.Key;
            foreach (TabEntry entry in _tabs) entry.Chip.SetActive(entry == tab);
            FrameworkElement page = EnsurePage(tab.Spec);
            foreach (FrameworkElement child in PageHost.Children.OfType<FrameworkElement>())
                child.Visibility = child == page ? Visibility.Visible : Visibility.Collapsed;
            Title = "sakura · " + tab.Spec.Title;
            TitleCrumb.Text = tab.Spec.Title;
            TitleDivider.Visibility = Visibility.Visible;
            SelectNav(tab.Spec.Key);
            EnsureTabVisible(tab.Chip);
        }

        // ===================== 标签栏横向滚动 =====================
        private const double TabScrollStep = 180;
        private const double TabDragEdge = 34;

        private void TabScrollLeft_Click(object sender, RoutedEventArgs e) => ScrollTabsBy(-TabScrollStep);

        private void TabScrollRight_Click(object sender, RoutedEventArgs e) => ScrollTabsBy(TabScrollStep);

        private void TabScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (TabScroll.ScrollableWidth <= 0.5) return;
            ScrollTabsBy(-e.Delta * 0.6);
            e.Handled = true;
        }

        private void TabScroll_ScrollChanged(object sender, ScrollChangedEventArgs e) => UpdateTabScrollButtons();

        private void TabScroll_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateTabScrollButtons();

        private void ScrollTabsBy(double delta)
        {
            double target = TabScroll.HorizontalOffset + delta;
            if (target < 0) target = 0;
            if (target > TabScroll.ScrollableWidth) target = TabScroll.ScrollableWidth;
            TabScroll.ScrollToHorizontalOffset(target);
            UpdateTabScrollButtons();
        }

        internal void UpdateTabScrollButtons()
        {
            double overflow = TabScroll.ScrollableWidth;
            bool scrollable = overflow > 0.5;
            TabScrollLeft.Visibility = scrollable ? Visibility.Visible : Visibility.Collapsed;
            TabScrollRight.Visibility = scrollable ? Visibility.Visible : Visibility.Collapsed;
            if (!scrollable)
            {
                TabScrollLeft.IsEnabled = false;
                TabScrollRight.IsEnabled = false;
                return;
            }
            TabScrollLeft.IsEnabled = TabScroll.HorizontalOffset > 0.5;
            TabScrollRight.IsEnabled = TabScroll.HorizontalOffset < overflow - 0.5;
        }

        /// <summary>把指定标签滚动到可视区域；布局尚未完成时在下一帧再试一次。</summary>
        internal void EnsureTabVisible(TabChip chip)
        {
            if (chip == null || !TabPanel.Children.Contains(chip)) return;
            if (chip.ActualWidth <= 0 || TabScroll.ViewportWidth <= 0)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!TabPanel.Children.Contains(chip)) return;
                    chip.BringIntoView();
                    UpdateTabScrollButtons();
                }), DispatcherPriority.Loaded);
                return;
            }
            Point origin = chip.TranslatePoint(new Point(0, 0), TabPanel);
            double left = origin.X;
            double right = left + chip.ActualWidth;
            double viewLeft = TabScroll.HorizontalOffset;
            double viewRight = viewLeft + TabScroll.ViewportWidth;
            if (left < viewLeft) TabScroll.ScrollToHorizontalOffset(left);
            else if (right > viewRight) TabScroll.ScrollToHorizontalOffset(right - TabScroll.ViewportWidth);
            UpdateTabScrollButtons();
        }

        private void CloseTab(TabEntry tab)
        {
            if (tab == null) return;
            if (_pages.TryGetValue(tab.Spec.Key, out FrameworkElement page) && page is IAppPage appPage && appPage.IsBusy)
            {
                MessageDialog.Info(this, "无法关闭", $"「{tab.Spec.Title}」正在运行功能，无法关闭。");
                return;
            }
            int index = _tabs.IndexOf(tab);
            if (index < 0) return;
            bool wasActive = tab.Spec.Key == _activeKey;
            _tabs.RemoveAt(index);
            TabPanel.Children.Remove(tab.Chip);
            if (_tabs.Count == 0)
            {
                ShowEmptyWorkspace();
                return;
            }
            if (wasActive) ActivateTab(_tabs[Math.Min(index, _tabs.Count - 1)]);
        }

        private void ShowEmptyWorkspace()
        {
            _activeKey = null;
            TabRowHost.Visibility = Visibility.Collapsed;
            foreach (FrameworkElement child in PageHost.Children.OfType<FrameworkElement>())
                child.Visibility = Visibility.Collapsed;
            Title = "sakura";
            TitleCrumb.Text = "";
            TitleDivider.Visibility = Visibility.Collapsed;
            SelectNav(null);
        }

        private void TabPanel_DragOver(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(TabChip.DragFormat))
            {
                e.Effects = DragDropEffects.None;
                e.Handled = true;
                return;
            }
            e.Effects = DragDropEffects.Move;
            if (TabScroll.ScrollableWidth > 0.5)
            {
                double x = e.GetPosition(TabScroll).X;
                if (x < TabDragEdge) ScrollTabsBy(-18);
                else if (x > TabScroll.ActualWidth - TabDragEdge) ScrollTabsBy(18);
            }
            e.Handled = true;
        }

        private void TabPanel_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(TabChip.DragFormat)) return;
            string sourceKey = e.Data.GetData(TabChip.DragFormat) as string;
            TabEntry source = FindTab(sourceKey);
            TabChip targetChip = FindAncestor<TabChip>(e.OriginalSource as DependencyObject);
            if (source == null) return;
            int oldIndex = _tabs.IndexOf(source);
            int newIndex = targetChip != null ? _tabs.FindIndex(t => t.Chip == targetChip) : _tabs.Count - 1;
            if (newIndex < 0 || newIndex == oldIndex) return;
            _tabs.RemoveAt(oldIndex);
            _tabs.Insert(newIndex, source);
            TabPanel.Children.Clear();
            foreach (TabEntry entry in _tabs) TabPanel.Children.Add(entry.Chip);
            EnsureTabVisible(source.Chip);
            e.Handled = true;
        }

        private static T FindAncestor<T>(DependencyObject start) where T : DependencyObject
        {
            DependencyObject current = start;
            while (current != null)
            {
                if (current is T typed) return typed;
                current = VisualTreeHelper.GetParent(current);
            }
            return null;
        }

        // ===================== 命令面板 =====================
        private void BuildPaletteEntries()
        {
            foreach (CategorySpec category in PageRegistry.Categories)
            {
                foreach (PageSpec page in category.Pages)
                {
                    _paletteEntries.Add(new PaletteEntry
                    {
                        Kind = "page", Key = page.Key, Title = page.Title,
                        Subtitle = category.Title + " · " + page.Subtitle, IconGlyph = Icons.Glyph(page.Icon)
                    });
                }
            }
            _paletteEntries.Add(new PaletteEntry { Kind = "settings", Key = "", Title = "打开设置", Subtitle = "外观、背景、日志与工具路径", IconGlyph = Icons.Glyph("gear") });
            _paletteEntries.Add(new PaletteEntry { Kind = "settings", Key = "ffmpeg", Title = "配置 FFmpeg", Subtitle = "指定 ffmpeg.exe 路径", IconGlyph = Icons.Glyph("tool") });
        }

        private void OpenPalette_Click(object sender, RoutedEventArgs e) => OpenPalette();

        internal void OpenPalette()
        {
            PaletteOverlay.Visibility = Visibility.Visible;
            PaletteSearch.Text = "";
            ApplyPaletteFilter("");
            Dispatcher.BeginInvoke(new Action(() =>
            {
                PaletteSearch.Focus();
                Keyboard.Focus(PaletteSearch);
            }), DispatcherPriority.Input);
        }

        internal void ClosePalette()
        {
            PaletteOverlay.Visibility = Visibility.Collapsed;
            Keyboard.ClearFocus();
        }

        private void PaletteOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!PaletteCard.IsMouseOver) ClosePalette();
        }

        private void PaletteSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            PalettePlaceholder.Visibility = string.IsNullOrEmpty(PaletteSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
            ApplyPaletteFilter(PaletteSearch.Text);
        }

        private void ApplyPaletteFilter(string text)
        {
            string[] tokens = (text ?? "").ToLowerInvariant().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            _paletteFiltered = new List<PaletteEntry>();
            foreach (PaletteEntry entry in _paletteEntries)
            {
                string haystack = (entry.Title + " " + entry.Subtitle).ToLowerInvariant();
                bool ok = true;
                foreach (string token in tokens)
                {
                    if (!haystack.Contains(token)) { ok = false; break; }
                }
                if (ok) _paletteFiltered.Add(entry);
            }
            PaletteList.ItemsSource = null;
            PaletteList.ItemsSource = _paletteFiltered;
            if (_paletteFiltered.Count > 0) PaletteList.SelectedIndex = 0;
        }

        private void PaletteSearch_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            int count = _paletteFiltered.Count;
            if (e.Key == Key.Escape)
            {
                ClosePalette();
                e.Handled = true;
            }
            else if (e.Key == Key.Down && count > 0)
            {
                PaletteList.SelectedIndex = Math.Min(count - 1, PaletteList.SelectedIndex + 1);
                PaletteList.ScrollIntoView(PaletteList.SelectedItem);
                e.Handled = true;
            }
            else if (e.Key == Key.Up && count > 0)
            {
                PaletteList.SelectedIndex = Math.Max(0, PaletteList.SelectedIndex - 1);
                PaletteList.ScrollIntoView(PaletteList.SelectedItem);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                ActivatePaletteSelection();
                e.Handled = true;
            }
        }

        private void PaletteList_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) != null)
            {
                ActivatePaletteSelection();
                e.Handled = true;
            }
        }

        private void ActivatePaletteSelection()
        {
            int index = PaletteList.SelectedIndex;
            if (index < 0 || index >= _paletteFiltered.Count) return;
            PaletteEntry entry = _paletteFiltered[index];
            ClosePalette();
            if (entry.Kind == "page") ShowPage(entry.Key);
            else OpenSettings(entry.Key);
        }

        // ===================== 设置 =====================
        private void OpenSettings_Click(object sender, RoutedEventArgs e) => OpenSettings("");

        private void OnOpenSettingsRequested(string section)
        {
            Dispatcher.BeginInvoke(new Action(() => OpenSettings(section ?? "")));
        }

        public void OpenSettings(string section = "")
        {
            if (_settingsWindow == null || !_settingsWindow.IsLoaded)
            {
                _settingsWindow = new SettingsWindow(_themeManager, _services) { Owner = this };
                _settingsWindow.Closed += (s, e) => _settingsWindow = null;
                _settingsWindow.Show();
            }
            else
            {
                _settingsWindow.Activate();
            }
            if (!string.IsNullOrEmpty(section)) _settingsWindow.FocusSection(section);
            else _settingsWindow.ResetScroll();
        }

        // ===================== 快捷键 =====================
        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (PaletteOverlay.Visibility == Visibility.Visible)
            {
                base.OnPreviewKeyDown(e);
                return;
            }
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (e.Key == Key.K) { OpenPalette(); e.Handled = true; return; }
                if (e.Key == Key.B) { ToggleSidebar(); e.Handled = true; return; }
                if (e.Key == Key.OemComma) { OpenSettings(); e.Handled = true; return; }
            }
            base.OnPreviewKeyDown(e);
        }

        // ===================== 退出 =====================
        private bool HasRunningWork()
        {
            foreach (FrameworkElement page in _pages.Values)
                if (page is IAppPage appPage && appPage.IsBusy) return true;
            return false;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (_closeApproved)
            {
                base.OnClosing(e);
                return;
            }
            if (_closingWait)
            {
                e.Cancel = true;
                return;
            }
            if (_services.ConfirmExit)
            {
                bool busy = HasRunningWork();
                bool accepted = MessageDialog.Confirm(
                    this,
                    "退出确认",
                    busy ? "当前存在进行中的工作，确定退出？" : "是否退出？",
                    kind: busy ? MessageKind.Warning : MessageKind.Question,
                    defaultAccept: false);
                if (!accepted)
                {
                    e.Cancel = true;
                    return;
                }
            }
            if (HasRunningWork())
            {
                e.Cancel = true;
                _closingWait = true;
                BeginShutdownWait();
                return;
            }
            foreach (FrameworkElement page in _pages.Values)
                if (page is IAppPage appPage) appPage.Shutdown();
            if (_settingsWindow != null) _settingsWindow.Close();
            base.OnClosing(e);
        }

        private async void BeginShutdownWait()
        {
            IsEnabled = false;
            string oldTitle = Title;
            Title = "sakura · 正在停止任务…";
            try
            {
                var waits = new List<Task>();
                foreach (FrameworkElement page in _pages.Values)
                    if (page is IAppPage appPage) waits.Add(appPage.ShutdownAndWaitAsync(TimeSpan.FromSeconds(10)));
                await Task.WhenAll(waits);
            }
            catch (Exception)
            {
            }
            finally
            {
                if (_settingsWindow != null) _settingsWindow.Close();
                Title = oldTitle;
                IsEnabled = true;
                _closingWait = false;
                _closeApproved = true;
                Close();
            }
        }
    }
}
