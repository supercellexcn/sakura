using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Sakura.App;
using Sakura.App.Dialogs;
using Sakura.App.Services;
using Sakura.Core.Configuration;
using Sakura.Core.Imaging;
using Sakura.Core.Json;
using Sakura.Core.Networking;
using Sakura.Core.Themes;
using Sakura.Platform;

namespace Sakura.Tests
{
    internal static class P1Tests
    {
        // ===================== 主题派生 =====================
        public static void RunTheme(string goldenDir)
        {
            TestRunner.Section("主题：派生调色板与旧版逐字段一致");
            string path = Path.Combine(goldenDir, "theme_golden.json");
            if (!File.Exists(path)) { TestRunner.Check(false, "缺少 theme_golden.json：" + path); return; }
            JsonObject root = JsonParser.Parse(File.ReadAllText(path)).ObjectValue;

            var fields = new List<(string py, Func<ThemePalette, string> get)>
            {
                ("key", p => p.Key), ("name", p => p.Name), ("description", p => p.Description), ("mode", p => p.Mode),
                ("window", p => p.Window), ("sidebar", p => p.Sidebar), ("card", p => p.Card), ("card_border", p => p.CardBorder),
                ("text", p => p.Text), ("text_muted", p => p.TextMuted), ("text_soft", p => p.TextSoft), ("icon_muted", p => p.IconMuted),
                ("accent", p => p.Accent), ("accent_hover", p => p.AccentHover), ("accent_pressed", p => p.AccentPressed),
                ("on_accent", p => p.OnAccent), ("accent_soft", p => p.AccentSoft), ("accent_text", p => p.AccentText),
                ("hover", p => p.Hover), ("input_bg", p => p.InputBg), ("input_border", p => p.InputBorder), ("divider", p => p.Divider),
                ("chip_bg", p => p.ChipBg), ("chip_border", p => p.ChipBorder), ("scrollbar", p => p.Scrollbar),
                ("scrollbar_hover", p => p.ScrollbarHover), ("overlay", p => p.Overlay),
                ("success_bg", p => p.SuccessBg), ("success_fg", p => p.SuccessFg), ("info_bg", p => p.InfoBg), ("info_fg", p => p.InfoFg),
                ("warning_bg", p => p.WarningBg), ("warning_fg", p => p.WarningFg), ("danger_bg", p => p.DangerBg), ("danger_fg", p => p.DangerFg)
            };

            int entries = 0, mismatches = 0;
            foreach (JsonValue item in root.GetArray("themes"))
            {
                JsonObject entry = item.ObjectValue;
                string key = entry.GetString("key");
                string accent = entry.GetString("accent");
                JsonObject expected = entry.GetObject("palette");
                ThemePalette actual = string.IsNullOrEmpty(accent) ? ThemeCatalog.Get(key) : ThemeCatalog.Derive(key, accent);
                entries++;
                foreach (var field in fields)
                {
                    string want = expected.GetString(field.py);
                    string got = field.get(actual);
                    if (!string.Equals(want, got, StringComparison.Ordinal))
                    {
                        mismatches++;
                        TestRunner.Info($"主题 {key} / 强调色 '{accent}' 字段 {field.py}：期望 {want}，实际 {got}");
                    }
                }
                if (expected.GetInt("overlay_alpha") != actual.OverlayAlpha)
                {
                    mismatches++;
                    TestRunner.Info($"主题 {key} / 强调色 '{accent}' overlay_alpha 不一致");
                }
            }
            TestRunner.Check(mismatches == 0, $"主题调色板 {entries} 组、全部字段与 Python 一致（不一致 {mismatches} 处）");

            JsonObject scale = root.GetObject("scale");
            TestRunner.Equal(Scale.RadiusCard, scale.GetInt("radius_card"), "radius_card");
            TestRunner.Equal(Scale.RadiusControl, scale.GetInt("radius_control"), "radius_control");
            TestRunner.Equal(Scale.RadiusPill, scale.GetInt("radius_pill"), "radius_pill");
            TestRunner.Equal(Scale.FontBody, scale.GetInt("font_body"), "font_body");
            TestRunner.Equal(Scale.ControlPaddingY, scale.GetInt("control_padding_y"), "control_padding_y");
            TestRunner.Equal(Scale.MotionMs, scale.GetInt("motion_ms"), "motion_ms");
            TestRunner.Check(!ThemeCatalog.IsValidColor("#12345"), "非法颜色被拒绝");
            TestRunner.Check(ThemeCatalog.IsValidColor("#7a8c3d"), "合法颜色被接受");
        }

        // ===================== 配置 JSON =====================
        public static void RunConfig(string tempRoot)
        {
            TestRunner.Section("配置：JSON 原子写入、重载、损坏回退");
            string dir = Path.Combine(tempRoot, "config");
            string file = Path.Combine(dir, "config.json");
            var store = new ConfigStore(file);
            TestRunner.Equal(store.GetString("appearance/theme"), "night", "默认主题为夜");
            TestRunner.Equal(store.GetInt("appearance/blur_radius"), 24, "默认模糊 24");
            TestRunner.Equal(store.GetInt("network/proxy_port"), 8899, "默认代理端口");
            TestRunner.Equal(store.GetBool("appearance/platform_effects"), true, "默认启用平台效果");
            TestRunner.Check(!File.Exists(file), "仅构造 ConfigStore 时不写文件");

            store.Set("appearance/theme", "day");
            store.Set("appearance/content_opacity", 66);
            store.Set("image.duplicate/workers", 12);
            TestRunner.Check(File.Exists(file), "Set 后自动落盘");
            JsonObject raw = JsonParser.Parse(File.ReadAllText(file)).ObjectValue;
            TestRunner.Equal(raw.GetObject("appearance").GetString("theme"), "day", "落盘为嵌套 JSON");
            TestRunner.Equal(raw.GetInt("schemaVersion"), 1, "写入 schemaVersion");

            var reloaded = new ConfigStore(file);
            TestRunner.Equal(reloaded.GetString("appearance/theme"), "day", "重载 theme");
            TestRunner.Equal(reloaded.GetInt("appearance/content_opacity"), 66, "重载 content_opacity");
            TestRunner.Equal(reloaded.GetInt("image.duplicate/workers"), 12, "未知分区原样保留");
            TestRunner.Equal(reloaded.GetInt("appearance/blur_radius"), 24, "缺失键补默认值");

            string[] leftovers = Directory.GetFiles(dir, "*.tmp-*");
            TestRunner.Equal(leftovers.Length, 0, "原子写入不遗留临时文件");

            // 损坏文件：备份并回退默认值
            File.WriteAllText(file, "{ not valid json");
            var recovered = new ConfigStore(file);
            TestRunner.Check(recovered.RecoveredFromCorruptFile, "损坏配置被标记");
            TestRunner.Check(recovered.RecoveredBackupPath != null && File.Exists(recovered.RecoveredBackupPath), "损坏配置已备份");
            TestRunner.Equal(recovered.GetString("appearance/theme"), "night", "损坏后回退默认主题");
        }

        // ===================== 服务：日志 / FFmpeg / DPAPI / 代理 =====================
        public static void RunServices(string tempRoot)
        {
            TestRunner.Section("服务：日志、FFmpeg 定位、DPAPI、代理校验");
            string dir = Path.Combine(tempRoot, "services");
            Directory.CreateDirectory(dir);
            string fakeFfmpeg = Path.Combine(dir, "ffmpeg.exe");
            File.WriteAllBytes(fakeFfmpeg, new byte[] { 0 });

            string cfgPath = Path.Combine(dir, "config.json");
            var config = new ConfigStore(cfgPath);
            config.Set("paths/ffmpeg", fakeFfmpeg);
            config.Set("paths/log_directory", Path.Combine(dir, "mylogs"));
            var services = new AppServices(config);
            TestRunner.Equal(services.ResolvedFfmpeg(), Path.GetFullPath(fakeFfmpeg), "配置的 ffmpeg.exe 被解析");
            TestRunner.Check(services.FfmpegStatusText().Contains("ffmpeg.exe"), "FFmpeg 状态文本包含路径");

            var logs = new DirectoryInfo(Path.Combine(dir, "mylogs"));
            string feature = "测试功能";
            TestRunner.Check(services.LogAction(feature, "重命名", new[] { "A → B", "C → D" }), "日志写入成功");
            string[] files = Directory.GetFiles(logs.FullName, "sakura_*.log");
            TestRunner.Equal(files.Length, 1, "按天生成一个日志文件");
            string content = File.ReadAllText(files[0]);
            TestRunner.Check(content.Contains(feature) && content.Contains("    A → B"), "日志内容含功能区与缩进行");

            services.SetLogDirectory("");
            TestRunner.Equal(services.LogDirectory, services.DefaultLogDirectory, "清空日志目录回退默认");
            TestRunner.Equal(config.GetString("paths/log_directory"), "", "默认日志目录保存为空串");

            // DPAPI
            string secret = "p@ss-中文-秘密";
            string protectedText = SecretProtector.Protect(secret);
            TestRunner.Check(protectedText.StartsWith("dpapi:", StringComparison.Ordinal) && !protectedText.Contains("中文"), "代理密码经 DPAPI 加密");
            TestRunner.Equal(SecretProtector.Unprotect(protectedText), secret, "DPAPI 可还原");
            TestRunner.Equal(SecretProtector.Unprotect("plain-text"), "plain-text", "明文兼容");
            TestRunner.Equal(SecretProtector.Unprotect("dpapi:not-base64"), "", "损坏密文返回空");

            var proxy = new ProxyConfig { Mode = ProxyConfig.ModeCustom, Scheme = ProxyConfig.SchemeHttp, Host = "  ", Port = 8899 };
            TestRunner.Equal(proxy.Validate(), "代理地址不能为空", "代理地址校验");
            proxy.Host = "192.168.5.43";
            proxy.Port = 70000;
            TestRunner.Equal(proxy.Validate(), "代理端口必须在 1-65535 之间", "代理端口校验");
            proxy.Port = 8899;
            TestRunner.Check(proxy.Validate() == null, "合法代理通过校验");
            TestRunner.Equal(proxy.Describe(), "HTTP 代理 192.168.5.43:8899", "代理描述");
        }

        // ===================== WPF 界面逻辑冒烟 =====================
        public static void RunUi(string tempRoot)
        {
            TestRunner.Section("界面：主窗口 / 标签页 / 命令面板 / 主题资源 / 设置窗");
            string dir = Path.Combine(tempRoot, "ui");
            Directory.CreateDirectory(dir);
            string cfgPath = Path.Combine(dir, "config.json");

            var app = new Sakura.App.App();
            app.InitializeComponent();
            var config = new ConfigStore(cfgPath);
            var theme = new ThemeManager(config);
            theme.Apply();
            var services = new AppServices(config);
            var window = new MainWindow(theme, services);
            try
            {
                TestRunner.Equal(window.Title, "sakura · 信息补全", "启动默认打开信息补全");
                TestRunner.Equal(window.TitleCrumb.Text, "信息补全", "面包屑显示页面标题");
                TestRunner.Equal(window.TabPanel.Children.Count, 1, "初始一个标签");
                TestRunner.Equal(window.PageHost.Children.Count, 1, "初始一个页面实例");
                TestRunner.Equal(window.TabRowHost.Visibility, Visibility.Visible, "标签栏可见");
                TestRunner.Equal(window.CategoryPanel.Children.Count, 8, "侧栏 3 个大类（标题 + 子项容器）+ 2 条分割线");

                window.ShowPage("image.duplicate");
                window.ShowPage("image.duplicate");
                TestRunner.Equal(window.TabPanel.Children.Count, 2, "重复打开只激活不新增标签");
                TestRunner.Equal(window.PageHost.Children.Count, 2, "页面首次打开才创建");
                TestRunner.Equal(window.TitleCrumb.Text, "重复图片查找", "切换页面更新面包屑");

                foreach (var category in Sakura.App.Pages.PageRegistry.Categories)
                    foreach (var page in category.Pages) window.ShowPage(page.Key);
                TestRunner.Equal(window.TabPanel.Children.Count, 9, "全部 9 个功能页都能打开");
                TestRunner.Equal(window.PageHost.Children.Count, 9, "9 个页面实例");
                var pageInstances = window.PageHost.Children.OfType<FrameworkElement>().ToList();
                TestRunner.Equal(pageInstances.Count(p => !(p is Sakura.App.Pages.PlaceholderPage)), 9, "全部九个功能页已替换为真实页面（占位页清零）");
                var infoPage = pageInstances.OfType<Sakura.App.Pages.InfoCompletionPage>().FirstOrDefault();
                TestRunner.Check(infoPage != null && !infoPage.IsBusy && infoPage.CandidateCount == 0, "信息补全页已接入且初始空闲");
                TestRunner.Check(infoPage.ProxyInputsEnabled, "自定义代理模式下地址输入框可用");
                TestRunner.Check(pageInstances.OfType<Sakura.App.Pages.IAppPage>().All(p => !p.IsBusy), "新页面构造后均处于空闲状态");

                // 信息补全页密码框：套用主题圆角模板而非系统原生外观
                var passwordBoxes = Descendants<PasswordBox>(infoPage).ToList();
                TestRunner.Equal(passwordBoxes.Count, 1, "信息补全页包含 1 个密码输入框");
                if (passwordBoxes.Count == 1)
                {
                    PasswordBox pwd = passwordBoxes[0];
                    pwd.ApplyTemplate();
                    var pwdHost = pwd.Template?.FindName("PART_ContentHost", pwd);
                    var pwdBorder = pwd.Template?.FindName("Bd", pwd) as Border;
                    TestRunner.Check(pwdHost is ScrollViewer && pwdBorder != null && pwdBorder.CornerRadius.TopLeft > 0,
                        "密码框使用主题圆角模板（圆角边框 + PART_ContentHost）");
                }

                // 标签栏溢出：左右滚动按钮、点击滚动与激活自动滚入
                var lastSpec = Sakura.App.Pages.PageRegistry.Categories.SelectMany(c => c.Pages).Last();
                window.TabRowHost.Measure(new Size(620, 42));
                window.TabRowHost.Arrange(new Rect(0, 0, 620, 42));
                window.TabRowHost.UpdateLayout();
                TestRunner.Check(window.TabScroll.ScrollableWidth > 0.5, "标签超出可用宽度时产生横向可滚动区域");
                window.UpdateTabScrollButtons();
                TestRunner.Equal(window.TabScrollLeft.Visibility, Visibility.Visible, "标签溢出时显示左滚动按钮");
                TestRunner.Equal(window.TabScrollRight.Visibility, Visibility.Visible, "标签溢出时显示右滚动按钮");
                TestRunner.Equal(window.TabScrollLeft.IsEnabled, false, "位于最左端时左滚动按钮禁用");
                TestRunner.Equal(window.TabScrollRight.IsEnabled, true, "位于最左端时右滚动按钮可用");
                window.TabScrollRight.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                window.TabRowHost.UpdateLayout();
                double afterRight = window.TabScroll.HorizontalOffset;
                TestRunner.Check(afterRight > 0, "点击右箭头后标签栏向右滚动");
                TestRunner.Equal(window.TabScrollLeft.IsEnabled, true, "向右滚动后左箭头可用");
                window.TabScrollLeft.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                window.TabRowHost.UpdateLayout();
                TestRunner.Check(window.TabScroll.HorizontalOffset < afterRight, "点击左箭头后标签栏向左滚动");
                window.TabScroll.ScrollToHorizontalOffset(0);
                window.TabRowHost.UpdateLayout();
                window.ShowPage(lastSpec.Key);
                window.TabRowHost.UpdateLayout();
                TestRunner.Check(window.TabScroll.HorizontalOffset > 0.5, "激活靠后的标签时自动滚入可见区域");
                TestRunner.Equal(window.TitleCrumb.Text, lastSpec.Title, "可直接激活末尾标签页");

                // 批量重命名：上下三段卡片 + 主题化下拉框 + 结果区快捷按钮
                var renamePage = pageInstances.OfType<Sakura.App.Pages.BatchRenamePage>().FirstOrDefault();
                TestRunner.Check(renamePage != null, "找到批量重命名页面实例");
                var renameScroll = renamePage.Content as ScrollViewer;
                var renameRoot = renameScroll?.Content as StackPanel;
                TestRunner.Check(renameRoot != null && renameRoot.Children.Count == 3 && renameRoot.Children.Cast<object>().All(c => c is Border),
                    "批量重命名为整页上下三段卡片（范围 / 规则链 / 预览与执行）");
                var renameButtons = Descendants<Button>(renamePage).Select(b => b.Content as string).Where(t => t != null).ToList();
                TestRunner.Check(renameButtons.Contains("全选") && renameButtons.Contains("反选") && renameButtons.Contains("一键解决冲突"),
                    "批量重命名包含全选 / 反选 / 一键解决冲突按钮");
                var renameCombos = Descendants<ComboBox>(renamePage).ToList();
                bool comboTemplatesOk = renameCombos.Count >= 5 && renameCombos.All(c =>
                {
                    c.ApplyTemplate();
                    return c.Template != null && c.Template.FindName("PART_Popup", c) != null
                        && c.Template.FindName("Arrow", c) != null && c.Template.FindName("ContentSite", c) != null;
                });
                TestRunner.Check(comboTemplatesOk, $"批量重命名的 {renameCombos.Count} 个下拉框均套用主题圆角模板");

                // 侧栏排版：分类标题（图标左 → 标题 → 箭头靠右）、分类间分割线、设置左对齐
                window.SidebarHost.Measure(new Size(232, 700));
                window.SidebarHost.Arrange(new Rect(0, 0, 232, 700));
                window.SidebarHost.UpdateLayout();
                window.CategoryPanel.UpdateLayout();
                var sidebarDividers = window.CategoryPanel.Children.OfType<Border>().Where(b => b.Height == 1).ToList();
                TestRunner.Equal(sidebarDividers.Count, 2, "三个功能分类之间插入 2 条 1px 分割线");
                var firstCategory = Sakura.App.Pages.PageRegistry.Categories[0];
                var firstHeader = window.CategoryPanel.Children[0] as Button;
                TestRunner.Check(firstHeader != null, "分类标题按钮存在");
                if (firstHeader != null)
                {
                    firstHeader.UpdateLayout();
                    var headerTexts = Descendants<TextBlock>(firstHeader).ToList();
                    TextBlock headerIcon = headerTexts.FirstOrDefault(t => t.Text == Sakura.App.Pages.Icons.Glyph(firstCategory.Icon));
                    TextBlock headerTitle = headerTexts.FirstOrDefault(t => t.Text == firstCategory.Title);
                    TextBlock headerChevron = headerTexts.FirstOrDefault(t => t.Text == Sakura.App.Pages.Icons.Glyph("chevron_down") || t.Text == Sakura.App.Pages.Icons.Glyph("chevron_right"));
                    TestRunner.Check(headerIcon != null && headerTitle != null && headerChevron != null, "分类标题包含图标、标题与箭头");
                    if (headerIcon != null && headerTitle != null && headerChevron != null)
                    {
                        Point iconPos = headerIcon.TranslatePoint(new Point(0, 0), firstHeader);
                        Point titlePos = headerTitle.TranslatePoint(new Point(0, 0), firstHeader);
                        Point chevronRight = headerChevron.TranslatePoint(new Point(headerChevron.ActualWidth, 0), firstHeader);
                        double rightGap = firstHeader.ActualWidth - chevronRight.X;
                        TestRunner.Check(iconPos.X < 14, $"分类图标靠左（x={iconPos.X:F1}）");
                        TestRunner.Check(titlePos.X > iconPos.X + 12 && titlePos.X < chevronRight.X, "分类标题位于图标与箭头之间");
                        TestRunner.Check(Math.Abs(rightGap - 8) <= 3, $"分类箭头贴近右侧（右侧留白 {rightGap:F1}px）");
                    }
                }
                var gearGlyph = Descendants<TextBlock>(window.SettingsButton).FirstOrDefault(t => t.Text == "\uE713");
                TestRunner.Check(gearGlyph != null, "设置按钮包含齿轮图标");
                if (gearGlyph != null)
                {
                    window.SettingsButton.UpdateLayout();
                    Point gearPos = gearGlyph.TranslatePoint(new Point(0, 0), window.SettingsButton);
                    Point settingsLabelPos = window.SettingsLabel.TranslatePoint(new Point(0, 0), window.SettingsButton);
                    TestRunner.Check(window.SettingsButton.ActualWidth > 180, $"设置按钮占满侧栏内宽（{window.SettingsButton.ActualWidth:F1}）");
                    TestRunner.Check(gearPos.X < 16 && settingsLabelPos.X > gearPos.X + 12 && settingsLabelPos.X < window.SettingsButton.ActualWidth / 2,
                        $"设置项图标与文字左对齐（齿轮 x={gearPos.X:F1}，文字 x={settingsLabelPos.X:F1}）");
                }

                window.ToggleSidebar();
                TestRunner.Equal(window.SidebarHost.Width, 64d, "Ctrl+B 收起侧栏宽度 64");
                window.SidebarHost.Measure(new Size(64, 700));
                window.SidebarHost.Arrange(new Rect(0, 0, 64, 700));
                window.SidebarHost.UpdateLayout();
                window.CategoryPanel.UpdateLayout();
                if (firstHeader != null)
                {
                    firstHeader.UpdateLayout();
                    TestRunner.Equal(firstHeader.Height, 40d, "收起侧栏后分类标题高度 40");
                    TestRunner.Equal(firstHeader.ToolTip as string, firstCategory.Title, "收起侧栏后分类标题提示为分类名");
                    var collapsedIcon = Descendants<TextBlock>(firstHeader).FirstOrDefault(t => t.Text == Sakura.App.Pages.Icons.Glyph(firstCategory.Icon));
                    if (collapsedIcon != null && firstHeader.ActualWidth > 0)
                    {
                        Point center = collapsedIcon.TranslatePoint(new Point(collapsedIcon.ActualWidth / 2, 0), firstHeader);
                        TestRunner.Check(Math.Abs(center.X - firstHeader.ActualWidth / 2) <= 3,
                            $"收起侧栏后分类图标水平居中（{center.X:F1} / {firstHeader.ActualWidth / 2:F1}）");
                    }
                }
                TestRunner.Equal(window.SettingsLabel.Visibility, Visibility.Collapsed, "收起侧栏后设置文字隐藏");
                TestRunner.Equal(window.SettingsButton.HorizontalContentAlignment, HorizontalAlignment.Center, "收起侧栏后设置内容居中");
                window.ToggleSidebar();
                TestRunner.Equal(window.SidebarHost.Width, 232d, "再次展开侧栏宽度 232");

                // 命令面板过滤
                window.OpenPalette();
                TestRunner.Equal(window.PaletteOverlay.Visibility, Visibility.Visible, "命令面板显示");
                TestRunner.Equal(window.PaletteList.Items.Count, 11, "空查询列出 11 项（9 功能 + 2 设置）");
                window.PaletteSearch.Text = "配置 ffmpeg";
                TestRunner.Equal(window.PaletteList.Items.Count, 1, "搜索「配置 ffmpeg」命中 1 项");
                window.PaletteSearch.Text = "ffmpeg";
                TestRunner.Equal(window.PaletteList.Items.Count, 2, "搜索 ffmpeg 命中 2 项（配置项与含 FFmpeg 的功能）");
                window.PaletteSearch.Text = "重复 图片";
                TestRunner.Equal(window.PaletteList.Items.Count, 1, "多关键词 AND 过滤命中 1 项");
                window.PaletteSearch.Text = "不存在xyz";
                TestRunner.Equal(window.PaletteList.Items.Count, 0, "无结果");
                window.ClosePalette();
                TestRunner.Equal(window.PaletteOverlay.Visibility, Visibility.Collapsed, "命令面板关闭");

                // 主题 / 强调色资源
                theme.SetTheme("day");
                theme.SetAccent("#4F6FE0");
                var expectedDay = ThemeCatalog.Derive("day", "#4F6FE0");
                var accentBrush = Application.Current.TryFindResource("Brush.Accent") as SolidColorBrush;
                TestRunner.Check(accentBrush != null && accentBrush.Color == ThemeManager.ParseColor(expectedDay.Accent),
                    "切换主题/强调色后 Brush.Accent 更新");
                TestRunner.Equal(config.GetString("appearance/theme"), "day", "主题写入 JSON 配置");
                TestRunner.Equal(config.GetString("appearance/accent"), "#4F6FE0", "强调色写入 JSON 配置");
                var windowBrush = Application.Current.TryFindResource("Brush.Window") as SolidColorBrush;
                TestRunner.Check(windowBrush != null && windowBrush.Color == ThemeManager.ParseColor(expectedDay.Window), "Brush.Window 更新");

                // 背景与模糊
                string imagePath = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "assets", "sakura.png"));
                if (File.Exists(imagePath))
                {
                    TestRunner.Check(theme.SetBackground(imagePath), "设置合法背景图片");
                    TestRunner.Check(window.BackgroundImage.Source != null, "主窗口加载背景位图");
                    TestRunner.Equal(window.BackgroundImage.Visibility, Visibility.Visible, "背景层可见");
                    TestRunner.Check(ReferenceEquals(window.RootGrid.Background, Brushes.Transparent), "有背景时根网格透明");
                    theme.SetBlurRadius(12);
                    TestRunner.Equal(window.BackgroundBlur.Radius, 12d, "模糊半径更新");
                    theme.ClearBackground();
                    TestRunner.Check(window.BackgroundImage.Source == null, "清除背景后释放位图");
                    TestRunner.Equal(window.BackgroundImage.Visibility, Visibility.Collapsed, "清除背景后隐藏背景层");
                    TestRunner.Check(!ReferenceEquals(window.RootGrid.Background, Brushes.Transparent), "无背景时根网格恢复主题底色");
                }
                else
                {
                    TestRunner.Check(false, "缺少背景测试图：" + imagePath);
                }

                // P3 查重页 / 预览窗 / 整组查看器冒烟
                var dupPage = pageInstances.OfType<Sakura.App.Pages.ImageDuplicatePage>().FirstOrDefault();
                TestRunner.Check(dupPage != null && !dupPage.IsBusy, "重复图片查找已替换为真实页面且初始空闲");
                string dupA = Path.Combine(tempRoot, "ui-dup-a.png");
                string dupB = Path.Combine(tempRoot, "ui-dup-b.png");
                File.Copy(imagePath, dupA, true);
                File.Copy(imagePath, dupB, true);
                var dupInfoA = new ImageInfo { Path = dupA, Width = 64, Height = 64, FileSize = new FileInfo(dupA).Length, ModifiedSeconds = 1.0 };
                var dupInfoB = new ImageInfo { Path = dupB, Width = 32, Height = 32, FileSize = new FileInfo(dupB).Length, ModifiedSeconds = 2.0 };
                var dupGroup = new DuplicateGroup
                {
                    Images = new List<ImageInfo> { dupInfoA, dupInfoB }, Keep = 0,
                    Diagnostics = new List<PairDiagnostic>
                    {
                        new PairDiagnostic { Left = dupA, Right = dupB, MeanSsim = 0.999, MinSsim = 0.99, MaxArea = 0, MeanPass = true, MinPass = true, AreaPass = true }
                    }
                };
                var previewWindow = new Sakura.App.DuplicatePreviewWindow(services);
                try
                {
                    previewWindow.SetGroups(new[] { dupGroup }, new HashSet<string>(), new Thresholds(), null);
                    TestRunner.Equal(previewWindow.GroupCount, 1, "预览窗加载 1 个重复组");
                    TestRunner.Equal(previewWindow.ListItemCount, 1, "预览窗左侧列表 1 项");
                    TestRunner.Equal(previewWindow.CounterText, "共 1 组", "预览窗组计数");
                    TestRunner.Equal(previewWindow.CardCheckCount, 2, "预览窗当前组渲染 2 张图片卡片");
                    TestRunner.Check(previewWindow.FooterText.Contains("预计释放"), "预览窗底部显示预计释放空间");
                    previewWindow.SelectGroup(0);
                    TestRunner.Equal(previewWindow.CurrentIndex, 0, "预览窗选中第一组");
                    Grid diagTable = previewWindow.DiagnosticTable;
                    TestRunner.Check(diagTable != null && diagTable.RowDefinitions.Count == 3 && diagTable.ColumnDefinitions.Count == 9 && diagTable.Children.Count == 24,
                        "三层判定诊断表为 3 行 × 2 条（每条 4 列 + 1 间隔列）");
                    if (diagTable != null)
                    {
                        bool grouped = true;
                        for (int i = 0; i < 6; i++)
                        {
                            int row = i / 2;
                            int baseCol = (i % 2) * 5;
                            List<int> cols = diagTable.Children.OfType<FrameworkElement>()
                                .Where(e => Grid.GetRow(e) == row && Grid.GetColumn(e) >= baseCol && Grid.GetColumn(e) < baseCol + 4)
                                .Select(Grid.GetColumn).OrderBy(c => c).ToList();
                            if (!cols.SequenceEqual(new[] { baseCol, baseCol + 1, baseCol + 2, baseCol + 3 })) grouped = false;
                        }
                        TestRunner.Check(grouped, "三层判定诊断每条占 4 列且两条分列左右（数值与阈值紧邻不拉开）");
                    }

                    var viewer = new Sakura.App.ImageViewerWindow(new[] { dupA, dupB }, new[] { "建议保留", "重复图片 1" });
                    TestRunner.Equal(viewer.ViewCount, 2, "整组查看器显示 2 张图片");
                    viewer.TestZoom(2.0);
                    TestRunner.Check(Math.Abs(viewer.Factor - 2.0) < 1e-9, "查看器放大到 200%");
                    viewer.TestFit();
                    TestRunner.Check(Math.Abs(viewer.Factor - 1.0) < 1e-9, "查看器适应窗口回到 100%");
                    viewer.TestToggleFullscreen();
                    TestRunner.Check(viewer.IsFullscreen, "查看器进入全屏");
                    viewer.TestToggleFullscreen();
                    TestRunner.Check(!viewer.IsFullscreen, "查看器退出全屏");
                    try { viewer.Close(); } catch { }
                }
                finally
                {
                    previewWindow.ForceClose();
                }

                // 透明度
                theme.SetContentOpacity(70);
                TestRunner.Equal(theme.ControlOpacity, 80, "跟随面板时控件透明度 = 面板 + 10");
                theme.SetControlLinked(false);
                theme.SetControlOpacity(64);
                TestRunner.Equal(config.GetInt("appearance/control_opacity"), 64, "解除联动后控件透明度独立保存");
                theme.SetControlLinked(true);
                TestRunner.Equal(theme.ControlOpacity, 80, "重新联动后控件透明度 = 70 + 10");

                // 设置窗口（不 Show，只验证构造与控件状态）
                var settings = new SettingsWindow(theme, services);
                try
                {
                    TestRunner.Equal(settings.ThemeCardsPanel.Children.Count, 3, "设置窗 3 张主题卡");
                    TestRunner.Equal(settings.AccentPanel.Children.Count, 6, "设置窗 6 个强调色预设");
                    TestRunner.Equal(settings.FollowSystemCheck.IsChecked, false, "跟随系统开关状态");
                    TestRunner.Equal(settings.PlatformEffectsCheck.IsChecked, true, "平台效果开关状态");
                    TestRunner.Equal((int)settings.BlurSlider.Value, theme.BlurRadius, "模糊滑杆初值");
                    TestRunner.Equal(settings.ContentOpacitySlider.IsEnabled, true, "面板透明度滑杆可用");
                    TestRunner.Equal(settings.ControlOpacitySlider.IsEnabled, false, "跟随面板时控件滑杆禁用");
                    settings.FocusSection("ffmpeg");
                    settings.ResetScroll();
                    TestRunner.Check(settings.SystemStatusText.Text.Contains("平台效果"), "系统融合状态文本存在");
                    var settingsButtons = Descendants<Button>(settings).Select(b => b.Content as string).Where(t => t != null).ToList();
                    TestRunner.Check(settingsButtons.Contains("打开日志目录"), "设置窗包含「打开日志目录」按钮");
                    TestRunner.Check(settingsButtons.Contains("恢复自动"), "设置窗 FFmpeg 区包含「恢复自动」按钮");
                    TestRunner.Check(settings.BackgroundPreviewBorder.Width == 132 && settings.BackgroundPreviewBorder.Height == 80,
                        "背景缩略预览尺寸为 132×80");
                    TestRunner.Check(Descendants<TextBlock>(settings).Any(t => (t.Text ?? "").Contains("PNG / JPG / WEBP / BMP")),
                        "背景区包含图片格式提示");
                    settings.FfmpegBox.Text = @"C://fake//ffmpeg.exe";
                    var resetFfmpeg = Descendants<Button>(settings).FirstOrDefault(b => (b.Content as string) == "恢复自动");
                    if (resetFfmpeg != null) resetFfmpeg.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    TestRunner.Equal(settings.FfmpegBox.Text, "", "恢复自动清空 FFmpeg 路径");
                    TestRunner.Check(theme.SetBackground(imagePath), "设置窗测试：重新设置背景图");
                    TestRunner.Check(settings.BackgroundPreviewImage.Source != null && settings.BackgroundPreviewPlaceholder.Visibility == Visibility.Collapsed,
                        "背景缩略预览加载图片");
                    theme.ClearBackground();
                    TestRunner.Check(settings.BackgroundPreviewImage.Source == null && settings.BackgroundPreviewPlaceholder.Visibility == Visibility.Visible,
                        "清除背景后预览恢复「无背景」占位");
                }
                finally
                {
                    settings.Close();
                }

                ParityTests.Run(window, pageInstances, services, config, tempRoot);
            }
            finally
            {
                try { window.Close(); } catch { }
            }
        }

        private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null) yield break;
            var visited = new HashSet<DependencyObject>();
            var pending = new Stack<DependencyObject>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                DependencyObject node = pending.Pop();
                if (!visited.Add(node)) continue;
                if (node is T match && !ReferenceEquals(node, root)) yield return match;
                bool anyVisual = false;
                int visualCount = VisualTreeHelper.GetChildrenCount(node);
                for (int i = 0; i < visualCount; i++)
                {
                    anyVisual = true;
                    pending.Push(VisualTreeHelper.GetChild(node, i));
                }
                if (!anyVisual)
                {
                    foreach (object logical in LogicalTreeHelper.GetChildren(node))
                        if (logical is DependencyObject child) pending.Push(child);
                }
            }
        }
    }
}
