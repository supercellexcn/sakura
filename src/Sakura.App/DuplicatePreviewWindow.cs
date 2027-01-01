using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sakura.App.Controls;
using Sakura.App.Dialogs;
using Sakura.App.Pages;
using Sakura.App.Services;
using Sakura.Core.FileOps;
using Sakura.Core.Imaging;
using Sakura.Platform;

namespace Sakura.App
{
    /// <summary>重复图片对比预览窗口（对应旧版 pages/image_duplicate_preview.py）。</summary>
    public sealed class DuplicatePreviewWindow : Window
    {
        public event Action<Dictionary<string, bool>> Trashed;

        private const int ThumbEdge = 300;
        private const int ThumbCacheLimit = 60;

        private readonly AppServices _services;
        private readonly WindowKit.Shell _shell;
        private readonly List<DuplicateGroup> _groups = new List<DuplicateGroup>();
        private readonly HashSet<string> _removedPaths = new HashSet<string>(StringComparer.Ordinal);
        private Thresholds _thresholds = new Thresholds();
        private DuplicateScanResult _scanResult;
        private readonly Dictionary<int, int> _deleteChoice = new Dictionary<int, int>();
        private readonly Dictionary<string, BitmapSource> _thumbCache = new Dictionary<string, BitmapSource>(StringComparer.Ordinal);
        private readonly List<string> _thumbOrder = new List<string>();
        private readonly List<CheckBox> _currentChecks = new List<CheckBox>();
        private int _current;
        private int _iconToken;
        private bool _forceClose, _fillingList, _syncingChecks;

        private readonly TextBlock _counter = PageKit.Text("0 组", 12.5, false, "Brush.TextMuted");
        private readonly TextBlock _footer = PageKit.Text("选择左侧的重复组查看对比。", 12.5, false, "Brush.TextMuted");
        private readonly Button _prevButton, _nextButton, _exportButton, _trashCurrent, _trashLow, _trashAll, _closeButton;
        private readonly ListBox _list = new ListBox { Padding = new Thickness(2) };
        private readonly StackPanel _contentPanel = new StackPanel();
        private Grid _diagnosticTable;
        private readonly ScrollViewer _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

        internal int GroupCount => _groups.Count;
        internal int ListItemCount => _list.Items.Count;
        internal int CurrentIndex => _current;
        internal string FooterText => _footer.Text;
        internal string CounterText => _counter.Text;
        internal int CardCheckCount => _currentChecks.Count;
        internal Grid DiagnosticTable => _diagnosticTable;

        public DuplicatePreviewWindow(AppServices services)
        {
            _services = services ?? throw new ArgumentNullException(nameof(services));
            Title = "重复图片预览 — sakura";
            Width = 1320; Height = 820; MinWidth = 1200; MinHeight = 600;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            _shell = WindowKit.Attach(this, "重复图片预览", Hide, true);
            try { Icon = BitmapFrame.Create(new Uri("pack://application:,,,/sakura;component/Assets/sakura.ico")); } catch { }

            var body = new Grid { Margin = new Thickness(18, 16, 18, 16) };
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var title = PageKit.Text("重复图片预览", 15, true);
            header.Children.Add(title);
            _counter.VerticalAlignment = VerticalAlignment.Center;
            _counter.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(_counter, 1);
            header.Children.Add(_counter);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            _prevButton = PageKit.Secondary("上一组", (s, e) => SelectGroup(_current - 1), 84, 0);
            _nextButton = PageKit.Secondary("下一组", (s, e) => SelectGroup(_current + 1), 84, 0);
            _exportButton = PageKit.Secondary("导出结果", (s, e) => Export(), 84, 0);
            _trashCurrent = PageKit.Primary("清理当前组", (s, e) => Trash(false), 96);
            _trashLow = PageKit.Primary("删除画质较低的一组", (s, e) => TrashLowQuality(), 150);
            _trashLow.ToolTip = "按文件大小优先、大小相同比分辨率，删除每组中画质较低的那张";
            _trashAll = PageKit.Primary("清理全部组", (s, e) => Trash(true), 96);
            _closeButton = PageKit.Secondary("关闭", (s, e) => Hide(), 64, 0);
            foreach (Button b in new[] { _prevButton, _nextButton, _exportButton, _trashCurrent, _trashLow, _trashAll, _closeButton })
            {
                b.Margin = new Thickness(0, 0, 8, 0);
                b.MinWidth = Math.Max(b == _trashLow ? 150 : 96, b.MinWidth);
                buttons.Children.Add(b);
            }
            Grid.SetColumn(buttons, 3);
            header.Children.Add(buttons);
            Grid.SetRow(header, 0);
            body.Children.Add(header);

            var split = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var leftPanel = new StackPanel();
            var listLabel = PageKit.Caption("重复组");
            listLabel.Margin = new Thickness(0, 0, 0, 6);
            leftPanel.Children.Add(listLabel);
            var listCard = new Border { Padding = new Thickness(4), Child = _list };
            listCard.SetResourceReference(FrameworkElement.StyleProperty, "Card");
            leftPanel.Children.Add(listCard);
            _list.SelectionChanged += (s, e) =>
            {
                if (_fillingList) return;
                int index = _list.SelectedIndex;
                if (index >= 0 && index < _groups.Count)
                {
                    _current = index;
                    RenderGroup();
                }
            };
            Grid.SetColumn(leftPanel, 0);
            split.Children.Add(leftPanel);

            _scroll.Content = _contentPanel;
            Grid.SetColumn(_scroll, 2);
            split.Children.Add(_scroll);
            Grid.SetRow(split, 1);
            body.Children.Add(split);

            _footer.Margin = new Thickness(0, 10, 0, 0);
            _footer.TextWrapping = TextWrapping.Wrap;
            Grid.SetRow(_footer, 2);
            body.Children.Add(_footer);

            _shell.Body.Children.Add(body);
            UpdateButtons();
            RenderEmpty();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!_forceClose)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnClosing(e);
        }

        public void ForceClose()
        {
            _forceClose = true;
            try { if (IsVisible) Close(); } catch { }
        }

        // ===================== 数据 =====================
        public void SetGroups(IList<DuplicateGroup> groups, ISet<string> trashedPaths, Thresholds thresholds, DuplicateScanResult scanResult)
        {
            _thresholds = thresholds ?? new Thresholds();
            _scanResult = scanResult;
            _removedPaths.Clear();
            if (trashedPaths != null) foreach (string path in trashedPaths) _removedPaths.Add(path);
            _deleteChoice.Clear();
            _groups.Clear();
            if (groups != null)
            {
                foreach (DuplicateGroup group in groups)
                {
                    ImageInfo keep = group.KeepImage;
                    string keepPath = keep != null ? keep.Path : "";
                    var images = new List<ImageInfo>();
                    foreach (ImageInfo image in group.Images)
                        if (!_removedPaths.Contains(image.Path)) images.Add(image);
                    if (images.Count < 2) continue;
                    int keepIndex = 0;
                    for (int i = 0; i < images.Count; i++)
                        if (images[i].Path == keepPath) { keepIndex = i; break; }
                    var diagnostics = new List<PairDiagnostic>();
                    foreach (PairDiagnostic diag in group.Diagnostics)
                        if (!_removedPaths.Contains(diag.Left) && !_removedPaths.Contains(diag.Right)) diagnostics.Add(diag);
                    _groups.Add(new DuplicateGroup { Images = images, Keep = keepIndex, Diagnostics = diagnostics });
                }
            }
            _current = 0;
            FillList();
        }

        public void SelectGroup(int row)
        {
            if (_groups.Count == 0)
            {
                _current = 0;
                RenderEmpty();
                return;
            }
            _current = Math.Max(0, Math.Min(row, _groups.Count - 1));
            if (_list.SelectedIndex != _current) _list.SelectedIndex = _current;
            else RenderGroup();
        }

        // ===================== 列表与渲染 =====================
        private void FillList()
        {
            _iconToken++;
            _fillingList = true;
            _list.Items.Clear();
            var pending = new List<Tuple<Image, string>>();
            for (int row = 0; row < _groups.Count; row++)
            {
                DuplicateGroup group = _groups[row];
                ImageInfo keep = group.KeepImage;
                string name = keep != null ? Path.GetFileName(keep.Path) : "—";
                var panel = new StackPanel { Orientation = Orientation.Horizontal };
                var thumbBorder = new Border { Width = 44, Height = 44, CornerRadius = Radius("Radius.Small"), ClipToBounds = true };
                thumbBorder.SetResourceReference(Border.BackgroundProperty, "Brush.InputBg");
                var image = new Image { Width = 42, Height = 42, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                thumbBorder.Child = image;
                panel.Children.Add(thumbBorder);
                var text = new TextBlock
                {
                    Text = $"第 {row + 1} 组  ·  {group.Images.Count} 张\n保留：{name}",
                    FontSize = 12, Width = 140, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                text.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text");
                panel.Children.Add(text);
                _list.Items.Add(new ListBoxItem { Content = panel, ToolTip = keep != null ? keep.Path : "" });
                if (keep != null) pending.Add(Tuple.Create(image, keep.Path));
            }
            if (_groups.Count > 0) _list.SelectedIndex = Math.Min(_current, _groups.Count - 1);
            _fillingList = false;
            if (_groups.Count > 0) _current = Math.Min(_current, _groups.Count - 1);
            UpdateButtons();
            if (pending.Count > 0)
            {
                int token = _iconToken;
                LoadListIcons(token, pending);
            }
            if (_groups.Count > 0) RenderGroup();
            else RenderEmpty();
        }

        private void LoadListIcons(int token, List<Tuple<Image, string>> pending)
        {
            Task.Run(() =>
            {
                try
                {
                    foreach (Tuple<Image, string> entry in pending)
                    {
                        BitmapSource thumb = ImageLoader.LoadThumbnail(entry.Item2, 44);
                        if (thumb == null) continue;
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (token != _iconToken) return;
                            entry.Item1.Source = thumb;
                        }));
                    }
                }
                catch (Exception) { }
            });
        }

        private void UpdateButtons()
        {
            bool has = _groups.Count > 0;
            _prevButton.IsEnabled = has;
            _nextButton.IsEnabled = has;
            _exportButton.IsEnabled = has;
            _trashCurrent.IsEnabled = has;
            _trashLow.IsEnabled = has;
            _trashAll.IsEnabled = has;
            _counter.Text = $"共 {_groups.Count} 组";
        }

        private void RenderEmpty()
        {
            _contentPanel.Children.Clear();
            _currentChecks.Clear();
            var box = new StackPanel { Margin = new Thickness(40, 60, 40, 0), HorizontalAlignment = HorizontalAlignment.Center };
            var title = PageKit.Text("暂无可预览的重复组", 15, true);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            box.Children.Add(title);
            var hint = PageKit.Caption("执行查找后打开预览，或清理完的组已从列表移除。");
            hint.Margin = new Thickness(0, 6, 0, 0);
            hint.HorizontalAlignment = HorizontalAlignment.Center;
            box.Children.Add(hint);
            _contentPanel.Children.Add(box);
            _footer.Text = "暂无可预览的重复组。";
        }

        private void RenderGroup()
        {
            if (_current < 0 || _current >= _groups.Count) return;
            DuplicateGroup group = _groups[_current];
            _contentPanel.Children.Clear();
            _currentChecks.Clear();
            _contentPanel.Children.Add(BuildDiagnostic(group));

            var grid = new Grid { Margin = new Thickness(0, 0, 0, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int rows = (group.Images.Count + 1) / 2;
            for (int r = 0; r < rows; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            int defaultChoice = DuplicateGroups.LowestQualityIndex(group.Images);
            int choice = _deleteChoice.TryGetValue(_current, out int saved) && saved >= 0 && saved < group.Images.Count ? saved : defaultChoice;
            _deleteChoice[_current] = choice;
            var checks = new List<CheckBox>();
            for (int index = 0; index < group.Images.Count; index++)
            {
                ImageInfo image = group.Images[index];
                Border card = BuildImageCard(image, index, index == group.Keep, Thumbnail(image.Path, ThumbEdge), FolderLine(image), index == choice, out CheckBox deleteCheck);
                checks.Add(deleteCheck);
                Grid.SetRow(card, index / 2);
                Grid.SetColumn(card, index % 2);
                grid.Children.Add(card);
            }
            for (int index = 0; index < checks.Count; index++)
            {
                int captured = index;
                CheckBox box = checks[index];
                box.Checked += (s, e) =>
                {
                    if (_syncingChecks) return;
                    _deleteChoice[_current] = captured;
                    _syncingChecks = true;
                    foreach (CheckBox other in _currentChecks) if (!ReferenceEquals(other, box)) other.IsChecked = false;
                    _syncingChecks = false;
                    UpdateReleaseFooter();
                };
                box.Unchecked += (s, e) =>
                {
                    if (_syncingChecks) return;
                    _syncingChecks = true;
                    box.IsChecked = true;
                    _syncingChecks = false;
                    _deleteChoice[_current] = captured;
                    UpdateReleaseFooter();
                };
            }
            _currentChecks.AddRange(checks);
            _contentPanel.Children.Add(grid);
            UpdateReleaseFooter();
        }

        private void UpdateReleaseFooter()
        {
            if (_current < 0 || _current >= _groups.Count) return;
            DuplicateGroup group = _groups[_current];
            int choice = _deleteChoice.TryGetValue(_current, out int saved) && saved >= 0 && saved < group.Images.Count
                ? saved : DuplicateGroups.LowestQualityIndex(group.Images);
            long size = choice >= 0 && choice < group.Images.Count ? group.Images[choice].FileSize : 0;
            _footer.Text = $"第 {_current + 1}/{_groups.Count} 组 · 本组选中 1 张删除，预计释放 {DuplicateFileTools.FormatSize(size)}。";
        }

        private string FolderLine(ImageInfo image)
        {
            DuplicateScanResult result = _scanResult;
            if (result == null) return "";
            if (!result.PathToStat.TryGetValue(image.Path, out FolderStat stat) || stat == null) return "";
            string other = result.FolderScope == "roots" ? "另一文件夹" : "其它目录";
            string percent = (stat.Ratio * 100.0).ToString("F0", CultureInfo.InvariantCulture) + "%";
            return $"所在文件夹：{stat.Label}  ·  共 {stat.Total} 张图片 / {stat.Duplicated} 张存在于{other}（{percent}）";
        }

        private Border BuildDiagnostic(DuplicateGroup group)
        {
            Border card = PageKit.Card(new Thickness(0, 0, 0, 12), 14);
            var panel = new StackPanel();
            var title = PageKit.Text("三层判定诊断", 13.5, true);
            title.Margin = new Thickness(0, 0, 0, 8);
            panel.Children.Add(title);
            var rows = new (string Name, string Value, string Limit, bool Passed)[]
            {
                ("第一层 pHash 分桶", "同桶（汉明距离 0）", "完全相同", true),
                ("第二层 精细哈希", "dHash / wHash / colorHash", "三项全部相同", true),
                ("第三层 平均 SSIM", group.MeanSsim().ToString("F6", CultureInfo.InvariantCulture), "≥ " + _thresholds.SsimMean.ToString("F2", CultureInfo.InvariantCulture), group.MeanSsim() >= _thresholds.SsimMean),
                ("第三层 局部最小 SSIM", group.MinSsim().ToString("F6", CultureInfo.InvariantCulture), "≥ " + _thresholds.SsimMin.ToString("F2", CultureInfo.InvariantCulture), group.MinSsim() >= _thresholds.SsimMin),
                ("第三层 最大连通差异区域", group.MaxArea().ToString(CultureInfo.InvariantCulture) + " px", "< " + _thresholds.LocalMinArea.ToString(CultureInfo.InvariantCulture) + " px", group.MaxArea() < _thresholds.LocalMinArea),
                ("组内通过的重复对", group.Diagnostics.Count.ToString(CultureInfo.InvariantCulture) + " 对", "—", true)
            };
            // 紧凑布局：每行两条诊断，每条 4 列（名称 / 数值 / 阈值 / 徽章），两组之间留固定间隔
            const int groupColumns = 4;
            const int gapColumn = groupColumns;
            var table = new Grid();
            for (int c = 0; c < groupColumns * 2 + 1; c++)
                table.ColumnDefinitions.Add(new ColumnDefinition { Width = c == gapColumn ? new GridLength(28) : GridLength.Auto });
            int rowCount = (rows.Length + 1) / 2;
            for (int r = 0; r < rowCount; r++) table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i < rows.Length; i++)
            {
                int row = i / 2;
                int col = (i % 2) * (groupColumns + 1);
                var name = PageKit.Caption(rows[i].Name);
                name.VerticalAlignment = VerticalAlignment.Center;
                name.Margin = new Thickness(0, 4, 12, 4);
                Grid.SetRow(name, row);
                Grid.SetColumn(name, col);
                table.Children.Add(name);
                var value = PageKit.Text(rows[i].Value, 12.5, false, "Brush.Text");
                value.TextWrapping = TextWrapping.Wrap;
                value.VerticalAlignment = VerticalAlignment.Center;
                value.Margin = new Thickness(0, 4, 12, 4);
                Grid.SetRow(value, row);
                Grid.SetColumn(value, col + 1);
                table.Children.Add(value);
                var limit = PageKit.Caption(rows[i].Limit);
                limit.VerticalAlignment = VerticalAlignment.Center;
                limit.Margin = new Thickness(0, 4, 12, 4);
                Grid.SetRow(limit, row);
                Grid.SetColumn(limit, col + 2);
                table.Children.Add(limit);
                Border badge = Badge(rows[i].Passed ? "通过" : "未通过", rows[i].Passed ? "Brush.SuccessBg" : "Brush.DangerBg", rows[i].Passed ? "Brush.SuccessFg" : "Brush.DangerFg");
                badge.VerticalAlignment = VerticalAlignment.Center;
                badge.Margin = new Thickness(0, 4, 0, 4);
                Grid.SetRow(badge, row);
                Grid.SetColumn(badge, col + 3);
                table.Children.Add(badge);
            }
            _diagnosticTable = table;
            panel.Children.Add(table);
            card.Child = panel;
            return card;
        }

        private static CornerRadius Radius(string key)
        {
            object value = Application.Current != null ? Application.Current.TryFindResource(key) : null;
            return value is CornerRadius radius ? radius : new CornerRadius(8);
        }

        private static Border Badge(string text, string bgKey, string fgKey)
        {
            var tb = new TextBlock { Text = text, FontSize = 11.5 };
            tb.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
            var border = new Border
            {
                CornerRadius = Radius("Radius.Small"),
                Padding = new Thickness(8, 3, 8, 3),
                Child = tb,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            border.SetResourceReference(Border.BackgroundProperty, bgKey);
            return border;
        }

        private Border BuildImageCard(ImageInfo image, int index, bool isKeep, BitmapSource thumb, string folderLine, bool isDeleteChoice, out CheckBox deleteCheck)
        {
            Border card = PageKit.Card(new Thickness(index % 2 == 0 ? 0 : 6, 0, index % 2 == 0 ? 6 : 0, 12), 12);
            var stack = new StackPanel();
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Border badge = Badge(isKeep ? "建议保留" : "重复图片", isKeep ? "Brush.SuccessBg" : "Brush.WarningBg", isKeep ? "Brush.SuccessFg" : "Brush.WarningFg");
            badge.VerticalAlignment = VerticalAlignment.Center;
            top.Children.Add(badge);
            deleteCheck = new CheckBox
            {
                Content = "删除", IsChecked = isDeleteChoice, VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "选择本组要删除的那一张；本地文件进回收站，网络位置为永久删除。"
            };
            Grid.SetColumn(deleteCheck, 2);
            top.Children.Add(deleteCheck);
            stack.Children.Add(top);

            Button folderButton = PageKit.Secondary("删除此文件夹中所有已存在的", (s, e) => CleanFolder(image.Path), 200);
            folderButton.HorizontalAlignment = HorizontalAlignment.Left;
            folderButton.Margin = new Thickness(0, 8, 0, 0);
            folderButton.ToolTip = "删除该图片所属文件夹里所有已在对面文件夹存在的图片；本地文件进回收站，网络位置为永久删除。";
            stack.Children.Add(folderButton);

            var thumbBorder = new Border
            {
                Height = ThumbEdge, Margin = new Thickness(0, 10, 0, 0), CornerRadius = Radius("Radius.Small"),
                Cursor = Cursors.Hand, ClipToBounds = true, BorderThickness = new Thickness(1),
                ToolTip = "双击查看大图（可缩放、拖动、全屏）"
            };
            thumbBorder.SetResourceReference(Border.BackgroundProperty, "Brush.InputBg");
            thumbBorder.SetResourceReference(Border.BorderBrushProperty, "Brush.InputBorder");
            thumbBorder.MouseLeftButtonDown += (s, e) => { if (e.ClickCount == 2) { OpenViewer(); e.Handled = true; } };
            if (thumb != null)
            {
                var img = new Image { Source = thumb, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                thumbBorder.Child = img;
            }
            else
            {
                var fail = PageKit.Text("无法预览（文件损坏或格式不受支持）", 12.5, false, "Brush.TextMuted");
                fail.HorizontalAlignment = HorizontalAlignment.Center;
                fail.VerticalAlignment = VerticalAlignment.Center;
                thumbBorder.Child = fail;
            }
            stack.Children.Add(thumbBorder);

            var pathText = new TextBlock { Text = image.Path, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 8, 0, 0), ToolTip = image.Path };
            pathText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text");
            stack.Children.Add(pathText);
            if (!string.IsNullOrEmpty(folderLine))
            {
                var statText = PageKit.Caption(folderLine);
                statText.Margin = new Thickness(0, 4, 0, 0);
                statText.ToolTip = folderLine;
                stack.Children.Add(statText);
            }
            string modified = image.ModifiedSeconds != 0.0 ? FormatModifiedMinute(image.ModifiedSeconds) : "";
            string ext = Path.GetExtension(image.Path).TrimStart('.').ToUpperInvariant();
            if (ext.Length == 0) ext = "—";
            string metaText = $"分辨率 {image.Width} × {image.Height}  ·  体积 {DuplicateFileTools.FormatSize(image.FileSize)}  ·  格式 {ext}"
                + (modified.Length > 0 ? $"  ·  修改于 {modified}" : "");
            var meta = PageKit.Caption(metaText);
            meta.Margin = new Thickness(0, 4, 0, 0);
            stack.Children.Add(meta);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            Button openButton = PageKit.Secondary("打开所在文件夹", (s, e) => OpenFolder(image.Path), 118, 0);
            Button zoomButton = PageKit.Secondary("查看大图", (s, e) => OpenViewer(), 80, 8);
            actions.Children.Add(openButton);
            actions.Children.Add(zoomButton);
            stack.Children.Add(actions);

            card.Child = stack;
            return card;
        }

        private static string FormatModifiedMinute(double mtime)
        {
            try
            {
                var epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                return epoch.AddSeconds(mtime).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            }
            catch (Exception) { return ""; }
        }

        // ===================== 缩略图缓存 =====================
        private BitmapSource Thumbnail(string path, int edge)
        {
            string key = edge + "|" + path;
            if (_thumbCache.TryGetValue(key, out BitmapSource cached)) return cached;
            BitmapSource image = ImageLoader.LoadThumbnail(path, edge);
            if (image == null) return null;
            if (_thumbOrder.Count >= ThumbCacheLimit)
            {
                string oldest = _thumbOrder[0];
                _thumbOrder.RemoveAt(0);
                _thumbCache.Remove(oldest);
            }
            _thumbCache[key] = image;
            _thumbOrder.Add(key);
            return image;
        }

        private void RemoveThumbsFor(string path)
        {
            string suffix = "|" + path;
            for (int i = _thumbOrder.Count - 1; i >= 0; i--)
            {
                if (!_thumbOrder[i].EndsWith(suffix, StringComparison.Ordinal)) continue;
                _thumbCache.Remove(_thumbOrder[i]);
                _thumbOrder.RemoveAt(i);
            }
        }

        // ===================== 交互 =====================
        private void OpenFolder(string path)
        {
            try
            {
                string folder = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(folder))
                    Sakura.App.Services.ExplorerHelper.OpenFolder(folder);
            }
            catch (Exception ex) { _services.LogAction("重复图片查找", "打开文件夹失败", ex.Message); }
        }

        private void OpenViewer()
        {
            if (_current < 0 || _current >= _groups.Count) return;
            DuplicateGroup group = _groups[_current];
            List<string> paths = group.Images.Select(image => image.Path).ToList();
            List<string> roles = new List<string>();
            for (int index = 0; index < paths.Count; index++)
                roles.Add(index == group.Keep ? "建议保留" : $"重复图片 {index}");
            List<BitmapSource> fallbacks = paths.Select(path => Thumbnail(path, ThumbEdge)).ToList();
            var dialog = new ImageViewerWindow(paths, roles, fallbacks) { Owner = this };
            dialog.ShowDialog();
        }

        private int DefaultChoice(DuplicateGroup group) => DuplicateGroups.LowestQualityIndex(group.Images);

        private string TargetForGroup(int index, DuplicateGroup group)
        {
            int choice = _deleteChoice.TryGetValue(index, out int saved) ? saved : DefaultChoice(group);
            if (choice < 0 || choice >= group.Images.Count) choice = DefaultChoice(group);
            if (choice >= 0 && choice < group.Images.Count) return group.Images[choice].Path;
            return null;
        }

        private List<string> CollectTargets(bool allGroups)
        {
            if (allGroups)
            {
                var targets = new List<string>();
                for (int index = 0; index < _groups.Count; index++)
                {
                    string path = TargetForGroup(index, _groups[index]);
                    if (!string.IsNullOrEmpty(path) && !targets.Contains(path)) targets.Add(path);
                }
                return targets;
            }
            if (_current >= 0 && _current < _groups.Count)
            {
                string path = TargetForGroup(_current, _groups[_current]);
                return string.IsNullOrEmpty(path) ? new List<string>() : new List<string> { path };
            }
            return new List<string>();
        }

        private void TrashLowQuality()
        {
            var targets = new List<string>();
            foreach (DuplicateGroup group in _groups)
            {
                int index = DefaultChoice(group);
                if (index >= 0 && index < group.Images.Count && !targets.Contains(group.Images[index].Path))
                    targets.Add(group.Images[index].Path);
            }
            if (targets.Count == 0)
            {
                _footer.Text = "没有可清理的低画质图片。";
                return;
            }
            ExecuteCleanup(targets, "按画质规则（文件大小优先，大小相同比分辨率）");
        }

        private void Trash(bool allGroups)
        {
            List<string> targets = CollectTargets(allGroups);
            if (targets.Count == 0)
            {
                _footer.Text = "没有勾选任何待清理的图片。";
                return;
            }
            ExecuteCleanup(targets);
        }

        private string StatKey(string path)
        {
            DuplicateScanResult result = _scanResult;
            if (result == null) return null;
            return result.PathToStat.TryGetValue(path, out FolderStat stat) && stat != null ? stat.Path : null;
        }

        private void CleanFolder(string imagePath)
        {
            DuplicateScanResult result = _scanResult;
            if (result == null)
            {
                _footer.Text = "缺少扫描统计，无法按文件夹清理。";
                return;
            }
            if (!result.PathToStat.TryGetValue(imagePath, out FolderStat stat) || stat == null)
            {
                _footer.Text = "未找到该图片所属文件夹的统计信息。";
                return;
            }
            var active = new HashSet<string>(StringComparer.Ordinal);
            foreach (DuplicateGroup group in _groups)
            {
                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (ImageInfo image in group.Images)
                {
                    string key = StatKey(image.Path);
                    if (!string.IsNullOrEmpty(key)) keys.Add(key);
                }
                if (keys.Count <= 1) continue;
                foreach (ImageInfo image in group.Images) active.Add(image.Path);
            }
            if (!result.FolderDuplicates.TryGetValue(stat.Path, out List<string> dups)) dups = new List<string>();
            var candidates = dups.Where(path => active.Contains(path) && !_removedPaths.Contains(path)).ToList();
            if (candidates.Count == 0)
            {
                _footer.Text = $"「{stat.Label}」中没有仍在对面存在的图片可清理。";
                return;
            }
            ExecuteCleanup(candidates, $"文件夹「{stat.Label}」中有 {candidates.Count} 张图片已在对面文件夹存在");
        }

        private void ExecuteCleanup(IList<string> targets, string context = "")
        {
            List<string> unique = targets.Distinct().ToList();
            if (unique.Count == 0) return;
            var networkPaths = new HashSet<string>(unique.Where(path => PathUtil.IsNetworkPath(path)), StringComparer.Ordinal);
            int localCount = unique.Count - networkPaths.Count;
            string prefix = string.IsNullOrEmpty(context) ? "" : context + "。\n";
            string warning, action, text;
            if (networkPaths.Count > 0)
            {
                warning = "⚠️ 网络位置没有回收站，这部分文件删除后无法恢复！";
                action = "确认清理";
                text = prefix + $"即将清理 {unique.Count} 个图片文件：{localCount} 个移入回收站（可恢复），{networkPaths.Count} 个位于网络位置，将永久删除且无法恢复。";
            }
            else
            {
                warning = "";
                action = "移入回收站";
                text = prefix + $"即将把 {unique.Count} 个图片文件移入系统回收站（可恢复）。";
            }
            string informative = (warning.Length > 0 ? warning + "\n\n" : "")
                + "执行前会核对文件大小与修改时间，有变化的文件会被跳过；完整清单会写入日志。";
            string key = MessageDialog.Show(PageKit.Owner(this), new MessageDialogOptions
            {
                Kind = MessageKind.Warning,
                Title = networkPaths.Count > 0 ? "确认清理（含永久删除）" : "确认移入回收站",
                Text = text,
                InformativeText = informative,
                DetailPaths = unique,
                Buttons = new[]
                {
                    new MessageButton(action, "yes", MessageButtonRole.Accept),
                    new MessageButton("取消", "no", MessageButtonRole.Reject)
                },
                DefaultButtonKey = "no",
                Width = 620
            });
            if (key != "yes") return;

            var infos = new Dictionary<string, ImageInfo>(StringComparer.Ordinal);
            foreach (DuplicateGroup group in _groups)
                foreach (ImageInfo image in group.Images) infos[image.Path] = image;
            var outcomes = new Dictionary<string, bool>(StringComparer.Ordinal);
            var errors = new Dictionary<string, string>(StringComparer.Ordinal);
            var permanent = new HashSet<string>(StringComparer.Ordinal);
            foreach (string path in unique)
            {
                infos.TryGetValue(path, out ImageInfo info);
                try
                {
                    if (!Fs.FileExists(path)) throw new FileNotFoundException("找不到文件");
                    long size = Fs.GetFileLength(path);
                    double mtime = DuplicateScanner.UnixSeconds(Fs.GetLastWriteTimeUtc(path));
                    bool changed = info != null && (size != info.FileSize || Math.Abs(mtime - info.ModifiedSeconds) > 0.001);
                    if (changed)
                    {
                        outcomes[path] = false;
                        errors[path] = "预览后文件已被修改，已跳过";
                        continue;
                    }
                    RemoveThumbsFor(path);
                    if (networkPaths.Contains(path))
                    {
                        Tuple<bool, string> deleted = DuplicateFileTools.DeletePermanently(path);
                        outcomes[path] = deleted.Item1;
                        if (deleted.Item1) permanent.Add(path);
                        else errors[path] = deleted.Item2;
                    }
                    else
                    {
                        Tuple<bool, string> trashed = ShellFileOperations.MoveFileToTrash(path);
                        outcomes[path] = trashed.Item1;
                        if (!trashed.Item1) errors[path] = trashed.Item2;
                    }
                }
                catch (Exception ex)
                {
                    outcomes[path] = false;
                    errors[path] = ex.Message;
                }
            }

            var succeeded = new HashSet<string>(outcomes.Where(pair => pair.Value).Select(pair => pair.Key), StringComparer.Ordinal);
            if (succeeded.Count > 0) _removedPaths.UnionWith(succeeded);
            ApplyRemoved(succeeded);
            List<string> emptyDirs = DuplicateFileTools.RemoveEmptyDirs(
                succeeded.OrderBy(path => path, StringComparer.Ordinal).ToList(),
                _scanResult != null ? _scanResult.Roots : new List<string>());
            Trashed?.Invoke(outcomes);
            LogTrash(outcomes, errors, permanent, emptyDirs);

            int failed = outcomes.Count - succeeded.Count;
            var parts = new List<string> { $"已清理 {succeeded.Count} 个文件" };
            parts.Add(permanent.Count > 0 ? $"其中 {permanent.Count} 个网络位置文件已永久删除" : "均移入回收站（可恢复）");
            if (emptyDirs.Count > 0) parts.Add($"顺带删除 {emptyDirs.Count} 个已清空的文件夹");
            if (failed > 0) parts.Add($"失败 {failed} 个（详情见日志）");
            _footer.Text = string.Join("，", parts) + "。";
        }

        private void ApplyRemoved(ISet<string> removed)
        {
            if (removed == null || removed.Count == 0) return;
            var rebuilt = new List<DuplicateGroup>();
            foreach (DuplicateGroup group in _groups)
            {
                ImageInfo keep = group.KeepImage;
                string keepPath = keep != null ? keep.Path : "";
                var images = new List<ImageInfo>();
                foreach (ImageInfo image in group.Images)
                    if (!removed.Contains(image.Path)) images.Add(image);
                if (images.Count < 2) continue;
                int keepIndex = 0;
                for (int i = 0; i < images.Count; i++)
                    if (images[i].Path == keepPath) { keepIndex = i; break; }
                var diagnostics = new List<PairDiagnostic>();
                foreach (PairDiagnostic diag in group.Diagnostics)
                    if (!removed.Contains(diag.Left) && !removed.Contains(diag.Right)) diagnostics.Add(diag);
                rebuilt.Add(new DuplicateGroup { Images = images, Keep = keepIndex, Diagnostics = diagnostics });
            }
            _groups.Clear();
            _groups.AddRange(rebuilt);
            _deleteChoice.Clear();
            _current = Math.Min(_current, Math.Max(0, _groups.Count - 1));
            FillList();
        }

        private void LogTrash(Dictionary<string, bool> outcomes, Dictionary<string, string> errors, HashSet<string> permanent, List<string> emptyDirs)
        {
            var items = new List<string>();
            foreach (KeyValuePair<string, bool> pair in outcomes)
            {
                string path = pair.Key;
                if (!pair.Value)
                    items.Add($"失败：{path}（{(errors.TryGetValue(path, out string reason) ? reason : "未知原因")}）");
                else if (permanent.Contains(path))
                    items.Add($"已永久删除（网络位置，不可恢复）：{path}");
                else
                    items.Add($"已移入回收站：{path}");
            }
            foreach (string folder in emptyDirs) items.Add($"已删除空文件夹：{folder}");
            int succeeded = outcomes.Count(pair => pair.Value);
            string action = $"清理重复图片：成功 {succeeded}（其中永久删除 {permanent.Count}），删除空文件夹 {emptyDirs.Count}，失败 {outcomes.Count - succeeded}";
            if (items.Count == 0) items.Add("没有选中的文件");
            _services.LogAction("重复图片查找", action, items);
        }

        private void Export()
        {
            if (_groups.Count == 0)
            {
                _footer.Text = "暂无结果可导出。";
                return;
            }
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "导出查重结果",
                Filter = "CSV 表格 (*.csv)|*.csv|JSON 报告 (*.json)|*.json",
                FileName = "duplicate_images.csv"
            };
            try { dialog.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } catch { }
            Window owner = IsVisible ? this : null;
            if (dialog.ShowDialog(owner) != true) return;
            if (DuplicateScanner.ExportReport(_groups, dialog.FileName))
            {
                _footer.Text = "结果已导出：" + dialog.FileName;
                _services.LogAction("重复图片查找", "导出查重结果：" + dialog.FileName);
            }
            else
            {
                MessageDialog.Error(owner, "导出失败", "无法写入文件：" + dialog.FileName);
            }
        }
    }
}
