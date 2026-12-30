using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Sakura.App.Controls;
using Sakura.App.Dialogs;
using Sakura.App.Services;
using Sakura.Core.Features;
using Sakura.Core.FileOps;
using Sakura.Core.Imaging;
using Sakura.Platform.Imaging;

namespace Sakura.App.Pages
{
    /// <summary>重复图片查找页面（对应旧版 pages/image_duplicate.py）。</summary>
    public sealed class ImageDuplicatePage : UserControl, IAppPage
    {
        private const string Prefix = "image.duplicate/";
        private static readonly int DefaultWorkers = Math.Min(8, Math.Max(1, Environment.ProcessorCount));

        public sealed class GroupRow
        {
            public int Index { get; set; }
            public string Group => (Index + 1).ToString(CultureInfo.InvariantCulture);
            public string KeepPath { get; set; } = "";
            public string Duplicates { get; set; } = "";
            public string MeanSsim { get; set; } = "";
            public string MinSsim { get; set; } = "";
            public string Status { get; set; } = "";
        }

        private readonly AppServices _services;
        private readonly string _cachePath;
        private readonly PathPicker _dirA = new PathPicker(true, "选择要查重的文件夹（必填）");
        private readonly PathPicker _dirB = new PathPicker(true, "可选：对比文件夹，留空即单文件夹查重");
        private readonly CheckBox _recursive = new CheckBox { Content = "包含子文件夹", IsChecked = true };
        private readonly TextBox _extensions = new TextBox { Text = DuplicateFileTools.DefaultExtensionsText };
        private readonly TextBox _workers = new TextBox { Width = 64 };
        private readonly CheckBox _useCache = new CheckBox { Content = "使用哈希缓存", IsChecked = true };
        private readonly Button _clearCache;
        private readonly TextBlock _cacheInfo = PageKit.Text("", 12, false, "Brush.TextMuted");
        private readonly Button _advancedButton;
        private readonly StackPanel _advancedPanel = new StackPanel();
        private readonly TextBox _thrMean = new TextBox { Width = 70 };
        private readonly TextBox _thrMin = new TextBox { Width = 70 };
        private readonly TextBox _thrArea = new TextBox { Width = 70 };
        private readonly TextBox _thrPixel = new TextBox { Width = 70 };
        private readonly TextBox _thrPhash = new TextBox { Width = 70 };
        private readonly TextBox _thrDhash = new TextBox { Width = 70 };
        private readonly Button _restoreDefaults;
        private readonly Button _start, _stop, _preview, _export;
        private readonly ProgressBar _progress = new ProgressBar { Minimum = 0, Maximum = 1, Value = 0 };
        private readonly TextBlock _status = PageKit.Text("选择主文件夹后点击「开始查找」；结果可导出或在应用内预览。", 12.5, false, "Brush.TextMuted");
        private readonly Dictionary<string, TextBlock> _metrics = new Dictionary<string, TextBlock>(StringComparer.Ordinal);
        private readonly DataGrid _table;
        private readonly ObservableCollection<GroupRow> _rows = new ObservableCollection<GroupRow>();
        private readonly ContextMenu _rowMenu = new ContextMenu();

        private bool _busy;
        private CancellationTokenSource _cts;
        private DuplicateScanResult _result;
        private List<DuplicateGroup> _groups = new List<DuplicateGroup>();
        private List<string> _groupStatus = new List<string>();
        private readonly HashSet<string> _trashed = new HashSet<string>(StringComparer.Ordinal);
        private DuplicatePreviewWindow _previewWindow;

        public bool IsBusy => _busy;

        public Task<bool> ShutdownAndWaitAsync(TimeSpan timeout) { Shutdown(); return PageKit.WaitIdleAsync(() => IsBusy, timeout); }

        public void Shutdown()
        {
            try { _cts?.Cancel(); } catch { }
            if (_previewWindow != null)
            {
                try { _previewWindow.ForceClose(); } catch { }
                _previewWindow = null;
            }
        }

        public ImageDuplicatePage(AppServices services)
        {
            _services = services;
            _cachePath = services.Config.GetString(Prefix + "cache_path", "");
            if (string.IsNullOrEmpty(_cachePath)) _cachePath = Sakura.Core.Configuration.AppPaths.ImageHashCacheFile;
            Margin = new Thickness(24, 20, 24, 24);
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            var root = new StackPanel();

            // ===================== 扫描范围 =====================
            var scopeCard = PageKit.Card(new Thickness(0, 0, 0, 10), 14);
            var scope = new StackPanel();
            scope.Children.Add(PageKit.Text("扫描范围", 14, true));
            var scopeDesc = PageKit.Caption("主文件夹必填；第二个文件夹留空时只在主文件夹内查重。");
            scopeDesc.Margin = new Thickness(0, 3, 0, 10);
            scope.Children.Add(scopeDesc);
            scope.Children.Add(PageKit.Field("主文件夹", _dirA));
            scope.Children.Add(PageKit.Field("对比文件夹（可选）", _dirB, 10));
            var options = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            _recursive.Margin = new Thickness(0, 0, 16, 0);
            _recursive.VerticalAlignment = VerticalAlignment.Bottom;
            options.Children.Add(_recursive);
            var extBox = PageKit.Field("图片扩展名（空格或逗号分隔）", _extensions);
            extBox.Width = 420;
            _extensions.ToolTip = "留空时使用默认集合；多写或少写都会影响扫描范围。";
            options.Children.Add(extBox);
            scope.Children.Add(options);
            scopeCard.Child = scope;
            root.Children.Add(scopeCard);

            // ===================== 性能与判定 =====================
            var settingsCard = PageKit.Card(new Thickness(0, 0, 0, 10), 14);
            var settings = new StackPanel();
            settings.Children.Add(PageKit.Text("性能与判定", 14, true));
            var perfRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            var workersField = PageKit.Field("工作线程数", _workers);
            workersField.Margin = new Thickness(0, 0, 16, 0);
            _workers.ToolTip = "同时计算哈希 / 校验候选对的工作线程数，改动会自动保存。";
            perfRow.Children.Add(workersField);
            _useCache.VerticalAlignment = VerticalAlignment.Bottom;
            _useCache.Margin = new Thickness(0, 0, 12, 8);
            perfRow.Children.Add(_useCache);
            _clearCache = PageKit.Secondary("清空缓存", (s, e) => ClearCache(), 82, 0);
            _clearCache.VerticalAlignment = VerticalAlignment.Bottom;
            _clearCache.Margin = new Thickness(0, 0, 0, 2);
            perfRow.Children.Add(_clearCache);
            settings.Children.Add(perfRow);
            _cacheInfo.Margin = new Thickness(0, 10, 0, 0);
            _cacheInfo.TextTrimming = TextTrimming.CharacterEllipsis;
            settings.Children.Add(_cacheInfo);

            _advancedButton = PageKit.Secondary("高级判定阈值  ▸", (s, e) => ToggleAdvanced(), 150, 0);
            _advancedButton.Margin = new Thickness(0, 10, 0, 0);
            _advancedButton.HorizontalAlignment = HorizontalAlignment.Left;
            settings.Children.Add(_advancedButton);

            _advancedPanel.Margin = new Thickness(0, 10, 0, 0);
            _advancedPanel.Visibility = Visibility.Collapsed;
            var thrGrid = new Grid();
            for (int i = 0; i < 2; i++) thrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int r = 0; r < 3; r++) thrGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AddThreshold(thrGrid, 0, 0, "平均 SSIM ≥（%）", _thrMean);
            AddThreshold(thrGrid, 0, 1, "局部最小 SSIM ≥（%）", _thrMin);
            AddThreshold(thrGrid, 1, 0, "最大差异区域 <（px）", _thrArea);
            AddThreshold(thrGrid, 1, 1, "像素灰度差 >", _thrPixel);
            AddThreshold(thrGrid, 2, 0, "pHash 容差 ≤（位）", _thrPhash);
            AddThreshold(thrGrid, 2, 1, "精细哈希容差 ≤（位）", _thrDhash);
            _advancedPanel.Children.Add(thrGrid);
            var tolHint = PageKit.Caption("容差 0 = 哈希必须完全相等（与参考脚本一致）；精细哈希容差同时作用于 dHash / wHash / colorHash，调大可找出 JPEG 重存等轻微差异，最终仍由第三层 SSIM 严格把关。");
            tolHint.Margin = new Thickness(0, 8, 0, 0);
            _advancedPanel.Children.Add(tolHint);
            _restoreDefaults = PageKit.Secondary("恢复默认", (s, e) => RestoreDefaults(), 82, 0);
            _restoreDefaults.Margin = new Thickness(0, 10, 0, 0);
            _restoreDefaults.HorizontalAlignment = HorizontalAlignment.Left;
            _advancedPanel.Children.Add(_restoreDefaults);
            settings.Children.Add(_advancedPanel);

            _start = PageKit.Primary("开始查找", OnStart, 92);
            _stop = PageKit.Secondary("停止", (s, e) => OnStop(), 64, 0);
            _preview = PageKit.Secondary("预览报告", async (s, e) => await OpenPreviewAsync(0), 84, 0);
            _export = PageKit.Secondary("导出结果", (s, e) => Export(), 84, 0);
            _stop.IsEnabled = false; _preview.IsEnabled = false; _export.IsEnabled = false;
            var actions = PageKit.Toolbar(_start, _stop, _preview, _export);
            actions.Margin = new Thickness(0, 12, 0, 0);
            foreach (UIElement child in actions.Children)
            {
                if (child is FrameworkElement element) element.Margin = new Thickness(0, 0, 8, 0);
            }
            settings.Children.Add(actions);
            settingsCard.Child = settings;
            root.Children.Add(settingsCard);

            // ===================== 进度 =====================
            var progressCard = PageKit.Card(new Thickness(0, 0, 0, 10), 12);
            var progressStack = new StackPanel();
            _progress.Margin = new Thickness(0, 0, 0, 8);
            progressStack.Children.Add(_progress);
            progressStack.Children.Add(_status);
            progressCard.Child = progressStack;
            root.Children.Add(progressCard);

            // ===================== 结果 =====================
            var resultCard = PageKit.Card(new Thickness(0), 14);
            var resultPanel = new StackPanel();
            resultPanel.Children.Add(PageKit.Text("重复图片", 14, true));
            var metricsGrid = new Grid { Margin = new Thickness(0, 10, 0, 10) };
            for (int i = 0; i < 5; i++) metricsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            string[] metricNames = { "图片数", "缓存命中", "同桶候选对", "精筛候选对", "重复组" };
            for (int i = 0; i < metricNames.Length; i++)
            {
                var value = PageKit.Text("0", 20, true);
                _metrics[metricNames[i]] = value;
                AddStat(metricsGrid, i, metricNames[i], value);
            }
            resultPanel.Children.Add(metricsGrid);

            _table = PageKit.Grid(
                PageKit.TextColumn("组", "Group", 56),
                PageKit.TextColumn("建议保留", "KeepPath", 2.0, true),
                PageKit.TextColumn("重复图片", "Duplicates", 2.0, true),
                PageKit.TextColumn("平均 SSIM", "MeanSsim", 104),
                PageKit.TextColumn("局部最小 SSIM", "MinSsim", 118),
                PageKit.StatusColumn("状态", "Status", 96));
            _table.ItemsSource = _rows;
            _table.Height = 320;
            _table.IsReadOnly = true;
            _table.MouseDoubleClick += OnTableDoubleClick;
            _table.PreviewMouseRightButtonDown += OnTableRightButtonDown;
            _table.ContextMenu = _rowMenu;
            _table.ContextMenuOpening += OnTableContextMenuOpening;
            resultPanel.Children.Add(_table);
            resultCard.Child = resultPanel;
            root.Children.Add(resultCard);

            scroll.Content = root;
            Content = scroll;

            LoadSettings();
            RefreshCacheInfo();
            SetRunning(false);
        }

        private static void AddThreshold(Grid grid, int row, int column, string label, TextBox box)
        {
            var panel = PageKit.Field(label, box);
            panel.Margin = new Thickness(0, 0, column == 0 ? 16 : 0, 8);
            Grid.SetRow(panel, row);
            Grid.SetColumn(panel, column);
            grid.Children.Add(panel);
        }

        private static void AddStat(Grid parent, int column, string label, TextBlock value)
        {
            var card = PageKit.Card(new Thickness(0, 0, column == 4 ? 0 : 8, 0), 10);
            var stack = new StackPanel();
            stack.Children.Add(PageKit.Text(label, 12, false, "Brush.TextMuted"));
            stack.Children.Add(value);
            card.Child = stack;
            Grid.SetColumn(card, column);
            parent.Children.Add(card);
        }

        private void SetMetric(string name, string value)
        {
            if (_metrics.TryGetValue(name, out TextBlock block)) block.Text = value;
        }

        private void ResetMetrics()
        {
            foreach (string name in _metrics.Keys.ToList()) SetMetric(name, "0");
        }

        // ===================== 设置持久化 =====================
        private void LoadSettings()
        {
            var config = _services.Config;
            _dirA.Text = config.GetString(Prefix + "dir_a", "");
            _dirB.Text = config.GetString(Prefix + "dir_b", "");
            _recursive.IsChecked = config.GetBool(Prefix + "recursive", true);
            string ext = config.GetString(Prefix + "extensions", DuplicateFileTools.DefaultExtensionsText);
            _extensions.Text = string.IsNullOrEmpty(ext) ? DuplicateFileTools.DefaultExtensionsText : ext;
            _workers.Text = Clamp(config.GetInt(Prefix + "workers", DefaultWorkers), 1, 32).ToString(CultureInfo.InvariantCulture);
            _useCache.IsChecked = config.GetBool(Prefix + "use_cache", true);
            _thrMean.Text = Clamp(config.GetInt(Prefix + "thr_mean", 99), 50, 100).ToString(CultureInfo.InvariantCulture);
            _thrMin.Text = Clamp(config.GetInt(Prefix + "thr_min", 85), 0, 100).ToString(CultureInfo.InvariantCulture);
            _thrArea.Text = Clamp(config.GetInt(Prefix + "thr_area", 80), 0, 100000).ToString(CultureInfo.InvariantCulture);
            _thrPixel.Text = Clamp(config.GetInt(Prefix + "thr_pixel", 10), 0, 255).ToString(CultureInfo.InvariantCulture);
            _thrPhash.Text = Clamp(config.GetInt(Prefix + "thr_phash", 2), 0, 7).ToString(CultureInfo.InvariantCulture);
            _thrDhash.Text = Clamp(config.GetInt(Prefix + "thr_dhash", 2), 0, 7).ToString(CultureInfo.InvariantCulture);
        }

        private void SaveSettings()
        {
            var config = _services.Config;
            config.Set(Prefix + "dir_a", _dirA.Text);
            config.Set(Prefix + "dir_b", _dirB.Text);
            config.Set(Prefix + "recursive", _recursive.IsChecked == true);
            config.Set(Prefix + "extensions", _extensions.Text ?? "");
            config.Set(Prefix + "workers", ReadInt(_workers, DefaultWorkers, 1, 32));
            config.Set(Prefix + "use_cache", _useCache.IsChecked == true);
            config.Set(Prefix + "thr_mean", ReadInt(_thrMean, 99, 50, 100));
            config.Set(Prefix + "thr_min", ReadInt(_thrMin, 85, 0, 100));
            config.Set(Prefix + "thr_area", ReadInt(_thrArea, 80, 0, 100000));
            config.Set(Prefix + "thr_pixel", ReadInt(_thrPixel, 10, 0, 255));
            config.Set(Prefix + "thr_phash", ReadInt(_thrPhash, 2, 0, 7));
            config.Set(Prefix + "thr_dhash", ReadInt(_thrDhash, 2, 0, 7));
        }

        private static int Clamp(int value, int min, int max) => Math.Max(min, Math.Min(max, value));

        private static int ReadInt(TextBox box, int fallback, int min, int max)
        {
            if (!int.TryParse((box.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
                value = fallback;
            return Clamp(value, min, max);
        }

        private DuplicateScanConfig BuildConfig()
        {
            return new DuplicateScanConfig
            {
                FolderA = _dirA.Text,
                FolderB = _dirB.Text,
                Recursive = _recursive.IsChecked == true,
                Extensions = DuplicateFileTools.ParseExtensions(_extensions.Text),
                Workers = ReadInt(_workers, DefaultWorkers, 1, 32),
                UseCache = _useCache.IsChecked == true,
                CachePath = _cachePath,
                Thresholds = new Thresholds
                {
                    SsimMean = ReadInt(_thrMean, 99, 50, 100) / 100.0,
                    SsimMin = ReadInt(_thrMin, 85, 0, 100) / 100.0,
                    LocalPixel = ReadInt(_thrPixel, 10, 0, 255),
                    LocalMinArea = ReadInt(_thrArea, 80, 0, 100000),
                    PhashTolerance = ReadInt(_thrPhash, 2, 0, 7),
                    FineTolerance = ReadInt(_thrDhash, 2, 0, 7)
                }
            };
        }

        // ===================== 交互 =====================
        private void ToggleAdvanced()
        {
            bool show = _advancedPanel.Visibility != Visibility.Visible;
            _advancedPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            _advancedButton.Content = show ? "高级判定阈值  ▾" : "高级判定阈值  ▸";
        }

        private void RestoreDefaults()
        {
            _thrMean.Text = "99"; _thrMin.Text = "85"; _thrArea.Text = "80";
            _thrPixel.Text = "10"; _thrPhash.Text = "2"; _thrDhash.Text = "2";
            PageKit.SetOk(_status, "已恢复默认判定阈值。");
        }

        private void RefreshCacheInfo()
        {
            var cache = new HashCache(_cachePath);
            cache.Load();
            _cacheInfo.Text = $"缓存：{cache.Count} 条 · {_cachePath}";
            _cacheInfo.ToolTip = _cachePath;
        }

        private void ClearCache()
        {
            if (_busy) return;
            bool confirmed = MessageDialog.Confirm(PageKit.Owner(this), "清空哈希缓存",
                "确定要清空本机保存的哈希缓存吗？",
                "只会删除缓存文件，不会改动任何图片；下次查找会重新计算全部哈希。",
                "清空", "取消", false);
            if (!confirmed) return;
            bool ok = new HashCache(_cachePath).Clear();
            RefreshCacheInfo();
            PageKit.SetOk(_status, ok ? "缓存已清空。" : "缓存清空失败，请检查文件是否被占用。");
            _services.LogAction("重复图片查找", ok ? "清空哈希缓存" : "清空哈希缓存失败");
        }

        private void SetRunning(bool running)
        {
            _start.IsEnabled = !running;
            _stop.IsEnabled = running;
            _preview.IsEnabled = !running && _groups.Count > 0 && !BusyButton.IsBusy(_preview);
            _export.IsEnabled = !running && _groups.Count > 0;
            _dirA.Box.IsEnabled = !running; _dirA.BrowseButton.IsEnabled = !running;
            _dirB.Box.IsEnabled = !running; _dirB.BrowseButton.IsEnabled = !running;
            _recursive.IsEnabled = !running;
            _extensions.IsEnabled = !running;
            _workers.IsEnabled = !running;
            _useCache.IsEnabled = !running;
            _clearCache.IsEnabled = !running;
            _advancedButton.IsEnabled = !running;
            _advancedPanel.IsEnabled = !running;
            _restoreDefaults.IsEnabled = !running;
            _table.IsEnabled = !running;
        }

        private void OnStop()
        {
            if (!_busy || _cts == null) return;
            _cts.Cancel();
            _stop.IsEnabled = false;
            PageKit.SetOk(_status, "正在停止（当前批次完成后停止）");
        }

        private async void OnStart(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            string dirA = _dirA.Text;
            string dirB = _dirB.Text;
            if (string.IsNullOrEmpty(dirA)) { PageKit.SetError(_status, "请先选择主文件夹。"); return; }
            if (dirB.Length > 0 && !Fs.DirectoryExists(dirB)) { PageKit.SetError(_status, "对比文件夹不存在，请重新选择或留空。"); return; }
            if (!Fs.DirectoryExists(dirA)) { PageKit.SetError(_status, "主文件夹不存在，请重新选择。"); return; }

            SaveSettings();
            DuplicateScanConfig config = BuildConfig();
            if (_previewWindow != null) { try { _previewWindow.ForceClose(); } catch { } _previewWindow = null; }
            _groups = new List<DuplicateGroup>();
            _groupStatus = new List<string>();
            _trashed.Clear();
            _result = null;
            _rows.Clear();
            ResetMetrics();
            _progress.Maximum = 1; _progress.Value = 0;
            PageKit.SetOk(_status, "正在扫描文件");
            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;
            _busy = true;
            SetRunning(true);

            try
            {
                DuplicateScanResult result = await Task.Run(() => DuplicateScanner.RunScan(
                    config,
                    WicImageDecoder.DecodeRgb,
                    (stage, done, total) => Dispatcher.BeginInvoke(new Action(() => OnStage(stage, done, total))),
                    () => token.IsCancellationRequested));
                OnScanned(result);
            }
            catch (Exception ex)
            {
                PageKit.SetError(_status, "查找失败：" + ex.Message);
            }
            finally
            {
                _cts.Dispose();
                _cts = null;
                _busy = false;
                SetRunning(false);
                if (_groups.Count == 0) { _progress.Maximum = 1; _progress.Value = 0; }
                else { _progress.Maximum = 1; _progress.Value = 1; }
            }
        }

        private void OnStage(string name, int done, int total)
        {
            if (total > 0)
            {
                _progress.Maximum = total;
                _progress.Value = Math.Max(0, Math.Min(done, total));
                PageKit.SetOk(_status, $"{name}：{done}/{total}");
            }
            else
            {
                _progress.Maximum = 1;
                _progress.Value = 0;
                PageKit.SetOk(_status, name);
            }
        }

        private void OnScanned(DuplicateScanResult result)
        {
            _result = result;
            _groups = result.Groups.ToList();
            _groupStatus = Enumerable.Repeat("等待确认", _groups.Count).ToList();
            SetMetric("图片数", result.TotalFiles.ToString(CultureInfo.InvariantCulture));
            SetMetric("缓存命中", result.CacheHits.ToString(CultureInfo.InvariantCulture));
            SetMetric("同桶候选对", result.CandidatePairs.ToString(CultureInfo.InvariantCulture));
            SetMetric("精筛候选对", result.FilteredPairs.ToString(CultureInfo.InvariantCulture));
            SetMetric("重复组", _groups.Count.ToString(CultureInfo.InvariantCulture));
            RebuildRows();
            RefreshCacheInfo();
            _preview.IsEnabled = !_busy && _groups.Count > 0;
            _export.IsEnabled = !_busy && _groups.Count > 0;

            if (!string.IsNullOrEmpty(result.Error))
            {
                PageKit.SetError(_status, result.Error);
                MessageDialog.Error(PageKit.Owner(this), "查找失败", result.Error);
            }
            else if (result.Cancelled)
            {
                PageKit.SetOk(_status, $"已停止：已扫描 {result.TotalFiles} 张图片，耗时 {result.Elapsed.ToString("F1", CultureInfo.InvariantCulture)} 秒。");
            }
            else
            {
                string warningText = result.WarningTotal > 0 ? $"，警告 {result.WarningTotal} 条" : "";
                PageKit.SetOk(_status,
                    $"完成：{result.TotalFiles} 张图片，缓存命中 {result.CacheHits} 张，重算 {result.Computed} 张；" +
                    $"三层判定：第一层同桶 {result.CandidatePairs} 对 → 第二层精筛 {result.FilteredPairs} 对 → 第三层确认 {result.ConfirmedPairs} 对 → " +
                    $"{_groups.Count} 组重复{warningText}，耗时 {result.Elapsed.ToString("F1", CultureInfo.InvariantCulture)} 秒。");
            }
            LogScan(result);
        }

        private void RebuildRows()
        {
            _rows.Clear();
            for (int index = 0; index < _groups.Count; index++)
            {
                DuplicateGroup group = _groups[index];
                ImageInfo keep = group.KeepImage;
                List<ImageInfo> duplicates = group.Duplicates();
                string names = string.Join("、", duplicates.Select(image => Path.GetFileName(image.Path)));
                _rows.Add(new GroupRow
                {
                    Index = index,
                    KeepPath = keep != null ? keep.Path : "",
                    Duplicates = $"{duplicates.Count} 张 · {names}",
                    MeanSsim = group.MeanSsim().ToString("F6", CultureInfo.InvariantCulture),
                    MinSsim = group.MinSsim().ToString("F6", CultureInfo.InvariantCulture),
                    Status = index < _groupStatus.Count ? _groupStatus[index] : "等待确认"
                });
            }
        }

        private void LogScan(DuplicateScanResult result)
        {
            string action = $"扫描完成：图片 {result.TotalFiles}，缓存命中 {result.CacheHits}，重复组 {result.Groups.Count}{(result.Cancelled ? "（已停止）" : "")}";
            List<string> items;
            if (!string.IsNullOrEmpty(result.Error))
            {
                items = new List<string> { result.Error };
            }
            else if (result.Groups.Count == 0)
            {
                items = new List<string> { "未发现重复图片。" };
            }
            else
            {
                items = new List<string>();
                for (int index = 0; index < result.Groups.Count; index++)
                {
                    DuplicateGroup group = result.Groups[index];
                    ImageInfo keep = group.KeepImage;
                    string duplicates = string.Join(" | ", group.Duplicates().Select(image => image.Path));
                    items.Add($"第 {index + 1} 组 | 保留：{(keep != null ? keep.Path : "—")} | 重复：{duplicates}");
                }
            }
            _services.LogAction("重复图片查找", action, items);
        }

        // ===================== 表格交互 =====================
        private static DataGridRow RowFromSource(DependencyObject source)
        {
            DependencyObject node = source;
            while (node != null)
            {
                if (node is DataGridRow row) return row;
                node = node is Visual || node is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(node)
                    : LogicalTreeHelper.GetParent(node);
            }
            return null;
        }

        private void OnTableDoubleClick(object sender, MouseButtonEventArgs e)
        {
            DataGridRow row = RowFromSource(e.OriginalSource as DependencyObject);
            if (row?.Item is GroupRow group) OpenPreview(group.Index);
        }

        private void OnTableRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            DataGridRow row = RowFromSource(e.OriginalSource as DependencyObject);
            if (row != null) row.IsSelected = true;
        }

        private void OnTableContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            _rowMenu.Items.Clear();
            if (!(_table.SelectedItem is GroupRow row))
            {
                e.Handled = true;
                return;
            }
            var previewItem = new MenuItem { Header = "预览这一组" };
            previewItem.Click += (s, args) => OpenPreview(row.Index);
            var openItem = new MenuItem { Header = "打开保留项所在文件夹" };
            openItem.Click += (s, args) => OpenKeepFolder(row.Index);
            var copyItem = new MenuItem { Header = "复制保留项路径" };
            copyItem.Click += (s, args) => CopyKeepPath(row.Index);
            _rowMenu.Items.Add(previewItem);
            _rowMenu.Items.Add(openItem);
            _rowMenu.Items.Add(copyItem);
        }

        private ImageInfo KeepOf(int index)
        {
            if (index < 0 || index >= _groups.Count) return null;
            return _groups[index].KeepImage;
        }

        private void OpenKeepFolder(int index)
        {
            ImageInfo keep = KeepOf(index);
            if (keep == null) return;
            try
            {
                string folder = Path.GetDirectoryName(keep.Path);
                if (!string.IsNullOrEmpty(folder))
                    ExplorerHelper.OpenFolder(folder);
            }
            catch (Exception ex) { _services.LogAction("重复图片查找", "打开文件夹失败", ex.Message); }
        }

        private void CopyKeepPath(int index)
        {
            ImageInfo keep = KeepOf(index);
            if (keep == null) return;
            try { Clipboard.SetText(keep.Path); } catch { }
        }

        // ===================== 导出 / 预览 =====================
        private void Export()
        {
            if (_groups.Count == 0)
            {
                PageKit.SetOk(_status, "暂无结果可导出，请先执行查找。");
                return;
            }
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "导出查重结果",
                Filter = "CSV 表格 (*.csv)|*.csv|JSON 报告 (*.json)|*.json",
                FileName = "duplicate_images.csv"
            };
            try { dialog.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } catch { }
            if (dialog.ShowDialog(PageKit.Owner(this)) != true) return;
            if (DuplicateScanner.ExportReport(_groups, dialog.FileName))
            {
                PageKit.SetOk(_status, "结果已导出：" + dialog.FileName);
                _services.LogAction("重复图片查找", "导出查重结果：" + dialog.FileName);
            }
            else
            {
                MessageDialog.Error(PageKit.Owner(this), "导出失败", "无法写入文件：" + dialog.FileName);
            }
        }

        private async Task OpenPreviewAsync(int row)
        {
            if (_groups.Count == 0)
            {
                PageKit.SetOk(_status, "暂无重复图片可预览。");
                return;
            }
            if (BusyButton.IsBusy(_preview)) return;
            BusyButton.Set(_preview, true, "准备预览…");
            _preview.IsEnabled = false;
            try
            {
                // 先让按钮切换到忙碌态并完成一次渲染，再同步构建预览窗口
                await Dispatcher.Yield(DispatcherPriority.Render);
                OpenPreviewCore(row);
            }
            finally
            {
                BusyButton.Set(_preview, false);
                _preview.IsEnabled = !_busy && _groups.Count > 0;
            }
        }

        private void OpenPreview(int row)
        {
            OpenPreviewCore(row);
        }

        private void OpenPreviewCore(int row)
        {
            if (_groups.Count == 0)
            {
                PageKit.SetOk(_status, "暂无重复图片可预览。");
                return;
            }
            row = Math.Max(0, Math.Min(row, _groups.Count - 1));
            try
            {
                if (_previewWindow == null)
                {
                    _previewWindow = new DuplicatePreviewWindow(_services);
                    _previewWindow.Trashed += OnPreviewTrashed;
                }
                Thresholds thresholds = BuildConfig().Thresholds;
                _previewWindow.SetGroups(_groups, _trashed, thresholds, _result);
                _previewWindow.SelectGroup(row);
                if (_previewWindow.WindowState == WindowState.Minimized) _previewWindow.WindowState = WindowState.Normal;
                _previewWindow.Show();
                _previewWindow.Activate();
            }
            catch (Exception ex)
            {
                PageKit.SetError(_status, "无法打开预览：" + ex.Message);
            }
        }

        private void OnPreviewTrashed(Dictionary<string, bool> outcomes)
        {
            var results = new Dictionary<string, bool>(outcomes);
            var success = new HashSet<string>(results.Where(pair => pair.Value).Select(pair => pair.Key), StringComparer.Ordinal);
            foreach (string path in success) _trashed.Add(path);
            int deleted = results.Count(pair => pair.Value);
            if (success.Count > 0)
            {
                _groups = DuplicateGroups.RemovePaths(_groups, _trashed);
                _groupStatus = Enumerable.Repeat("等待确认", _groups.Count).ToList();
                if (_result != null) _result.Groups = _groups.ToList();
                SetMetric("重复组", _groups.Count.ToString(CultureInfo.InvariantCulture));
                RebuildRows();
            }
            else if (results.Count > 0)
            {
                for (int i = 0; i < _groupStatus.Count; i++) _groupStatus[i] = "清理失败";
                RebuildRows();
            }
            else
            {
                RebuildRows();
            }
            PageKit.SetOk(_status, $"已清理 {deleted} 个文件（本地项进回收站，网络位置为永久删除），失败 {results.Count - deleted} 个。");
            _preview.IsEnabled = !_busy && _groups.Count > 0;
            _export.IsEnabled = !_busy && _groups.Count > 0;
        }
    }
}
