using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Sakura.App.Dialogs;
using Sakura.App.Services;
using Sakura.Core.Configuration;
using Sakura.Core.Features;

namespace Sakura.App.Pages
{
    public sealed class FolderComparePage : UserControl, IAppPage
    {
        public sealed class Row
        {
            public bool Checked { get; set; }
            public bool CanCheck { get; set; }
            public string Side { get; set; }
            public string Direction { get; set; }
            public string RelativeRaw { get; set; }
            public string Relative { get; set; }
            public bool Folded { get; set; }
            public string SourceFolder { get; set; }
            public string TargetFolder { get; set; }
            public string Status { get; set; }
        }

        private readonly AppServices _services;
        private readonly PathPicker _rootA = new PathPicker(true, "选择文件夹 A");
        private readonly PathPicker _rootB = new PathPicker(true, "选择文件夹 B");
        private readonly ComboBox _mode;
        private readonly Button _compare, _stop;
        private readonly Button _moveA, _moveB, _moveSelected, _selectAll, _selectNone;
        private readonly TextBlock _status = PageKit.Text("选择两个文件夹后开始对比。", 12.5, false, "Brush.TextMuted");
        private readonly ProgressBar _progress = PageKit.Progressbar();
        private readonly TextBlock _statA = PageKit.Text("0", 20, true);
        private readonly TextBlock _statB = PageKit.Text("0", 20, true);
        private readonly TextBlock _statDone = PageKit.Text("0", 20, true);
        private readonly TextBlock _statSkipped = PageKit.Text("0", 20, true);
        private readonly TextBlock _statFailed = PageKit.Text("0", 20, true);
        private readonly DataGrid _grid;
        private readonly ObservableCollection<Row> _rows = new ObservableCollection<Row>();
        private FolderComparison _comparison;
        private string _rootAFull = "", _rootBFull = "";
        private int _done, _skipped, _failed;
        private CancellationTokenSource _cts;
        private bool _busy;
        public bool IsBusy => _busy;
        public void Shutdown() { _cts?.Cancel(); }
        public Task<bool> ShutdownAndWaitAsync(TimeSpan timeout) { Shutdown(); return PageKit.WaitIdleAsync(() => IsBusy, timeout); }

        public FolderComparePage(AppServices services)
        {
            _services = services;
            Margin = new Thickness(24, 20, 24, 24);
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var card = PageKit.Card(new Thickness(0, 0, 0, 12));
            var stack = new StackPanel();
            stack.Children.Add(PageKit.Field("文件夹 A", _rootA));
            stack.Children.Add(PageKit.Field("文件夹 B", _rootB, 10));
            _mode = PageKit.Combo(PageKit.Choices(new[] { new[] { "移动", FolderCompare.ModeMove }, new[] { "复制", FolderCompare.ModeCopy } }), _services.Config.GetString("folder_compare/mode", FolderCompare.ModeMove));
            _mode.SelectionChanged += (s, e) => { if (_mode.SelectedItem != null) _services.Config.Set("folder_compare/mode", PageKit.ComboValue(_mode)); };
            _compare = PageKit.Primary("开始对比", OnCompare, 96);
            _stop = PageKit.Secondary("停止当前任务", (s, e) => StopCurrent(), 112, 8);
            _stop.IsEnabled = false;
            var row = PageKit.Toolbar(PageKit.Field("搬运方式", _mode), _compare, _stop);
            row.Margin = new Thickness(0, 12, 0, 0);
            _compare.Margin = new Thickness(16, 22, 8, 0);
            _compare.VerticalAlignment = VerticalAlignment.Top;
            _stop.Margin = new Thickness(0, 22, 0, 0);
            _stop.VerticalAlignment = VerticalAlignment.Top;
            stack.Children.Add(row);
            _progress.Margin = new Thickness(0, 12, 0, 0);
            _progress.Visibility = Visibility.Collapsed;
            stack.Children.Add(_progress);
            stack.Children.Add(new Border { Height = 8 });
            stack.Children.Add(_status);
            card.Child = stack;
            root.Children.Add(card);

            var stats = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            for (int i = 0; i < 5; i++) stats.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            AddStat(stats, 0, "A 独有", _statA);
            AddStat(stats, 1, "B 独有", _statB);
            AddStat(stats, 2, "已完成", _statDone);
            AddStat(stats, 3, "已跳过", _statSkipped);
            AddStat(stats, 4, "失败", _statFailed);
            Grid.SetRow(stats, 1);
            root.Children.Add(stats);

            var resultCard = PageKit.Card(new Thickness(0), 12);
            var resultGrid = new Grid();
            resultGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            resultGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _moveA = PageKit.Primary("搬运 A 独有 → B", (s, e) => TransferAsync(r => r.Side == "a"), 130);
            _moveB = PageKit.Primary("搬运 B 独有 → A", (s, e) => TransferAsync(r => r.Side == "b"), 130);
            _moveB.Margin = new Thickness(8, 0, 0, 0);
            _moveSelected = PageKit.Secondary("搬运已选项目", (s, e) => TransferAsync(r => r.Checked), 106, 8);
            _selectAll = PageKit.Secondary("全选", (s, e) => SetAllChecked(true), 60, 16);
            _selectNone = PageKit.Secondary("全不选", (s, e) => SetAllChecked(false), 68, 8);
            var toolbar = PageKit.Toolbar(_moveA, _moveB, _moveSelected, _selectAll, _selectNone);
            toolbar.Margin = new Thickness(0, 0, 0, 10);
            resultGrid.Children.Add(toolbar);
            _grid = PageKit.Grid(
                PageKit.CheckColumn("", "Checked", 44, "CanCheck"),
                PageKit.TextColumn("方向", "Direction", 82),
                PageKit.TextColumn("相对路径", "Relative", 1.4, true),
                PageKit.TextColumn("源文件夹", "SourceFolder", 1.4, true),
                PageKit.TextColumn("目标文件夹", "TargetFolder", 1.4, true),
                PageKit.StatusColumn("状态", "Status", 150));
            _grid.ItemsSource = _rows;
            Grid.SetRow(_grid, 1);
            resultGrid.Children.Add(_grid);
            resultCard.Child = resultGrid;
            Grid.SetRow(resultCard, 2);
            root.Children.Add(resultCard);
            Content = root;

            _rootA.Text = _services.Config.GetString("folder_compare/root_a", "");
            _rootB.Text = _services.Config.GetString("folder_compare/root_b", "");
            bool any = _rows.Count > 0;
            _moveA.IsEnabled = _moveB.IsEnabled = _moveSelected.IsEnabled = any;
        }

        private static void AddStat(Grid parent, int column, string label, TextBlock value)
        {
            var card = PageKit.Card(column == 0 ? new Thickness(0, 0, 8, 0) : new Thickness(0, 0, 8, 0), 12);
            if (column == 4) card.Margin = new Thickness(0);
            var stack = new StackPanel();
            stack.Children.Add(PageKit.Text(label, 12, false, "Brush.TextMuted"));
            value.Margin = new Thickness(0, 2, 0, 0);
            stack.Children.Add(value);
            card.Child = stack;
            Grid.SetColumn(card, column);
            parent.Children.Add(card);
        }

        private void UpdateStats()
        {
            int a = _rows.Count(r => r.Side == "a" && !r.Folded);
            int b = _rows.Count(r => r.Side == "b" && !r.Folded);
            _statA.Text = a.ToString(); _statB.Text = b.ToString();
            _statDone.Text = _done.ToString(); _statSkipped.Text = _skipped.ToString(); _statFailed.Text = _failed.ToString();
        }

        private void UpdateButtons()
        {
            bool has = !_busy && _comparison != null && _rows.Any(r => r.CanCheck);
            _moveA.IsEnabled = _moveB.IsEnabled = _moveSelected.IsEnabled = has;
            _compare.IsEnabled = !_busy;
            _stop.IsEnabled = _busy && _cts != null;
            _selectAll.IsEnabled = _selectNone.IsEnabled = has;
            _grid.IsEnabled = !_busy;
        }

        private void StopCurrent()
        {
            if (_cts == null) return;
            _cts.Cancel();
            _stop.IsEnabled = false;
            PageKit.SetOk(_status, _progress.IsIndeterminate ? "正在停止扫描…" : "正在停止（当前项目处理完后停止）…");
        }

        private async void OnCompare(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            string rootA = _rootA.Text;
            string rootB = _rootB.Text;
            if (!FolderCompare.ValidateRoots(rootA, rootB, out string error))
            {
                MessageDialog.Warn(PageKit.Owner(this), "无法对比", error);
                return;
            }
            _services.Config.Set("folder_compare/root_a", rootA, save: false);
            _services.Config.Set("folder_compare/root_b", rootB, save: true);
            _busy = true;
            _progress.Visibility = Visibility.Visible;
            _progress.IsIndeterminate = true;
            PageKit.SetOk(_status, "正在对比…… 已发现 0 个目录。");
            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;
            UpdateButtons();
            try
            {
                var scanProgress = new Progress<int>(count =>
                {
                    if (_busy && _progress.IsIndeterminate) PageKit.SetOk(_status, $"正在对比…… 已发现 {count} 个目录。");
                });
                FolderComparison cmp = await Task.Run(() => FolderCompare.CompareRoots(rootA, rootB,
                    count => ((IProgress<int>)scanProgress).Report(count), () => token.IsCancellationRequested), token);
                if (token.IsCancellationRequested) { PageKit.SetOk(_status, "已取消。"); return; }
                _comparison = cmp; _rootAFull = cmp.RootA; _rootBFull = cmp.RootB;
                _rows.Clear(); _done = _skipped = _failed = 0;
                foreach (FolderDifference d in cmp.Differences)
                {
                    bool folded = d.Folded;
                    _rows.Add(new Row
                    {
                        Side = d.Side, Direction = d.Side == "a" ? "A → B" : "B → A",
                        RelativeRaw = d.Relative, Relative = folded ? d.Relative + "（随上级一并搬运）" : d.Relative,
                        Folded = folded, SourceFolder = d.Source, TargetFolder = d.Target,
                        Checked = false, CanCheck = !folded, Status = folded ? "随上级一并搬运" : "待搬运"
                    });
                }
                UpdateStats();
                int exec = cmp.Executable().Count;
                _progress.IsIndeterminate = false;
                _progress.Maximum = 1; _progress.Value = 1;
                PageKit.SetOk(_status, $"对比完成：A 独有 {_rows.Count(r => r.Side == "a" && !r.Folded)} 项，B 独有 {_rows.Count(r => r.Side == "b" && !r.Folded)} 项，共 {exec} 项需要搬运。");
                _services.LogAction("文件夹对比", "对比", $"A={rootA} B={rootB} 差异 {_rows.Count} 项");
            }
            catch (Exception ex) { PageKit.SetError(_status, "对比失败：" + ex.Message); }
            finally
            {
                _progress.IsIndeterminate = false; _progress.Visibility = Visibility.Collapsed; _progress.Value = 0;
                _busy = false; _cts.Dispose(); _cts = null; UpdateButtons();
            }
        }

        private void SetAllChecked(bool value)
        {
            if (_busy) return;
            foreach (Row row in _rows) if (row.CanCheck) row.Checked = value;
            _grid.Items.Refresh();
        }

        private async void TransferAsync(Func<Row, bool> selector)
        {
            if (_busy || _comparison == null) return;
            List<Row> targets = _rows.Where(r => r.CanCheck && r.Status == "待搬运" && selector(r)).ToList();
            if (targets.Count == 0) { MessageDialog.Info(PageKit.Owner(this), "没有可搬运的项目", "请先对比并勾选待搬运的文件夹。"); return; }
            string mode = PageKit.ComboValue(_mode);
            string modeLabel = mode == FolderCompare.ModeMove ? "移动" : "复制";
            string key = MessageDialog.Show(PageKit.Owner(this), new MessageDialogOptions
            {
                Kind = MessageKind.Question, Title = "确认搬运",
                Text = $"将以「{modeLabel}」方式搬运 {targets.Count} 个文件夹，是否继续？",
                InformativeText = "目标位置已存在时会跳过，不覆盖；搬运后源端是否保留取决于移动或复制。",
                DetailPaths = targets.Select(r => r.SourceFolder).ToList(),
                Buttons = new[]
                {
                    new MessageButton("开始搬运", "accept", MessageButtonRole.Accept),
                    new MessageButton("取消", "cancel", MessageButtonRole.Reject)
                },
                DefaultButtonKey = "cancel"
            });
            if (key != "accept") return;

            _busy = true;
            _cts = new CancellationTokenSource(); CancellationToken token = _cts.Token;
            UpdateButtons();
            _progress.Visibility = Visibility.Visible;
            _progress.IsIndeterminate = false;
            _progress.Maximum = Math.Max(1, targets.Count);
            _progress.Value = 0;
            PageKit.SetOk(_status, $"正在搬运 0/{targets.Count}…");
            try
            {
                int processed = 0;
                foreach (Row row in targets)
                {
                    if (token.IsCancellationRequested) break;
                    string sourceRoot = row.Side == "a" ? _rootAFull : _rootBFull;
                    string targetRoot = row.Side == "a" ? _rootBFull : _rootAFull;
                    string rel = row.RelativeRaw; string sourceFolder = row.SourceFolder; string targetFolder = row.TargetFolder; string rowMode = mode;
                    TransferOutcome outcome = await Task.Run(() => FolderCompare.TransferFolder(sourceRoot, targetRoot, rel, rowMode), token);
                    row.Status = outcome.Status; row.CanCheck = false; row.Checked = false;
                    if (outcome.Status.StartsWith("已完成", StringComparison.Ordinal)) _done++;
                    else if (outcome.Status.StartsWith("已跳过", StringComparison.Ordinal)) _skipped++;
                    else _failed++;
                    if (!outcome.Ok && outcome.Reason != "源文件夹已不存在" && outcome.Reason != "目标已存在，未覆盖")
                        _services.LogAction("文件夹对比", outcome.Status, $"{sourceFolder} → {targetFolder}：{outcome.Reason}");
                    else
                        _services.LogAction("文件夹对比", outcome.Status, $"{sourceFolder} → {targetFolder}");
                    processed++;
                    _progress.Value = processed;
                    _grid.Items.Refresh(); UpdateStats();
                    PageKit.SetOk(_status, $"正在搬运 {processed}/{targets.Count}…");
                }
                string summary = token.IsCancellationRequested
                    ? (processed == 0 ? "已取消，未搬运任何文件夹。" : $"已停止：已处理 {processed}/{targets.Count}。")
                    : $"搬运完成：{processed} 项（已完成 {_done}，已跳过 {_skipped}，失败 {_failed}）。";
                PageKit.SetOk(_status, summary);
                _services.LogAction("文件夹对比", "完成", summary);
            }
            catch (Exception ex) { PageKit.SetError(_status, "搬运失败：" + ex.Message); }
            finally
            {
                _progress.Visibility = Visibility.Collapsed; _progress.IsIndeterminate = false; _progress.Maximum = 1; _progress.Value = 0;
                _busy = false; _cts.Dispose(); _cts = null; _grid.Items.Refresh(); UpdateStats(); UpdateButtons();
            }
        }
    }
}
