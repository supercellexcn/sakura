using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Sakura.App.Dialogs;
using Sakura.App.Services;
using Sakura.Core.Features;
using Sakura.Core.FileOps;
using Sakura.Platform;

namespace Sakura.App.Pages
{
    // ===================== 乱码恢复 =====================
    public sealed class GarbledRestorePage : UserControl, IAppPage
    {
        private readonly AppServices _services;
        private readonly PathPicker _root = new PathPicker(true, "选择需要恢复乱码的文件夹");
        private readonly Button _test;
        private readonly Button _run;
        private readonly TextBlock _status = PageKit.Text("请选择需要恢复乱码的文件夹，先「测试」再「运行」。", 12.5, false, "Brush.TextMuted");
        private readonly TextBox _resultBox;
        private bool _busy, _tested;
        private string _testedRoot = "";
        private int _validCount;
        public bool IsBusy => _busy;
        public void Shutdown() { }
        public Task<bool> ShutdownAndWaitAsync(TimeSpan timeout) { Shutdown(); return PageKit.WaitIdleAsync(() => IsBusy, timeout); }

        public GarbledRestorePage(AppServices services)
        {
            _services = services;
            Margin = new Thickness(24, 20, 24, 24);
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var configCard = PageKit.Card(new Thickness(0, 0, 0, 12));
            var config = new StackPanel();
            var warning = PageKit.Banner("此操作不可逆，请先点「测试」确认结果，并提前备份。", "Brush.WarningBg", "Brush.WarningFg");
            warning.Margin = new Thickness(0, 0, 0, 12);
            config.Children.Add(warning);
            config.Children.Add(PageKit.Field("音声根目录", _root));
            _test = PageKit.Primary("测试", OnTest);
            _run = PageKit.Primary("运行", OnRun);
            _run.Margin = new Thickness(8, 0, 0, 0);
            _run.IsEnabled = false;
            var buttons = PageKit.Toolbar(_test, _run);
            config.Children.Add(new Border { Height = 12 });
            config.Children.Add(buttons);
            config.Children.Add(new Border { Height = 8 });
            config.Children.Add(_status);
            configCard.Child = config;
            Grid.SetRow(configCard, 0);
            root.Children.Add(configCard);

            var resultCard = PageKit.Card(new Thickness(0), 10);
            var resultStack = new StackPanel();
            var resultTitle = PageKit.Text("结果", 14, true);
            resultTitle.Margin = new Thickness(0, 0, 0, 6);
            resultStack.Children.Add(resultTitle);
            _resultBox = new TextBox
            {
                Style = (Style)FindResource("TextBox.Multiline"),
                MinHeight = 260,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            resultStack.Children.Add(_resultBox);
            resultCard.Child = resultStack;
            Grid.SetRow(resultCard, 1);
            root.Children.Add(resultCard);
            Content = root;

            _root.Box.TextChanged += (s, e) =>
            {
                _tested = false;
                _validCount = 0;
                _resultBox.Text = "";
                _run.IsEnabled = false;
                PageKit.SetOk(_status, "文件夹已变更，请先测试。");
            };
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _test.IsEnabled = !busy;
            _root.Box.IsEnabled = !busy;
            _root.BrowseButton.IsEnabled = !busy;
            _run.IsEnabled = !busy && _tested && _validCount > 0;
        }

        private static string RelativePosix(string root, string path)
        {
            string rel = PathUtil.RelativeUnder(root, path);
            if (string.IsNullOrEmpty(rel)) return (path ?? "").Replace('\\', '/');
            return rel.Replace('\\', '/');
        }

        private async void OnTest(object sender, RoutedEventArgs e)
        {
            string folder = _root.Text;
            if (!Fs.DirectoryExists(folder)) { MessageDialog.Warn(PageKit.Owner(this), "路径无效", "请选择存在的文件夹。"); return; }
            SetBusy(true); PageKit.SetOk(_status, "正在扫描…");
            try
            {
                List<GarbledRenameItem> items = await Task.Run(() => GarbledRestore.CollectRenames(folder));
                int valid = items.Count(i => i.Valid);
                var lines = new List<string>
                {
                    $"测试结果（未修改）：发现 {items.Count} 个候选，其中 {valid} 个可执行。",
                    ""
                };
                if (items.Count == 0) lines.Add("没有发现需要恢复的名称。");
                else
                {
                    foreach (GarbledRenameItem item in items)
                    {
                        string suffix = item.Valid ? "" : $"    （{item.Reason}）";
                        lines.Add($"[{item.Kind}] {RelativePosix(folder, item.Path)}  ->  {item.NewName}{suffix}");
                    }
                }
                _resultBox.Text = string.Join("\n", lines);
                _tested = true; _testedRoot = folder; _validCount = valid;
                PageKit.SetOk(_status, valid > 0
                    ? $"测试完成：{valid} 项可恢复；确认后会实际修改。"
                    : "测试完成：没有可执行的修改，运行按钮保持禁用。");
            }
            catch (Exception ex) { PageKit.SetError(_status, "测试失败：" + ex.Message); }
            finally { SetBusy(false); }
        }

        private async void OnRun(object sender, RoutedEventArgs e)
        {
            string folder = _root.Text;
            if (!_tested || folder != _testedRoot || _validCount <= 0)
            {
                MessageDialog.Warn(PageKit.Owner(this), "尚未测试", "请先对当前文件夹执行测试。");
                _run.IsEnabled = false;
                return;
            }
            SetBusy(true); PageKit.SetOk(_status, "正在恢复…");
            try
            {
                List<GarbledRenameItem> items = await Task.Run(() => GarbledRestore.ApplyRenames(folder));
                int ok = 0, skipped = 0;
                var lines = new List<string>();
                foreach (GarbledRenameItem item in items)
                {
                    if (item.Status == "成功") ok++; else skipped++;
                    lines.Add($"[{item.Kind}] {RelativePosix(folder, item.Path)}  ->  {item.NewName}    （{item.Status}）");
                }
                var output = new List<string> { $"运行结果：成功 {ok}，跳过/失败 {skipped}。", "" };
                if (items.Count == 0) output.Add("没有执行任何修改。");
                else output.AddRange(lines);
                _resultBox.Text = string.Join("\n", output);
                string summary = $"处理完成：成功 {ok}，跳过/失败 {skipped}。";
                PageKit.SetOk(_status, summary);
                foreach (GarbledRenameItem item in items)
                    if (item.Status == "成功")
                        _services.LogAction("乱码恢复", "重命名", $"{item.Path} → {Path.GetDirectoryName(item.Path)}\\{item.NewName}（{item.Status}）");
                _services.LogAction("乱码恢复", "完成", summary);
                _tested = false; _validCount = 0;
            }
            catch (Exception ex) { PageKit.SetError(_status, "运行失败：" + ex.Message); }
            finally { SetBusy(false); _run.IsEnabled = false; }
        }
    }

    // ===================== 按声优归类 =====================
    public sealed class ClassifyPage : UserControl, IAppPage
    {
        public sealed class SummaryRow
        {
            public string Folder { get; set; }
            public string FolderTooltip { get; set; }
            public string CountText { get; set; }
        }

        private readonly AppServices _services;
        private readonly PathPicker _source = new PathPicker(true, "选择源目录");
        private readonly PathPicker _target = new PathPicker(true, "选择目标目录");
        private readonly Button _start, _stop;
        private readonly TextBlock _status = PageKit.Text("选择源路径与目标路径后开始归类。", 12.5, false, "Brush.TextMuted");
        private readonly ProgressBar _progress = PageKit.Progressbar();
        private readonly DataGrid _grid;
        private readonly ObservableCollection<SummaryRow> _rows = new ObservableCollection<SummaryRow>();
        private CancellationTokenSource _cts;
        private bool _busy;
        public bool IsBusy => _busy;
        public void Shutdown() { _cts?.Cancel(); }
        public Task<bool> ShutdownAndWaitAsync(TimeSpan timeout) { Shutdown(); return PageKit.WaitIdleAsync(() => IsBusy, timeout); }

        public ClassifyPage(AppServices services)
        {
            _services = services;
            Margin = new Thickness(24, 20, 24, 24);
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var card = PageKit.Card(new Thickness(0, 0, 0, 12));
            var stack = new StackPanel();
            stack.Children.Add(PageKit.Field("源路径（一级作品文件夹）", _source));
            stack.Children.Add(PageKit.Field("目标路径（声优文件夹所在目录）", _target, 10));
            stack.Children.Add(PageKit.Field("固定声优优先级（只读）", PageKit.Banner(string.Join("  ›  ", AudioClassify.CvPriority), "Brush.InputBg", "Brush.TextMuted"), 10));
            _start = PageKit.Primary("开始归类", OnStart, 100);
            _stop = PageKit.Secondary("停止", (s, e) => StopClassify(), 70, 8);
            _stop.IsEnabled = false;
            stack.Children.Add(new Border { Height = 12 });
            stack.Children.Add(PageKit.Toolbar(_start, _stop));
            _progress.Margin = new Thickness(0, 10, 0, 0);
            stack.Children.Add(_progress);
            stack.Children.Add(new Border { Height = 6 });
            stack.Children.Add(_status);
            card.Child = stack;
            root.Children.Add(card);

            var resultCard = PageKit.Card(new Thickness(0), 8);
            _grid = PageKit.Grid(
                PageKit.TextColumn("声优文件夹", "Folder", 1.4, true, "FolderTooltip"),
                PageKit.TextColumn("收入作品数", "CountText", 140));
            _grid.ItemsSource = _rows;
            resultCard.Child = _grid;
            Grid.SetRow(resultCard, 1);
            root.Children.Add(resultCard);
            Content = root;
        }

        private static void MoveDirectory(string source, string target)
        {
            try { Fs.MoveDirectory(source, target); }
            catch (IOException)
            {
                CopyDir(source, target);
                Fs.DeleteDirectory(source, true);
            }
        }

        private static void CopyDir(string source, string target)
        {
            Fs.CreateDirectory(target);
            foreach (string file in Fs.GetFiles(source)) Fs.CopyFile(file, Path.Combine(target, Path.GetFileName(file)), false);
            foreach (string dir in Fs.GetDirectories(source)) CopyDir(dir, Path.Combine(target, Path.GetFileName(dir)));
        }

        private void StopClassify()
        {
            if (_cts != null)
            {
                _cts.Cancel();
                _stop.IsEnabled = false;
                PageKit.SetOk(_status, "正在停止（当前文件夹处理完后停止）…");
            }
        }

        private void SetRunning(bool running)
        {
            _busy = running;
            _start.IsEnabled = !running;
            _stop.IsEnabled = running;
            _source.Box.IsEnabled = !running; _source.BrowseButton.IsEnabled = !running;
            _target.Box.IsEnabled = !running; _target.BrowseButton.IsEnabled = !running;
        }

        internal static bool ValidatePaths(string source, string target, out string title, out string error, out string sourceFull, out string targetFull)
        {
            title = ""; error = ""; sourceFull = ""; targetFull = "";
            if (string.IsNullOrEmpty(source) || !Fs.DirectoryExists(source)) { title = "目录无效"; error = "请选择一个存在的源路径。"; return false; }
            if (string.IsNullOrEmpty(target)) { title = "目录无效"; error = "请选择目标路径。"; return false; }
            sourceFull = PathUtil.NormalizeDirectory(source);
            targetFull = PathUtil.NormalizeDirectory(target);
            if (string.Equals(sourceFull, targetFull, StringComparison.OrdinalIgnoreCase))
            {
                title = "路径冲突"; error = "源路径与目标路径不能相同。"; return false;
            }
            if (PathUtil.IsWithin(targetFull, sourceFull) || PathUtil.IsWithin(sourceFull, targetFull))
            {
                title = "路径冲突"; error = "源路径与目标路径不能互相包含，请选择两个独立的目录。"; return false;
            }
            if (Fs.FileExists(targetFull))
            {
                title = "目录无效"; error = "目标路径已存在且不是文件夹。"; return false;
            }
            return true;
        }

        private async void OnStart(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            Window owner = PageKit.Owner(this);
            if (!ValidatePaths(_source.Text, _target.Text, out string title, out string error, out string sourceFull, out string targetFull))
            {
                MessageDialog.Warn(owner, title, error);
                return;
            }
            List<string> dirs;
            try { dirs = Fs.GetDirectories(sourceFull).OrderBy(d => Sakura.Core.Text.CaseFold.Fold(Path.GetFileName(d)), StringComparer.Ordinal).ToList(); }
            catch (Exception ex) { MessageDialog.Error(owner, "读取失败", "无法读取源目录：" + ex.Message); return; }
            var items = dirs.Select(d => new { Dir = d, Name = Path.GetFileName(d), Category = AudioClassify.ClassifyFolderName(Path.GetFileName(d)) }).ToList();
            int unknown = items.Count(i => i.Category == AudioClassify.UnknownFolder);
            string summary = $"共读取 {items.Count} 个文件夹，其中归入「未知」{unknown} 个。";
            if (items.Count == 0)
            {
                _progress.Maximum = 1; _progress.Value = 0;
                PageKit.SetOk(_status, summary + " 没有需要归类的文件夹。");
                return;
            }
            if (!MessageDialog.Confirm(owner, "确认归类", $"将把 {items.Count} 个文件夹移动到：\n{targetFull}\n\n是否继续？", kind: MessageKind.Question, defaultAccept: false))
            {
                PageKit.SetOk(_status, summary + " 已取消，未移动任何文件夹。");
                return;
            }
            _rows.Clear();
            _services.Config.Set("classify_by_voice/target", targetFull);
            _cts = new CancellationTokenSource(); CancellationToken token = _cts.Token;
            SetRunning(true);
            _progress.Maximum = Math.Max(1, items.Count);
            _progress.Value = 0;
            PageKit.SetOk(_status, summary + " 正在归类…");
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            int done = 0, failed = 0;
            try
            {
                try { Fs.CreateDirectory(targetFull); }
                catch (Exception ex) { PageKit.SetError(_status, "无法创建目标目录：" + ex.Message); return; }
                foreach (var item in items)
                {
                    if (token.IsCancellationRequested) break;
                    string voiceDir = Path.Combine(targetFull, item.Category);
                    try
                    {
                        await Task.Run(() =>
                        {
                            Fs.CreateDirectory(voiceDir);
                            string dest = AudioClassify.UniqueTargetPath(voiceDir, item.Name);
                            MoveDirectory(item.Dir, dest);
                        }, token);
                        counts.TryGetValue(item.Category, out int c);
                        counts[item.Category] = c + 1;
                        _services.LogAction("按声优归类", "移动", $"{item.Name} → {Path.Combine(voiceDir, item.Name)}（{item.Category}）");
                    }
                    catch (Exception ex)
                    {
                        if (token.IsCancellationRequested) break;
                        failed++;
                        _services.LogAction("按声优归类", "失败", $"{item.Name}：{ex.Message}");
                    }
                    done++;
                    _progress.Value = done;
                }
                _rows.Clear();
                foreach (var pair in counts.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal))
                    _rows.Add(new SummaryRow { Folder = pair.Key, FolderTooltip = Path.Combine(targetFull, pair.Key), CountText = pair.Value.ToString() });
                string countsText = counts.Count > 0 ? " " + string.Join("；", counts.OrderByDescending(p => p.Value).Select(p => $"{p.Key}：{p.Value} 个")) : "";
                if (token.IsCancellationRequested)
                    PageKit.SetOk(_status, $"已停止：归类 {done - failed} 个，失败 {failed} 个。{countsText}");
                else
                    PageKit.SetOk(_status, $"完成：归类 {done - failed} 个，失败 {failed} 个。{countsText}");
            }
            catch (Exception ex) { PageKit.SetError(_status, "归类失败：" + ex.Message); }
            finally { _cts.Dispose(); _cts = null; SetRunning(false); }
        }
    }

    // ===================== 完整性校验 =====================
    public sealed class IntegrityCheckPage : UserControl, IAppPage
    {
        public sealed class Row
        {
            public string Path { get; set; }
            public string Result { get; set; } = "待校验";
            public string Detail { get; set; } = "";
        }

        private readonly AppServices _services;
        private readonly Button _addFiles;
        private readonly Button _pickFolder;
        private readonly Button _clear;
        private readonly Button _start;
        private readonly Button _stop;
        private readonly CheckBox _imagesCheck = new CheckBox { Content = "图片", IsChecked = true };
        private readonly CheckBox _audioCheck = new CheckBox { Content = "音频", IsChecked = true };
        private readonly TextBlock _status = PageKit.Text("添加文件或选择文件夹后开始校验，支持 JPG / JPEG / PNG / WAV / MP3 / FLAC。", 12.5, false, "Brush.TextMuted");
        private readonly TextBlock _countLabel = PageKit.Caption("尚未选择文件。");
        private readonly ProgressBar _progress = PageKit.Progressbar();
        private readonly DataGrid _grid;
        private readonly ObservableCollection<Row> _rows = new ObservableCollection<Row>();
        private CancellationTokenSource _cts;
        private bool _busy;
        public bool IsBusy => _busy;
        public void Shutdown() { _cts?.Cancel(); }
        public Task<bool> ShutdownAndWaitAsync(TimeSpan timeout) { Shutdown(); return PageKit.WaitIdleAsync(() => IsBusy, timeout); }

        public IntegrityCheckPage(AppServices services)
        {
            _services = services;
            Margin = new Thickness(24, 20, 24, 24);
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var card = PageKit.Card(new Thickness(0, 0, 0, 12));
            var stack = new StackPanel();
            _addFiles = PageKit.Primary("添加文件…", OnAddFiles, 96);
            _pickFolder = PageKit.Secondary("选择文件夹", OnPickFolder, 96, 8);
            _clear = PageKit.Secondary("清空", OnClear, 70, 8);
            _start = PageKit.Primary("开始校验", OnStart, 96);
            _start.Margin = new Thickness(0, 0, 0, 0);
            _stop = PageKit.Secondary("停止", (s, e) => _cts?.Cancel(), 70, 8);
            _stop.IsEnabled = false;
            _imagesCheck.Margin = new Thickness(16, 8, 0, 0);
            _audioCheck.Margin = new Thickness(10, 8, 0, 0);
            _imagesCheck.Checked += OnScopeChanged;
            _imagesCheck.Unchecked += OnScopeChanged;
            _audioCheck.Checked += OnScopeChanged;
            _audioCheck.Unchecked += OnScopeChanged;
            stack.Children.Add(PageKit.Toolbar(_addFiles, _pickFolder, _clear, _imagesCheck, _audioCheck));
            stack.Children.Add(new Border { Height = 10 });
            var runRow = PageKit.Toolbar(_start, _stop);
            runRow.Margin = new Thickness(0, 0, 0, 8);
            stack.Children.Add(runRow);
            stack.Children.Add(_progress);
            stack.Children.Add(_countLabel);
            stack.Children.Add(_status);
            card.Child = stack;
            root.Children.Add(card);

            var resultCard = PageKit.Card(new Thickness(0), 8);
            _grid = PageKit.Grid(
                PageKit.TextColumn("文件", "Path", 2.2, true),
                PageKit.TextColumn("结果", "Result", 80),
                PageKit.TextColumn("详情", "Detail", 2, true));
            _grid.ItemsSource = _rows;
            resultCard.Child = _grid;
            Grid.SetRow(resultCard, 1);
            root.Children.Add(resultCard);
            Content = root;
            UpdateCountLabel();
        }

        private void UpdateCountLabel()
        {
            _countLabel.Text = _rows.Count == 0 ? "尚未选择文件。" : $"已选择 {_rows.Count} 个文件。";
        }

        internal string CountLabelText => _countLabel.Text;
        internal bool ImagesChecked { get => _imagesCheck.IsChecked == true; set => _imagesCheck.IsChecked = value; }
        internal bool AudioChecked { get => _audioCheck.IsChecked == true; set => _audioCheck.IsChecked = value; }
        internal void AddPathsForTest(IEnumerable<string> paths)
        {
            List<string> list = paths.ToList();
            int skipped = list.Count(p => !InScope(p));
            AddPaths(list.Where(InScope), skipped);
        }

        private bool InScope(string path) => MediaCheck.IsSupported(path, ImagesChecked, AudioChecked);

        private void OnScopeChanged(object sender, RoutedEventArgs e)
        {
            if (!ImagesChecked && !AudioChecked) PageKit.SetOk(_status, "请至少勾选图片或音频。");
        }

        private void AddPaths(IEnumerable<string> paths, int skippedUnsupported)
        {
            var existing = new HashSet<string>(_rows.Select(r => r.Path), StringComparer.OrdinalIgnoreCase);
            int added = 0;
            foreach (string path in paths)
            {
                string full = PathUtil.FullPath(path);
                if (existing.Add(full)) { _rows.Add(new Row { Path = full }); added++; }
            }
            UpdateCountLabel();
            PageKit.SetOk(_status, $"已添加 {added} 个文件，共 {_rows.Count} 个。" + (skippedUnsupported > 0 ? $" 跳过 {skippedUnsupported} 个不支持的文件。" : ""));
        }

        private void OnAddFiles(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择要校验的文件", Multiselect = true,
                Filter = "支持的媒体文件|*.jpg;*.jpeg;*.png;*.wav;*.mp3;*.flac|所有文件 (*.*)|*.*"
            };
            if (dialog.ShowDialog(PageKit.Owner(this)) != true) return;
            int skipped = dialog.FileNames.Count(p => !InScope(p));
            AddPaths(dialog.FileNames.Where(InScope), skipped);
        }

        private void OnPickFolder(object sender, RoutedEventArgs e)
        {
            bool images = ImagesChecked, audio = AudioChecked;
            if (!images && !audio) { PageKit.SetOk(_status, "请至少勾选图片或音频。"); return; }
            string folder = NativeFileDialog.PickFolder(PageKit.Owner(this), "选择要校验的文件夹");
            if (string.IsNullOrEmpty(folder)) return;
            PageKit.SetOk(_status, "正在扫描文件夹…");
            Task.Run(() => MediaCheck.CollectSupportedFiles(folder, images, audio)).ContinueWith(t =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (t.IsFaulted) { PageKit.SetError(_status, "扫描失败：" + t.Exception?.GetBaseException().Message); return; }
                    AddPaths(t.Result, 0);
                }));
            });
        }

        private void OnClear(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            _rows.Clear();
            UpdateCountLabel();
            _progress.Maximum = 1; _progress.Value = 0;
            PageKit.SetOk(_status, "列表已清空。");
        }

        private async void OnStart(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (_rows.Count == 0) { MessageDialog.Info(PageKit.Owner(this), "没有待校验文件", "请先添加文件或选择文件夹。"); return; }
            if (!_services.EnsureFfmpeg(PageKit.Owner(this))) return;
            string ffmpeg = _services.ResolvedFfmpeg();
            var items = _rows.ToList();
            foreach (Row row in items) { row.Result = "等待校验"; row.Detail = ""; }
            _grid.Items.Refresh();
            _busy = true; _cts = new CancellationTokenSource(); CancellationToken token = _cts.Token;
            SetBusyState(true);
            _progress.Maximum = Math.Max(1, items.Count);
            _progress.Value = 0;
            PageKit.SetOk(_status, $"正在校验 0/{items.Count}…");
            int passed = 0, failed = 0;
            try
            {
                for (int i = 0; i < items.Count; i++)
                {
                    if (token.IsCancellationRequested) break;
                    Row row = items[i];
                    string path = row.Path;
                    Tuple<bool, string> result = await Task.Run(() => MediaCheck.CheckFile(ffmpeg, path, 300, token), token);
                    if (token.IsCancellationRequested && !result.Item1)
                    {
                        // 取消时当前行保持「等待校验」，不写「已取消」（对齐旧版）
                        break;
                    }
                    row.Result = result.Item1 ? "通过" : "失败";
                    row.Detail = result.Item2;
                    _grid.Items.Refresh();
                    _progress.Value = i + 1;
                    if (result.Item1) { passed++; _services.LogAction("完整性校验", "校验通过", path); }
                    else if (!token.IsCancellationRequested) { failed++; _services.LogAction("完整性校验", "校验失败", path + "：" + result.Item2); }
                    PageKit.SetOk(_status, $"正在校验 {i + 1}/{items.Count}…");
                }
                string summary = token.IsCancellationRequested ? $"已停止：通过 {passed}，失败 {failed}。" : $"校验完成：通过 {passed}，失败 {failed}，共 {items.Count}。";
                if (!token.IsCancellationRequested) _services.LogAction("完整性校验", "完成", summary);
                PageKit.SetOk(_status, summary);
            }
            catch (Exception ex) { PageKit.SetError(_status, "校验失败：" + ex.Message); }
            finally { _busy = false; _cts.Dispose(); _cts = null; SetBusyState(false); }
        }

        private void SetBusyState(bool busy)
        {
            _addFiles.IsEnabled = !busy; _pickFolder.IsEnabled = !busy; _clear.IsEnabled = !busy;
            _start.IsEnabled = !busy; _stop.IsEnabled = busy;
            _imagesCheck.IsEnabled = !busy; _audioCheck.IsEnabled = !busy;
            _grid.IsEnabled = !busy;
        }
    }
}
