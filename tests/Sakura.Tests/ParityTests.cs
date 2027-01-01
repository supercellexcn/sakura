using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Sakura.App;
using Sakura.App.Controls;
using Sakura.App.Pages;
using Sakura.App.Services;
using Sakura.Core.Configuration;
using Sakura.Core.Features;
using Sakura.Core.FileOps;

namespace Sakura.Tests
{
    /// <summary>界面补齐项断言：通用状态徽章 / 中间省略 / 数字框 / 忙碌按钮 / 各页新增控件与行为。</summary>
    internal static class ParityTests
    {
        public static void Run(MainWindow window, List<FrameworkElement> pages, AppServices services, ConfigStore config, string tempRoot)
        {
            TestRunner.Section("界面补齐：通用控件（状态徽章 / 中间省略 / 数字框 / 忙碌按钮）");
            RunCommon();

            TestRunner.Section("界面补齐：批量重命名");
            RunBatchRename(pages, tempRoot);

            TestRunner.Section("界面补齐：删除无音效");
            RunNoSound(pages, services, config, tempRoot);

            TestRunner.Section("界面补齐：按声优归类");
            RunClassify(pages, tempRoot);

            TestRunner.Section("界面补齐：完整性校验 / 转为 FLAC / 乱码恢复 / 文件夹对比");
            RunOtherFilePages(pages, tempRoot);

            TestRunner.Section("界面补齐：信息补全 / 查重 / 退出等待");
            RunInfoAndMisc(pages, services, config, tempRoot);
        }

        // ---------------- 通用控件 ----------------
        private static void RunCommon()
        {
            TestRunner.Equal(StatusBadge.KindOf("已完成"), "success", "状态词：已完成 → success");
            TestRunner.Equal(StatusBadge.KindOf("成功：已复制"), "success", "状态词：成功 → success");
            TestRunner.Equal(StatusBadge.KindOf("失败：文件损坏"), "danger", "状态词：失败 → danger");
            TestRunner.Equal(StatusBadge.KindOf("冲突：目标已存在"), "danger", "状态词：冲突 → danger");
            TestRunner.Equal(StatusBadge.KindOf("处理中：删除"), "info", "状态词：处理中 → info");
            TestRunner.Equal(StatusBadge.KindOf("加载网页中"), "info", "状态词：加载 → info");
            TestRunner.Equal(StatusBadge.KindOf("等待校验"), "warning", "状态词：等待 → warning");
            TestRunner.Equal(StatusBadge.KindOf("已跳过"), "warning", "状态词：跳过 → warning");
            TestRunner.Equal(StatusBadge.KindOf("待搬运"), null, "无状态词：不画徽章");

            var successBadge = new StatusBadge { Text = "已完成" };
            successBadge.Measure(new Size(200, 30));
            successBadge.Arrange(new Rect(0, 0, 120, 24));
            var expectedSuccess = Application.Current.TryFindResource("Brush.SuccessBg") as SolidColorBrush;
            var actualBg = successBadge.Background as SolidColorBrush;
            TestRunner.Check(expectedSuccess != null && actualBg != null && actualBg.Color == expectedSuccess.Color,
                "已完成的徽章背景使用主题 SuccessBg");
            TestRunner.Check(successBadge.CornerRadius.TopLeft > 0, "状态徽章为圆角");
            var textBlock = successBadge.Child as TextBlock;
            TestRunner.Check(textBlock != null && textBlock.Text == "已完成", "徽章内文字正确");
            var plainBadge = new StatusBadge { Text = "待搬运" };
            plainBadge.Measure(new Size(200, 30));
            plainBadge.Arrange(new Rect(0, 0, 120, 24));
            TestRunner.Check(ReferenceEquals(plainBadge.Background, Brushes.Transparent), "无匹配状态词时按普通文本绘制");

            string longPath = @"C:\very\long\folder\structure\" + new string('x', 80) + @"\目标文件-flac-name.flac";
            var ellipsis = new MiddleEllipsisTextBlock { FullText = longPath, FontSize = 13, Width = 180 };
            ellipsis.Measure(new Size(180, 24));
            ellipsis.Arrange(new Rect(0, 0, 180, 24));
            TestRunner.Check(ellipsis.Text.Contains("…") && ellipsis.Text.StartsWith("C:") && ellipsis.Text.EndsWith(".flac"),
                "长文本按宽度中间省略（保留开头与扩展名）");
            TestRunner.Equal(ellipsis.ToolTip as string, longPath, "中间省略单元格悬停显示完整文本");
            ellipsis.Width = 2000;
            ellipsis.Measure(new Size(2000, 24));
            ellipsis.Arrange(new Rect(0, 0, 2000, 24));
            ellipsis.UpdateLayout();
            TestRunner.Equal(ellipsis.Text, longPath, "宽度足够时不省略");

            var number = new NumericBox { Minimum = 1, Maximum = 65535 };
            int changes = 0;
            number.ValueChanged += (s, e) => changes++;
            number.SetValueSilent(100);
            number.Box.Text = "70000";
            TestRunner.Equal(number.Value, 65535, "数字框超过最大值时钳制到上限");
            number.Box.Text = "0";
            TestRunner.Equal(number.Value, 1, "数字框低于最小值时钳制到下限");
            number.Box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            TestRunner.Equal(number.Box.Text, "1", "数字框失焦后文本规整为钳制值");
            TestRunner.Check(changes >= 2, "数字框值变化触发 ValueChanged");
            var stepButtons = Descendants<Button>(number).ToList();
            TestRunner.Equal(stepButtons.Count, 2, "数字框包含上下步进按钮");
            if (stepButtons.Count == 2)
            {
                number.Value = 100;
                int before = number.Value;
                stepButtons[0].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                int afterFirst = number.Value;
                TestRunner.Check(Math.Abs(afterFirst - before) == 1, "数字框步进按钮每次变化 1");
                stepButtons[1].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                TestRunner.Equal(number.Value, before, "数字框另一枚步进按钮反向还原");
            }

            var busyButton = new Button { Content = "测试连接", IsEnabled = true };
            BusyButton.Set(busyButton, true, "测试中…");
            TestRunner.Check(BusyButton.IsBusy(busyButton) && !busyButton.IsEnabled && busyButton.Content is StackPanel, "忙碌按钮切换为转圈内容并禁用");
            BusyButton.Set(busyButton, false);
            TestRunner.Check(!BusyButton.IsBusy(busyButton) && busyButton.IsEnabled && (busyButton.Content as string) == "测试连接", "忙碌按钮恢复原内容与可用状态");
        }

        // ---------------- 批量重命名 ----------------
        private static void RunBatchRename(List<FrameworkElement> pages, string tempRoot)
        {
            var page = pages.OfType<BatchRenamePage>().FirstOrDefault();
            TestRunner.Check(page != null, "找到批量重命名页面");
            if (page == null) return;
            var buttons = Descendants<Button>(page).Select(b => b.Content as string).Where(t => t != null).ToList();
            TestRunner.Check(buttons.Contains("删除预设"), "批量重命名包含「删除预设」按钮");
            TestRunner.Check(buttons.Contains("清除手改"), "批量重命名包含「清除手改」按钮");
            TestRunner.Check(Descendants<ProgressBar>(page).Any(), "批量重命名包含进度条");
            var texts = Descendants<TextBlock>(page).Select(t => t.Text).Where(t => t != null).ToList();
            var checkLabels = Descendants<CheckBox>(page).Select(c => c.Content as string).Where(t => t != null).ToList();
            foreach (string label in new[] { "编号起点", "编号步长", "编号补零位数", "模板 {num} 样式", "按父目录分组编号" })
                TestRunner.Check(texts.Any(t => t.Contains(label)) || checkLabels.Any(t => t.Contains(label)),
                    "批量重命名包含编号选项：" + label);
            TestRunner.Equal(Descendants<NumericBox>(page).Count(), 3, "批量重命名包含 3 个编号数字输入框");

            page.NumberStartBox.Value = 10;
            page.NumberStepBox.Value = 5;
            page.NumberWidthBox.Value = 3;
            PageKitSetCombo(page.NumberStyleBox, "letter");
            page.GroupNumberingCheck.IsChecked = true;
            RenameOptions opts = page.BuildOptionsForTest();
            TestRunner.Equal(opts.NumberStart, 10, "编号起点写入选项");
            TestRunner.Equal(opts.NumberStep, 5, "编号步长写入选项");
            TestRunner.Equal(opts.NumberWidth, 3, "编号补零位数写入选项");
            TestRunner.Equal(opts.NumberStyle, "letter", "模板 {num} 样式写入选项");
            TestRunner.Check(opts.GroupNumbering, "按父目录分组编号写入选项");

            TestRunner.Equal(page.PreviewGrid.Columns.Count, 5, "预览表格对齐旧版为 5 列");
            string headers = string.Join("|", page.PreviewGrid.Columns.Select(c => c.Header as string));
            TestRunner.Equal(headers, "|原文件名|新文件名|状态|备注", "预览表格列顺序对齐旧版");
            TestRunner.Check(page.PreviewGrid.Columns[3] is DataGridTemplateColumn, "预览状态列使用模板列（语义徽章）");

            string folder = Path.Combine(tempRoot, "parity-rename");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
            File.WriteAllText(Path.Combine(folder, "b.txt"), "b");
            page.SetRulesForTest(BatchRename.RulesFromJson("[{\"kind\":\"template\",\"enabled\":true,\"params\":{\"template\":\"{num:3}{ext}\"}}]"));
            RunUiTask(() => page.LoadFolderForTestAsync(folder));
            TestRunner.Equal(page.PreviewRowCount, 2, "批量重命名载入文件夹后生成 2 行预览");
            TestRunner.Check(page.ClearManualEnabled && !page.ClearManualSelected, "「清除手改」无需选中行即可用");
            TestRunner.Equal(page.ScanLabelText, "已扫描 2 个条目", "预览上方扫描计数");

            page.SeedManualStateForTest(Path.Combine(folder, "a.txt"), "manual.txt");
            TestRunner.Check(page.ManualStateCount >= 1, "手改与勾选状态已写入");
            RunUiTask(page.ClearManualForTestAsync);
            TestRunner.Equal(page.ManualStateCount, 0, "清除手改清空全部手改与勾选状态");
        }

        private static void PageKitSetCombo(ComboBox combo, string value)
        {
            foreach (object item in combo.Items)
            {
                var choice = item as Sakura.App.Pages.Choice;
                if (choice != null && choice.Value == value) { combo.SelectedItem = item; return; }
            }
            combo.SelectedValue = value;
        }

        // ---------------- 删除无音效 ----------------
        private static void RunNoSound(List<FrameworkElement> pages, AppServices services, ConfigStore config, string tempRoot)
        {
            var page = pages.OfType<NoSoundFoldersPage>().FirstOrDefault();
            TestRunner.Check(page != null, "找到删除无音效页面");
            if (page == null) return;
            var buttons = Descendants<Button>(page).ToList();
            var restore = buttons.FirstOrDefault(b => (b.Content as string) == "恢复默认关键词");
            TestRunner.Check(restore != null, "无音效页包含「恢复默认关键词」按钮");
            if (restore != null)
            {
                restore.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                string savedKeywords = config.GetString("no_sound_folders/keywords", "");
                TestRunner.Equal(savedKeywords, string.Join("\n", NoSoundFolders.DefaultKeywords), "恢复默认关键词写回配置");
            }

            var grid = Descendants<DataGrid>(page).FirstOrDefault();
            TestRunner.Check(grid != null, "无音效页存在结果表");
            if (grid != null)
            {
                TestRunner.Equal(grid.Columns.Count, 4, "无音效结果表为 4 列（# / 路径 / 关键词 / 状态）");
                TestRunner.Equal(grid.Columns[0].Header as string, "#", "无音效结果表首列为序号 #");
                TestRunner.Equal(grid.Columns[3].Header as string, "状态", "无音效结果表包含状态列");
                TestRunner.Check(grid.Columns[3] is DataGridTemplateColumn, "无音效状态列使用语义徽章模板");
            }
            TestRunner.Check(Descendants<ProgressBar>(page).Any(), "无音效页包含进度条");

            var rootBox = Descendants<TextBox>(page).FirstOrDefault();
            TestRunner.Check(rootBox != null, "无音效页存在根目录输入框");
            if (rootBox != null)
            {
                string rootPath = Path.Combine(tempRoot, "parity-nosound-root");
                Directory.CreateDirectory(rootPath);
                rootBox.Text = rootPath;
                TestRunner.Equal(config.GetString("no_sound_folders/root", ""), rootPath, "根目录写入配置 no_sound_folders/root");
                var second = new NoSoundFoldersPage(services);
                var secondBox = Descendants<TextBox>(second).FirstOrDefault();
                TestRunner.Check(secondBox != null && secondBox.Text == rootPath, "重新构造页面时恢复上次根目录");
            }

            TestRunner.Equal(NoSoundFoldersPage.TreeLabel("作品", "target"), "【待删除目标】 作品", "上下文树目标节点带【待删除目标】前缀");
            TestRunner.Equal(NoSoundFoldersPage.TreeLabel("子项", "child"), "子项（将随父文件夹一并删除）", "上下文树子节点保留随父删除提示");
            TestRunner.Equal(NoSoundFoldersPage.TreeLabel("普通", "normal"), "普通", "普通节点名称不变");
        }

        // ---------------- 按声优归类 ----------------
        private static void RunClassify(List<FrameworkElement> pages, string tempRoot)
        {
            var page = pages.OfType<ClassifyPage>().FirstOrDefault();
            TestRunner.Check(page != null, "找到按声优归类页面");
            if (page == null) return;
            var buttons = Descendants<Button>(page).ToList();
            TestRunner.Check(buttons.Any(b => (b.Content as string) == "停止"), "归类页包含停止按钮");
            TestRunner.Check(Descendants<ProgressBar>(page).Any(), "归类页包含进度条");
            var grid = Descendants<DataGrid>(page).FirstOrDefault();
            TestRunner.Check(grid != null && grid.Columns.Count == 2, "归类结果为 2 列汇总表");
            if (grid != null)
            {
                TestRunner.Equal(grid.Columns[0].Header as string, "声优文件夹", "汇总表第一列：声优文件夹");
                TestRunner.Equal(grid.Columns[1].Header as string, "收入作品数", "汇总表第二列：收入作品数");
            }

            string src = Path.Combine(tempRoot, "parity-classify-src");
            string inside = Path.Combine(src, "child");
            string sibling = Path.Combine(tempRoot, "parity-classify-target");
            Directory.CreateDirectory(inside);
            Directory.CreateDirectory(sibling);
            string title, error, sFull, tFull;
            TestRunner.Check(!ClassifyPage.ValidatePaths(src, src, out title, out error, out sFull, out tFull) && error.Contains("不能相同"),
                "归类拒绝源/目标相同");
            TestRunner.Check(!ClassifyPage.ValidatePaths(src, inside, out title, out error, out sFull, out tFull) && error.Contains("互相包含"),
                "归类拒绝目标位于源内部");
            TestRunner.Check(!ClassifyPage.ValidatePaths(inside, src, out title, out error, out sFull, out tFull) && error.Contains("互相包含"),
                "归类拒绝源位于目标内部");
            string autoTarget = Path.Combine(tempRoot, "parity-classify-auto");
            TestRunner.Check(ClassifyPage.ValidatePaths(src, autoTarget, out title, out error, out sFull, out tFull),
                "归类允许目标目录不存在（运行时自动创建）");
            string fileTarget = Path.Combine(tempRoot, "parity-classify-file");
            File.WriteAllText(fileTarget, "x");
            TestRunner.Check(!ClassifyPage.ValidatePaths(src, fileTarget, out title, out error, out sFull, out tFull) && error.Contains("不是文件夹"),
                "归类拒绝已存在的同名文件作为目标");
        }

        // ---------------- 完整性 / FLAC / 乱码 / 文件夹对比 ----------------
        private static void RunOtherFilePages(List<FrameworkElement> pages, string tempRoot)
        {
            // 完整性校验
            var integrity = pages.OfType<IntegrityCheckPage>().FirstOrDefault();
            TestRunner.Check(integrity != null, "找到完整性校验页面");
            if (integrity != null)
            {
                TestRunner.Check(Descendants<ProgressBar>(integrity).Any(), "完整性校验页包含进度条");
                TestRunner.Equal(integrity.CountLabelText, "尚未选择文件。", "完整性校验初始计数文案");
                string f1 = Path.Combine(tempRoot, "parity-integrity-1.wav");
                string f2 = Path.Combine(tempRoot, "parity-integrity-2.flac");
                File.WriteAllText(f1, "a");
                File.WriteAllText(f2, "b");
                integrity.AddPathsForTest(new[] { f1, f2 });
                TestRunner.Equal(integrity.CountLabelText, "已选择 2 个文件。", "完整性校验添加文件后更新已选择计数");
                var igrid = Descendants<DataGrid>(integrity).FirstOrDefault();
                TestRunner.Check(igrid != null && igrid.Items.Count == 2, "完整性校验结果表列出 2 个文件");
                TestRunner.Check(integrity.ImagesChecked && integrity.AudioChecked, "完整性校验默认勾选图片与音频");
                integrity.AudioChecked = false;
                string f3 = Path.Combine(tempRoot, "parity-integrity-3.wav");
                string f4 = Path.Combine(tempRoot, "parity-integrity-4.jpg");
                File.WriteAllText(f3, "c");
                File.WriteAllText(f4, "d");
                integrity.AddPathsForTest(new[] { f3, f4 });
                TestRunner.Equal(integrity.CountLabelText, "已选择 3 个文件。", "只勾图片时添加音频被跳过");
                integrity.ImagesChecked = false;
                integrity.AddPathsForTest(new[] { f4 });
                TestRunner.Equal(integrity.CountLabelText, "已选择 3 个文件。", "都不勾选时不添加任何文件");
                integrity.ImagesChecked = true;
                integrity.AudioChecked = true;
            }

            // 转为 FLAC
            var flac = pages.OfType<FlacConvertPage>().FirstOrDefault();
            TestRunner.Check(flac != null, "找到转为 FLAC 页面");
            if (flac != null)
            {
                TestRunner.Check(Descendants<ProgressBar>(flac).Any(), "FLAC 页包含进度条");
                var fgrid = Descendants<DataGrid>(flac).FirstOrDefault();
                TestRunner.Check(fgrid != null && fgrid.Columns.Count == 4, "FLAC 结果表为 4 列（无状态列）");
                if (fgrid != null)
                {
                    string headers = string.Join("|", fgrid.Columns.Select(c => c.Header as string));
                    TestRunner.Check(headers.StartsWith("源文件|目标文件|原始大小"), "FLAC 结果表列头对齐旧版：" + headers);
                    TestRunner.Check(!headers.Contains("状态"), "FLAC 结果表不再包含状态列");
                }
                var failedRow = new FlacConvertPage.Row { Target = "out.flac", Ok = false, Detail = "转码后校验失败：bad" };
                TestRunner.Equal(failedRow.TargetDisplay, "out.flac（失败）", "失败行目标文件名后追加（失败）");
                TestRunner.Check(failedRow.TargetTooltip.Contains("转码后校验失败"), "失败行悬停提示包含失败详情");
                var okRow = new FlacConvertPage.Row { Target = "out.flac", Ok = true };
                TestRunner.Equal(okRow.TargetDisplay, "out.flac", "成功行目标文件名不追加失败标记");
            }

            // 乱码恢复
            var garbled = pages.OfType<GarbledRestorePage>().FirstOrDefault();
            TestRunner.Check(garbled != null, "找到乱码恢复页面");
            if (garbled != null)
            {
                var gtexts = Descendants<TextBlock>(garbled).Select(t => t.Text).Where(t => t != null).ToList();
                TestRunner.Check(gtexts.Any(t => t.Contains("此操作不可逆") && t.Contains("备份")), "乱码恢复顶部包含不可逆与备份提示");
                var gboxes = Descendants<TextBox>(garbled).ToList();
                var resultBox = gboxes.FirstOrDefault(b => b.AcceptsReturn && b.IsReadOnly);
                var rootBox = gboxes.FirstOrDefault(b => !b.AcceptsReturn);
                TestRunner.Check(resultBox != null, "乱码恢复结果区为只读纯文本行");
                TestRunner.Check(rootBox != null, "乱码恢复存在根目录输入框");
                var runButton = Descendants<Button>(garbled).FirstOrDefault(b => (b.Content as string) == "运行");
                TestRunner.Check(runButton != null && !runButton.IsEnabled, "乱码恢复初始「运行」禁用");
                if (resultBox != null && rootBox != null)
                {
                    resultBox.Text = "旧结果";
                    rootBox.Text = Path.Combine(tempRoot, "parity-garbled-root");
                    TestRunner.Equal(resultBox.Text, "", "修改路径后清空旧测试结果");
                    var statusTexts = Descendants<TextBlock>(garbled).Select(t => t.Text).ToList();
                    TestRunner.Check(statusTexts.Any(t => t.Contains("文件夹已变更，请先测试")), "修改路径后提示重新测试");
                }
            }

            // 文件夹对比
            var compare = pages.OfType<FolderComparePage>().FirstOrDefault();
            TestRunner.Check(compare != null, "找到文件夹对比页面");
            if (compare != null)
            {
                var buttons = Descendants<Button>(compare).Select(b => b.Content as string).Where(t => t != null).ToList();
                TestRunner.Check(buttons.Contains("停止当前任务"), "对比页包含「停止当前任务」按钮");
                TestRunner.Check(Descendants<ProgressBar>(compare).Any(), "对比页包含进度条");
                var cgrid = Descendants<DataGrid>(compare).FirstOrDefault();
                TestRunner.Check(cgrid != null && cgrid.Columns.Any(c => (c.Header as string) == "状态" && c is DataGridTemplateColumn),
                    "对比结果状态列使用语义徽章模板");
                var checkCol = cgrid?.Columns.FirstOrDefault(c => c.Header as string == "");
                TestRunner.Check(checkCol != null, "对比结果保留复选框列");
            }
        }

        // ---------------- 信息补全 / 查重 / 退出等待 ----------------
        private static void RunInfoAndMisc(List<FrameworkElement> pages, AppServices services, ConfigStore config, string tempRoot)
        {
            var info = pages.OfType<InfoCompletionPage>().FirstOrDefault();
            TestRunner.Check(info != null, "找到信息补全页面");
            if (info != null)
            {
                NumericBox portBox = info.ProxyPortBox;
                TestRunner.Check(portBox != null && portBox.Minimum == 1 && portBox.Maximum == 65535, "代理端口使用 1–65535 数字步进框");
                if (portBox != null)
                {
                    portBox.Value = 8080;
                    TestRunner.Equal(config.GetInt("network/proxy_port", 0), 8080, "代理端口变更即写入配置");
                    portBox.Box.Text = "99999";
                    TestRunner.Equal(portBox.Value, 65535, "代理端口超上限自动钳制");
                    portBox.Box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
                    TestRunner.Equal(portBox.Box.Text, "65535", "代理端口失焦后文本规整");
                }
                var testButton = Descendants<Button>(info).FirstOrDefault(b => (b.Content as string) == "测试连接");
                TestRunner.Check(testButton != null, "信息补全存在测试连接按钮");

                // 输入框高度统一为 34（与代理模式下拉框一致），代理端口输入框加宽避免 5 位端口显示不全
                TestRunner.Equal(ImplicitStyleHeight(typeof(TextBox)), 34d, "输入框隐式样式固定高度 34");
                TestRunner.Equal(ImplicitStyleHeight(typeof(PasswordBox)), 34d, "密码框隐式样式固定高度 34");
                TestRunner.Equal(ImplicitStyleHeight(typeof(ComboBox)), 34d, "下拉框隐式样式固定高度 34");
                Style multilineStyle = (Style)Application.Current.FindResource("TextBox.Multiline");
                TestRunner.Check(double.IsNaN(StyleHeight(multilineStyle)), "多行文本框样式保持自适应高度");
                TestRunner.Equal(info.ProxyHostBox.Width, 180d, "代理地址输入框沿用原宽度");
                TestRunner.Check(info.ProxyPortBox.Width >= 110, $"代理端口输入框加宽（{info.ProxyPortBox.Width}）");
                double portTextWidth = info.ProxyPortBox.Width - 22 - 2 - 20;
                TestRunner.Check(portTextWidth >= 60, $"代理端口输入区可容纳 5 位端口（{portTextWidth}）");
            }

            var dup = pages.OfType<ImageDuplicatePage>().FirstOrDefault();
            TestRunner.Check(dup != null, "找到重复图片查找页面");
            if (dup != null)
            {
                var previewButton = Descendants<Button>(dup).FirstOrDefault(b => (b.Content as string) == "预览报告");
                TestRunner.Check(previewButton != null, "查重页存在预览报告按钮");
            }

            bool flag = true;
            Task.Run(async () => { await Task.Delay(80); flag = false; });
            DateTime start = DateTime.UtcNow;
            bool idle = PageKit.WaitIdleAsync(() => flag, TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            double waited = (DateTime.UtcNow - start).TotalMilliseconds;
            TestRunner.Check(idle && waited >= 60, $"退出等待工具会等待忙碌标记结束（{waited:F0}ms）");

            foreach (FrameworkElement page in pages)
            {
                var appPage = page as IAppPage;
                if (appPage == null) continue;
                bool done = appPage.ShutdownAndWaitAsync(TimeSpan.FromMilliseconds(200)).GetAwaiter().GetResult();
                TestRunner.Check(done, "页面支持退出收尾等待：" + page.GetType().Name);
            }
        }

        private static void RunUiTask(Func<Task> action)
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            try
            {
                Task task = action();
                var frame = new DispatcherFrame();
                task.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)));
                Dispatcher.PushFrame(frame);
                task.GetAwaiter().GetResult();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }
        }

        /// <summary>读取样式中 Height setter 的值（Auto 返回 NaN；未设置时沿 BasedOn 查找）。</summary>
        private static double StyleHeight(Style style)
        {
            if (style == null) return double.NaN;
            foreach (Setter setter in style.Setters.OfType<Setter>())
            {
                if (setter.Property != FrameworkElement.HeightProperty) continue;
                return setter.Value is double value ? value : double.NaN;
            }
            return style.BasedOn != null ? StyleHeight(style.BasedOn) : double.NaN;
        }

        private static double ImplicitStyleHeight(Type type)
        {
            object resource = Application.Current != null ? Application.Current.TryFindResource(type) : null;
            return StyleHeight(resource as Style);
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
