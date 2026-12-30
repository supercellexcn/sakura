using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Sakura.App.Dialogs;
using Sakura.App.Services;
using Sakura.Core.Features;
using Sakura.Core.FileOps;

namespace Sakura.App.Pages
{
    public sealed class FlacConvertPage : UserControl, IAppPage
    {
        public sealed class Row
        {
            public string Source { get; set; }
            public string Target { get; set; }
            public string OriginalSize { get; set; }
            public string ResultSize { get; set; }
            public string Status { get; set; }
            public bool Ok { get; set; }
            public string Detail { get; set; }
            public string SourceDisplay => string.IsNullOrEmpty(Source) ? "—" : Source;
            public string TargetDisplay => Target + (Ok ? "" : "（失败）");
            public string TargetTooltip => Target + (string.IsNullOrEmpty(Detail) ? "" : "\n" + Detail);
        }

        private sealed class WorkResult
        {
            public string Action = "";
            public FlacConvertPage.Row Row;
            public string LogDetail = "";
            public bool Ok;
        }

        private sealed class ProgressInfo
        {
            public string Phase;
            public int Processed;
            public int Total;
            public string CurrentFile;
        }

        private readonly AppServices _services;
        private readonly PathPicker _source = new PathPicker(true, "选择源文件夹");
        private readonly PathPicker _target = new PathPicker(true, "选择目标文件夹");
        private readonly CheckBox _onlyVerify = new CheckBox { Content = "仅校验目标路径下的 FLAC（不需要源路径）" };
        private readonly Button _start, _stop;
        private readonly TextBlock _status = PageKit.Text("选择源路径与目标路径后开始；非 WAV 文件会原样复制，名单内的图片 / 音频复制后会校验。", 12.5, false, "Brush.TextMuted");
        private readonly TextBlock _phaseText = PageKit.Text("阶段：—", 13, true);
        private readonly TextBlock _countText = PageKit.Text("已处理 0 · 待处理 0 · 已耗时 00:00", 12.5, false, "Brush.TextMuted");
        private readonly TextBlock _currentText = PageKit.Text("", 12, false, "Brush.TextMuted");
        private readonly DataGrid _grid;
        private readonly DataGridTemplateColumn _colSource, _colTarget, _colOrig, _colResult;
        private readonly ObservableCollection<Row> _rows = new ObservableCollection<Row>();
        private readonly ProgressBar _progress = PageKit.Progressbar();
        private readonly DispatcherTimer _elapsedTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        private string _phase = "—";
        private int _processedCount, _totalCount;
        private CancellationTokenSource _cts;
        private bool _busy;
        public bool IsBusy => _busy;
        public void Shutdown() { _cts?.Cancel(); }
        public Task<bool> ShutdownAndWaitAsync(TimeSpan timeout) { Shutdown(); return PageKit.WaitIdleAsync(() => IsBusy, timeout); }

        public FlacConvertPage(AppServices services)
        {
            _services = services;
            Margin = new Thickness(24, 20, 24, 24);
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var card = PageKit.Card(new Thickness(0, 0, 0, 12));
            var stack = new StackPanel();
            stack.Children.Add(PageKit.Field("源路径", _source));
            stack.Children.Add(PageKit.Field("目标路径", _target, 10));
            _onlyVerify.Margin = new Thickness(0, 12, 0, 0);
            _onlyVerify.Checked += (s, e) => { _source.Box.IsEnabled = _onlyVerify.IsChecked != true && !_busy; _source.BrowseButton.IsEnabled = _source.Box.IsEnabled; };
            _onlyVerify.Unchecked += (s, e) => { _source.Box.IsEnabled = !_busy; _source.BrowseButton.IsEnabled = !_busy; };
            stack.Children.Add(_onlyVerify);
            _start = PageKit.Primary("开始", OnStart, 96);
            _stop = PageKit.Secondary("停止", (s, e) => _cts?.Cancel(), 70, 8);
            _stop.IsEnabled = false;
            var runRow = PageKit.Toolbar(_start, _stop);
            runRow.Margin = new Thickness(0, 12, 0, 8);
            stack.Children.Add(runRow);
            stack.Children.Add(_status);
            card.Child = stack;
            root.Children.Add(card);

            var progressCard = PageKit.Card(new Thickness(0, 0, 0, 12), 12);
            var progress = new StackPanel();
            progress.Children.Add(_progress);
            progress.Children.Add(_phaseText);
            _countText.Margin = new Thickness(0, 3, 0, 0);
            progress.Children.Add(_countText);
            _currentText.Margin = new Thickness(0, 3, 0, 0);
            _currentText.TextTrimming = TextTrimming.CharacterEllipsis;
            progress.Children.Add(_currentText);
            progressCard.Child = progress;
            Grid.SetRow(progressCard, 1);
            root.Children.Add(progressCard);

            var resultCard = PageKit.Card(new Thickness(0), 8);
            _colSource = PageKit.TextColumn("源文件", "SourceDisplay", 1.5, true, "Source");
            _colTarget = PageKit.TextColumn("目标文件", "TargetDisplay", 1.5, true, "TargetTooltip");
            _colOrig = PageKit.TextColumn("原始大小", "OriginalSize", 105);
            _colResult = PageKit.TextColumn("处理后大小", "ResultSize", 110);
            _grid = PageKit.Grid(_colSource, _colTarget, _colOrig, _colResult);
            _grid.ItemsSource = _rows;
            _elapsedTimer.Tick += (s, e) => RefreshCountText();
            resultCard.Child = _grid;
            Grid.SetRow(resultCard, 2);
            root.Children.Add(resultCard);
            Content = root;
        }

        private void RefreshCountText()
        {
            int remaining = Math.Max(0, _totalCount - _processedCount);
            _countText.Text = $"已处理 {_processedCount} · 待处理 {remaining} · 已耗时 {_elapsed.Elapsed:hh\\:mm\\:ss}";
        }

        private void ApplyProgress(ProgressInfo info)
        {
            _phase = info.Phase ?? "";
            _processedCount = info.Processed;
            _totalCount = info.Total;
            _phaseText.Text = "阶段：" + _phase;
            _progress.Maximum = Math.Max(1, _totalCount);
            _progress.Value = Math.Max(0, Math.Min(_totalCount, _processedCount));
            RefreshCountText();
            _currentText.Text = info.CurrentFile ?? "";
        }

        private readonly Stopwatch _elapsed = new Stopwatch();

        private void SetBusyState(bool busy)
        {
            _start.IsEnabled = !busy; _stop.IsEnabled = busy;
            _target.Box.IsEnabled = !busy; _target.BrowseButton.IsEnabled = !busy;
            bool sourceEnabled = !busy && _onlyVerify.IsChecked != true;
            _source.Box.IsEnabled = sourceEnabled; _source.BrowseButton.IsEnabled = sourceEnabled;
            _onlyVerify.IsEnabled = !busy;
        }

        private async void OnStart(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            bool onlyVerify = _onlyVerify.IsChecked == true;
            string source = _source.Text, target = _target.Text;
            if (!Fs.DirectoryExists(target)) { MessageDialog.Warn(PageKit.Owner(this), "路径无效", "请选择存在的目标路径。"); return; }
            if (!onlyVerify)
            {
                if (!Fs.DirectoryExists(source)) { MessageDialog.Warn(PageKit.Owner(this), "路径无效", "请选择存在的源路径。"); return; }
                string s = PathUtil.NormalizeDirectory(source), t = PathUtil.NormalizeDirectory(target);
                if (string.Equals(s, t, StringComparison.OrdinalIgnoreCase))
                {
                    MessageDialog.Warn(PageKit.Owner(this), "路径冲突", "源路径与目标路径不能相同。");
                    return;
                }
                if (PathUtil.IsWithin(s, t))
                {
                    MessageDialog.Warn(PageKit.Owner(this), "路径冲突", "源路径与目标路径不能互相包含，请选择两个独立的目录。");
                    return;
                }
                if (PathUtil.IsWithin(t, s))
                {
                    MessageDialog.Warn(PageKit.Owner(this), "路径冲突", "源路径与目标路径不能互相包含，请选择两个独立的目录。");
                    return;
                }
            }
            if (!_services.EnsureFfmpeg(PageKit.Owner(this))) return;
            string ffmpeg = _services.ResolvedFfmpeg();

            _busy = true; SetBusyState(true);
            _rows.Clear(); _grid.Items.Refresh();
            _colOrig.Header = "原始大小"; _colResult.Header = "处理后大小";
            _elapsed.Restart();
            _phase = "扫描文件"; _processedCount = 0; _totalCount = 0;
            _progress.Maximum = 1; _progress.Value = 0;
            _elapsedTimer.Start();
            PageKit.SetOk(_status, "正在准备…");
            _phaseText.Text = "阶段：扫描文件"; _countText.Text = "已处理 0 · 待处理 0 · 已耗时 00:00"; _currentText.Text = "";
            _cts = new CancellationTokenSource(); CancellationToken token = _cts.Token;
            var progress = new Progress<ProgressInfo>(ApplyProgress);
            try
            {
                List<WorkResult> results = await Task.Run(() => RunAll(onlyVerify, source, target, ffmpeg, progress, token), token);
                _elapsed.Stop();
                long totalOrig = 0, totalResult = 0; int okCount = 0, failCount = 0, cancelled = 0;
                foreach (WorkResult result in results)
                {
                    _rows.Add(result.Row);
                    if (result.Row.OriginalSize != "") totalOrig += ParseSize(result.Row.OriginalSize);
                    if (result.Row.ResultSize != "") totalResult += ParseSize(result.Row.ResultSize);
                    if (result.Ok) okCount++;
                    else if (result.Row.Status == "已取消") cancelled++;
                    else failCount++;
                    _services.LogAction("转为 FLAC", result.Ok ? result.Action : "失败", result.LogDetail);
                }
                _grid.Items.Refresh();
                _colOrig.Header = $"原始大小（合计 {FlacConvert.FormatSize(totalOrig)}）";
                _colResult.Header = $"处理后大小（合计 {FlacConvert.FormatSize(totalResult)}）";
                string summary = token.IsCancellationRequested
                    ? $"已停止：完成 {okCount}，失败 {failCount}，取消 {cancelled}。"
                    : $"完成：{results.Count} 个文件（成功 {okCount}，失败 {failCount}），耗时 {_elapsed.Elapsed:hh\\:mm\\:ss}。";
                PageKit.SetOk(_status, summary);
                _phaseText.Text = token.IsCancellationRequested ? "阶段：已停止" : "阶段：完成";
                _countText.Text = $"已处理 {results.Count} · 待处理 0 · 已耗时 {_elapsed.Elapsed:hh\\:mm\\:ss}";
                _currentText.Text = "";
                _services.LogAction("转为 FLAC", "完成", summary);
            }
            catch (Exception ex) { PageKit.SetError(_status, "运行失败：" + ex.Message); }
            finally { _elapsed.Stop(); _elapsedTimer.Stop(); _busy = false; _cts.Dispose(); _cts = null; SetBusyState(false); }
        }

        private static long ParseSize(string text)
        {
            return long.TryParse(text, out long value) ? value : 0;
        }

        private static List<WorkResult> RunAll(bool onlyVerify, string source, string target, string ffmpeg, IProgress<ProgressInfo> progress, CancellationToken token)
        {
            var results = new List<WorkResult>();
            var items = new List<ConvertItem>();
            if (onlyVerify)
            {
                foreach (string file in FlacConvert.CollectFlacFiles(target))
                    items.Add(new ConvertItem { Source = file, Target = file });
            }
            else
            {
                items = FlacConvert.CollectConvertItems(source, target);
            }
            int total = items.Count;
            for (int i = 0; i < total; i++)
            {
                if (token.IsCancellationRequested) break;
                ConvertItem item = items[i];
                long? origSize = onlyVerify ? (long?)null : SafeLength(item.Source);
                if (onlyVerify)
                {
                    progress.Report(new ProgressInfo { Phase = "校验", Processed = i, Total = total, CurrentFile = item.Target });
                    Tuple<bool, string> verify = FlacConvert.VerifyFlac(ffmpeg, item.Target, token);
                    bool cancelled = token.IsCancellationRequested;
                    results.Add(new WorkResult
                    {
                        Action = "校验", Ok = verify.Item1, LogDetail = $"{item.Target}：{(verify.Item1 ? "校验通过" : verify.Item2)}",
                        Row = new Row { Source = "", Target = item.Target, OriginalSize = "", ResultSize = SafeLength(item.Target).ToString(),
                            Ok = verify.Item1, Detail = verify.Item1 ? "" : verify.Item2,
                            Status = verify.Item1 ? "通过" : (cancelled ? "已取消" : "失败：" + verify.Item2) }
                    });
                    progress.Report(new ProgressInfo { Phase = "校验", Processed = results.Count, Total = total, CurrentFile = item.Target });
                    continue;
                }
                bool isWav = string.Equals(Path.GetExtension(item.Source), ".wav", StringComparison.OrdinalIgnoreCase);
                if (!isWav)
                {
                    progress.Report(new ProgressInfo { Phase = "复制", Processed = i, Total = total, CurrentFile = item.Source });
                    CopyVerifyResult copy = FlacConvert.CopyAndVerify(ffmpeg, item.Source, item.Target, token,
                        () => progress.Report(new ProgressInfo { Phase = "校验", Processed = i, Total = total, CurrentFile = item.Target }));
                    bool copyOk = copy.Ok;
                    bool verified = copy.Verified;
                    string copyDetail = copyOk ? "" : copy.Detail;
                    string action = verified ? "复制并校验" : "复制";
                    string successText = verified ? "已复制并校验" : "已复制";
                    results.Add(new WorkResult
                    {
                        Action = action, Ok = copyOk, LogDetail = $"{item.Source} → {item.Target}：{(copyOk ? successText : copyDetail)}",
                        Row = new Row { Source = item.Source, Target = item.Target, OriginalSize = (origSize ?? 0).ToString(),
                            Ok = copyOk, Detail = copyOk ? "" : copyDetail,
                            ResultSize = copyOk ? SafeLength(item.Target).ToString() : "",
                            Status = copyOk ? "成功：" + successText : "失败：" + copyDetail }
                    });
                    progress.Report(new ProgressInfo { Phase = verified ? "校验" : "复制", Processed = results.Count, Total = total, CurrentFile = verified ? item.Target : item.Source });
                    continue;
                }
                progress.Report(new ProgressInfo { Phase = "转码", Processed = i, Total = total, CurrentFile = item.Source });
                Tuple<bool, string> conv = FlacConvert.ConvertToFlac(ffmpeg, item.Source, item.Target, 1800, token);
                if (!conv.Item1)
                {
                    bool cancelled = token.IsCancellationRequested;
                    results.Add(new WorkResult
                    {
                        Action = "转码", Ok = false, LogDetail = $"{item.Source} → {item.Target}：{conv.Item2}",
                        Row = new Row { Source = item.Source, Target = item.Target, OriginalSize = (origSize ?? 0).ToString(), ResultSize = "",
                            Ok = false, Detail = conv.Item2, Status = cancelled ? "已取消" : "失败：" + conv.Item2 }
                    });
                    progress.Report(new ProgressInfo { Phase = "转码", Processed = results.Count, Total = total, CurrentFile = item.Source });
                    continue;
                }
                progress.Report(new ProgressInfo { Phase = "校验", Processed = i, Total = total, CurrentFile = item.Target });
                Tuple<bool, string> verifyResult = FlacConvert.VerifyFlac(ffmpeg, item.Target, token);
                bool ok = verifyResult.Item1;
                string verifyFail = string.IsNullOrWhiteSpace(verifyResult.Item2)
                    ? "转码后校验失败。"
                    : "转码后校验失败：" + verifyResult.Item2;
                results.Add(new WorkResult
                {
                    Action = "转码并校验", Ok = ok,
                    LogDetail = $"{item.Source} → {item.Target}：{(ok ? "转码并校验通过" : verifyFail)}",
                    Row = new Row { Source = item.Source, Target = item.Target, OriginalSize = (origSize ?? 0).ToString(),
                        Ok = ok, Detail = ok ? "" : verifyFail,
                        ResultSize = SafeLength(item.Target).ToString(), Status = ok ? "成功：已转码并校验" : "失败：" + verifyFail }
                });
                progress.Report(new ProgressInfo { Phase = "校验", Processed = results.Count, Total = total, CurrentFile = item.Target });
            }
            return results;
        }

        private static long SafeLength(string path)
        {
            try { return Fs.FileExists(path) ? Fs.GetFileLength(path) : 0; } catch { return 0; }
        }
    }
}
