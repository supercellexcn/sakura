using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Sakura.App.Controls;
using Sakura.App.Dialogs;
using Sakura.App.Services;
using Sakura.Core.Features;
using Sakura.Core.FileOps;
using Sakura.Core.Networking;
using Sakura.Core.Text;
using Sakura.Platform.Networking;

namespace Sakura.App.Pages
{
    /// <summary>信息补全页面（对应旧版 pages/info_completion.py）。</summary>
    public sealed class InfoCompletionPage : UserControl, IAppPage
    {
        public sealed class InfoRow : INotifyPropertyChanged
        {
            private string _title = "—";
            private string _target = "—";
            private string _status = "等待处理";
            public string Source { get; set; } = "";
            public string SourcePath { get; set; } = "";
            public string Title
            {
                get => _title;
                set { if (_title == value) return; _title = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title))); }
            }
            public string Target
            {
                get => _target;
                set { if (_target == value) return; _target = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Target))); }
            }
            public string Status
            {
                get => _status;
                set { if (_status == value) return; _status = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status))); }
            }
            public event PropertyChangedEventHandler PropertyChanged;
        }

        private readonly AppServices _services;
        private readonly PathPicker _root = new PathPicker(true, "选择作品根目录");
        private readonly TextBox _voiceSeparator = new TextBox { Text = "-", Width = 120, MaxLength = 4 };
        private readonly TextBox _allAgesSeparator = new TextBox { Text = "+", Width = 120, MaxLength = 4 };
        private readonly CheckBox _markAllAges = new CheckBox { Content = "按作品标记全年龄（仅 DLsite 标注「全年齢」时添加）" };
        private readonly Button _start, _stop;
        private readonly ProgressBar _progress = new ProgressBar { Minimum = 0, Maximum = 1, Value = 0 };
        private readonly TextBlock _status = PageKit.Text("请选择作品根目录（文件夹或压缩包）。", 12.5, false, "Brush.TextMuted");
        private readonly TextBlock _proxyHint = PageKit.Text("", 12.5, false, "Brush.TextMuted");
        private readonly ComboBox _proxyMode;
        private readonly ComboBox _proxyScheme;
        private readonly TextBox _proxyHost = new TextBox { Width = 180 };
        private readonly NumericBox _proxyPort = new NumericBox { Width = 118, Minimum = 1, Maximum = 65535 };
        private readonly TextBox _proxyUser = new TextBox { Width = 160 };
        private readonly PasswordBox _proxyPassword = new PasswordBox { Width = 160 };
        private readonly Button _proxyTest;
        private readonly DataGrid _table;
        private readonly ObservableCollection<InfoRow> _rows = new ObservableCollection<InfoRow>();

        private bool _busy;
        private bool _testRunning;
        private bool _loadingProxy;
        private bool _stopRequested;
        private int _skippedNoRj;
        private CancellationTokenSource _cts;
        private readonly List<InfoRow> _rowList = new List<InfoRow>();

        public bool IsBusy => _busy;

        public void Shutdown()
        {
            try { _cts?.Cancel(); } catch { }
        }

        public Task<bool> ShutdownAndWaitAsync(TimeSpan timeout)
        {
            Shutdown();
            return PageKit.WaitIdleAsync(() => IsBusy || _testRunning, timeout);
        }

        public InfoCompletionPage(AppServices services)
        {
            _services = services ?? throw new ArgumentNullException(nameof(services));
            Margin = new Thickness(24, 20, 24, 24);
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            var root = new StackPanel();

            // ===================== 扫描与处理 =====================
            var actionCard = PageKit.Card(new Thickness(0, 0, 0, 10), 14);
            var actionPanel = new StackPanel();
            actionPanel.Children.Add(PageKit.Field("扫描根目录", _root));
            var sepRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            var voiceField = PageKit.Field("声优分隔符", _voiceSeparator);
            voiceField.Margin = new Thickness(0, 0, 16, 0);
            sepRow.Children.Add(voiceField);
            sepRow.Children.Add(PageKit.Field("全年龄分隔符", _allAgesSeparator));
            actionPanel.Children.Add(sepRow);
            _markAllAges.Margin = new Thickness(0, 12, 0, 0);
            actionPanel.Children.Add(_markAllAges);
            _start = PageKit.Primary("开始补全", OnStart, 92);
            _stop = PageKit.Secondary("停止", (s, e) => OnStop(), 64, 0);
            _stop.IsEnabled = false;
            var actions = PageKit.Toolbar(_start, _stop);
            actions.Margin = new Thickness(0, 12, 0, 0);
            _start.Margin = new Thickness(0, 0, 8, 0);
            actionPanel.Children.Add(actions);
            _progress.Margin = new Thickness(0, 12, 0, 8);
            actionPanel.Children.Add(_progress);
            actionPanel.Children.Add(_status);
            actionCard.Child = actionPanel;
            root.Children.Add(actionCard);

            // ===================== 网络代理 =====================
            var proxyCard = PageKit.Card(new Thickness(0, 0, 0, 10), 14);
            var proxyPanel = new StackPanel();
            proxyPanel.Children.Add(PageKit.Text("网络", 14, true));
            var proxyDesc = PageKit.Caption("访问 DLsite 使用的代理；选「跟随系统」或「直连」时无需填地址。");
            proxyDesc.Margin = new Thickness(0, 3, 0, 10);
            proxyPanel.Children.Add(proxyDesc);

            var proxyFirst = new StackPanel { Orientation = Orientation.Horizontal };
            _proxyMode = PageKit.Combo(new List<Choice>
            {
                new Choice { Label = "跟随系统", Value = ProxyConfig.ModeSystem },
                new Choice { Label = "直连", Value = ProxyConfig.ModeDirect },
                new Choice { Label = "自定义", Value = ProxyConfig.ModeCustom }
            }, ProxyConfig.ModeCustom);
            _proxyMode.Width = 130;
            _proxyScheme = PageKit.Combo(new List<Choice>
            {
                new Choice { Label = "HTTP", Value = ProxyConfig.SchemeHttp },
                new Choice { Label = "SOCKS5", Value = ProxyConfig.SchemeSocks5 }
            }, ProxyConfig.SchemeHttp);
            _proxyScheme.Width = 110;
            _proxyHost.ToolTip = "192.168.5.43";
            _proxyPort.ToolTip = "1-65535";
            var modeField = PageKit.Field("代理模式", _proxyMode); modeField.Margin = new Thickness(0, 0, 14, 0);
            var schemeField = PageKit.Field("类型", _proxyScheme); schemeField.Margin = new Thickness(0, 0, 14, 0);
            var hostField = PageKit.Field("地址", _proxyHost); hostField.Margin = new Thickness(0, 0, 14, 0);
            proxyFirst.Children.Add(modeField); proxyFirst.Children.Add(schemeField); proxyFirst.Children.Add(hostField);
            proxyFirst.Children.Add(PageKit.Field("端口", _proxyPort));
            proxyPanel.Children.Add(proxyFirst);

            var proxySecond = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            _proxyUser.ToolTip = "可留空";
            _proxyPassword.ToolTip = "可留空";
            var userField = PageKit.Field("用户名", _proxyUser); userField.Margin = new Thickness(0, 0, 14, 0);
            var passField = PageKit.Field("密码", _proxyPassword); passField.Margin = new Thickness(0, 0, 14, 0);
            _proxyTest = PageKit.Secondary("测试连接", async (s, e) => await OnTestProxyAsync(), 88, 0);
            var testField = PageKit.Field("连通性", _proxyTest); testField.Margin = new Thickness(0, 0, 14, 0);
            _proxyHint.MaxWidth = 520;
            _proxyHint.TextWrapping = TextWrapping.Wrap;
            _proxyHint.VerticalAlignment = VerticalAlignment.Bottom;
            _proxyHint.Margin = new Thickness(0, 0, 0, 8);
            proxySecond.Children.Add(userField);
            proxySecond.Children.Add(passField);
            proxySecond.Children.Add(testField);
            proxySecond.Children.Add(_proxyHint);
            proxyPanel.Children.Add(proxySecond);
            proxyCard.Child = proxyPanel;
            root.Children.Add(proxyCard);

            // ===================== 处理过程 =====================
            var resultCard = PageKit.Card(new Thickness(0), 14);
            var resultPanel = new StackPanel();
            resultPanel.Children.Add(PageKit.Text("处理过程", 14, true));
            _table = PageKit.Grid(
                PageKit.TextColumn("源条目", "Source", 1.3, true),
                PageKit.TextColumn("标题", "Title", 1.2, true),
                PageKit.TextColumn("修改后", "Target", 1.5, true),
                PageKit.StatusColumn("状态", "Status", 260));
            _table.ItemsSource = _rows;
            _table.Height = 320;
            _table.IsReadOnly = true;
            _table.Margin = new Thickness(0, 10, 0, 0);
            resultPanel.Children.Add(_table);
            resultCard.Child = resultPanel;
            root.Children.Add(resultCard);

            scroll.Content = root;
            Content = scroll;

            LoadProxy();
            AttachProxyEvents();
            ApplyProxyEnabled();
            SetRunning(false);
        }

        // ===================== 代理设置 =====================
        private void LoadProxy()
        {
            _loadingProxy = true;
            ProxyConfig config = _services.ProxyConfig;
            PageKit.SetComboValue(_proxyMode, config.Mode);
            PageKit.SetComboValue(_proxyScheme, config.Scheme == ProxyConfig.SchemeSocks5 ? ProxyConfig.SchemeSocks5 : ProxyConfig.SchemeHttp);
            _proxyHost.Text = config.Host ?? "";
            _proxyPort.SetValueSilent(config.Port > 0 ? config.Port : ProxyConfig.DefaultPort);
            _proxyUser.Text = config.Username ?? "";
            _proxyPassword.Password = config.Password ?? "";
            _loadingProxy = false;
        }

        private void AttachProxyEvents()
        {
            _proxyMode.SelectionChanged += (s, e) => OnProxyChanged();
            _proxyScheme.SelectionChanged += (s, e) => OnProxyChanged();
            foreach (TextBox box in new[] { _proxyHost, _proxyUser })
                box.LostFocus += (s, e) => OnProxyChanged();
            _proxyPort.ValueChanged += (s, e) => OnProxyChanged();
            _proxyPassword.LostFocus += (s, e) => OnProxyChanged();
        }

        private int ReadPort()
        {
            return Math.Max(1, Math.Min(65535, _proxyPort.Value));
        }

        private ProxyConfig CurrentProxy()
        {
            return new ProxyConfig
            {
                Mode = PageKit.ComboValue(_proxyMode) ?? ProxyConfig.ModeCustom,
                Scheme = PageKit.ComboValue(_proxyScheme) ?? ProxyConfig.SchemeHttp,
                Host = (_proxyHost.Text ?? "").Trim(),
                Port = ReadPort(),
                Username = (_proxyUser.Text ?? "").Trim(),
                Password = _proxyPassword.Password ?? ""
            };
        }

        private void OnProxyChanged()
        {
            if (_loadingProxy) return;
            _services.SetProxy(CurrentProxy());
            ApplyProxyEnabled();
        }

        private void ApplyProxyEnabled()
        {
            bool custom = CurrentProxy().Mode == ProxyConfig.ModeCustom;
            bool enabled = custom && !_busy;
            _proxyScheme.IsEnabled = enabled;
            _proxyHost.IsEnabled = enabled;
            _proxyPort.IsEnabled = enabled;
            _proxyUser.IsEnabled = enabled;
            _proxyPassword.IsEnabled = enabled;
            _proxyTest.IsEnabled = !_testRunning;
        }

        private async Task OnTestProxyAsync()
        {
            if (_testRunning) return;
            ProxyConfig config = CurrentProxy();
            string error = config.Validate();
            if (!string.IsNullOrEmpty(error))
            {
                MessageDialog.Warn(PageKit.Owner(this), "代理设置不完整", error);
                return;
            }
            _services.SetProxy(config);
            _testRunning = true;
            ApplyProxyEnabled();
            BusyButton.Set(_proxyTest, true, "测试中…");
            _proxyHint.Text = $"正在通过 {config.Describe()} 访问 DLsite…";
            string message;
            var watch = Stopwatch.StartNew();
            try
            {
                WorkInfo info = await Task.Run(() => DlsiteClient.FetchWorkInfo(DlsiteAudioInfo.TestRj, config, 15, 1));
                double elapsed = watch.Elapsed.TotalSeconds;
                string title = string.IsNullOrEmpty(info.Title) ? "（无标题）" : info.Title;
                message = $"连接正常，耗时 {elapsed.ToString("F1", CultureInfo.InvariantCulture)} 秒：{title}";
                _proxyHint.Text = "✓ " + message;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                _proxyHint.Text = "✗ " + message;
            }
            finally
            {
                _testRunning = false;
                BusyButton.Set(_proxyTest, false);
                ApplyProxyEnabled();
            }
            _services.LogAction("信息补全", "测试代理连接", new[] { $"{config.Describe()}：{message}" });
        }

        // ===================== 任务状态 =====================
        private void SetRunning(bool running)
        {
            _start.IsEnabled = !running;
            _stop.IsEnabled = running;
            _root.Box.IsEnabled = !running;
            _root.BrowseButton.IsEnabled = !running;
            _voiceSeparator.IsEnabled = !running;
            _allAgesSeparator.IsEnabled = !running;
            _markAllAges.IsEnabled = !running;
            _proxyMode.IsEnabled = !running;
            ApplyProxyEnabled();
        }

        private void OnStop()
        {
            if (!_busy) return;
            _stopRequested = true;
            try { _cts?.Cancel(); } catch { }
            _stop.IsEnabled = false;
            PageKit.SetOk(_status, "正在停止（当前条目完成后停止）…");
        }

        private static string EntryName(string path) => Path.GetFileName(path.TrimEnd('\\', '/'));

        private async void OnStart(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            string rootText = _root.Text;
            if (string.IsNullOrEmpty(rootText) || !Fs.DirectoryExists(rootText))
            {
                MessageDialog.Warn(PageKit.Owner(this), "目录无效", "请选择一个存在的作品根目录。");
                return;
            }
            string voiceSep = _voiceSeparator.Text ?? "";
            string allSep = _allAgesSeparator.Text ?? "";
            string sepError = Naming.ValidateSeparator(voiceSep);
            if (!string.IsNullOrEmpty(sepError))
            {
                MessageDialog.Warn(PageKit.Owner(this), "输入不合法", "声优分隔符：" + sepError);
                return;
            }
            sepError = Naming.ValidateSeparator(allSep);
            if (!string.IsNullOrEmpty(sepError))
            {
                MessageDialog.Warn(PageKit.Owner(this), "输入不合法", "全年龄分隔符：" + sepError);
                return;
            }
            ProxyConfig proxy = CurrentProxy();
            string proxyError = proxy.Validate();
            if (!string.IsNullOrEmpty(proxyError))
            {
                MessageDialog.Warn(PageKit.Owner(this), "代理设置不完整", proxyError);
                return;
            }
            _services.SetProxy(proxy);

            List<string> entries;
            try
            {
                entries = Fs.GetFileSystemEntries(rootText)
                    .OrderBy(path => CaseFold.Fold(EntryName(path)), StringComparer.Ordinal)
                    .ToList();
            }
            catch (Exception ex)
            {
                MessageDialog.Warn(PageKit.Owner(this), "读取失败", "无法读取目录：" + ex.Message);
                return;
            }
            int folderCount = entries.Count(path => Fs.DirectoryExists(path));
            int fileCount = entries.Count - folderCount;
            var candidates = new List<string>();
            _skippedNoRj = 0;
            foreach (string entry in entries)
            {
                if (DlsiteAudioInfo.ExtractRjCode(EntryName(entry)) != null) candidates.Add(entry);
                else _skippedNoRj++;
            }

            _rows.Clear();
            _rowList.Clear();
            foreach (string entry in candidates)
            {
                var row = new InfoRow { Source = EntryName(entry), SourcePath = entry };
                _rowList.Add(row);
                _rows.Add(row);
            }
            string scanSummary = $"共读取 {folderCount} 个文件夹、{fileCount} 个文件：待处理 {candidates.Count}，无 RJ {_skippedNoRj}。";
            if (candidates.Count == 0)
            {
                _progress.Maximum = 1; _progress.Value = 0;
                PageKit.SetOk(_status, scanSummary + " 没有需要处理的条目。");
                return;
            }

            var options = new InfoCompletionOptions
            {
                MarkAllAges = _markAllAges.IsChecked == true,
                VoiceSeparator = voiceSep,
                AllAgesSeparator = allSep
            };
            _stopRequested = false;
            _progress.Maximum = candidates.Count;
            _progress.Value = 0;
            PageKit.SetOk(_status, scanSummary + $" 使用{proxy.Describe()}，正在处理…");
            _busy = true;
            SetRunning(true);
            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;
            int success = 0, failed = 0;
            try
            {
                await Task.Run(async () =>
                {
                    for (int index = 0; index < _rowList.Count; index++)
                    {
                        if (token.IsCancellationRequested) break;
                        int captured = index;
                        InfoRow row = _rowList[captured];
                        _ = Dispatcher.BeginInvoke(new Action(() =>
                        {
                            row.Status = "加载网页中";
                            _table.ScrollIntoView(row);
                        }));
                        InfoEntryResult result = InfoCompletionWorkflow.ProcessEntry(
                            candidates[captured],
                            options,
                            rj => DlsiteClient.FetchWorkInfo(rj, proxy),
                            (action, items) => _services.LogAction(InfoCompletionWorkflow.Feature, action, items),
                            update =>
                            {
                                InfoEntryResult snapshot = update;
                                _ = Dispatcher.BeginInvoke(new Action(() => ApplyRowUpdate(captured, snapshot)));
                            });
                        if (result.Ok) success++; else failed++;
                        int processed = captured + 1;
                        _ = Dispatcher.BeginInvoke(new Action(() => OnProgress(processed, candidates.Count)));
                        if (captured < candidates.Count - 1 && !token.IsCancellationRequested)
                        {
                            int delayMs = 2000 + (captured % 3) * 700;
                            try { await Task.Delay(delayMs, token); }
                            catch (OperationCanceledException) { break; }
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                PageKit.SetError(_status, "处理异常：" + ex.Message);
            }
            finally
            {
                _cts.Dispose();
                _cts = null;
                _busy = false;
                SetRunning(false);
                _progress.Maximum = Math.Max(1, candidates.Count);
                _progress.Value = _progress.Maximum;
                string prefix = _stopRequested ? "已停止" : "处理完成";
                PageKit.SetOk(_status, $"{prefix}：成功 {success}，失败 {failed}；无 RJ 跳过 {_skippedNoRj}。");
            }
        }

        private void ApplyRowUpdate(int index, InfoEntryResult update)
        {
            if (index < 0 || index >= _rowList.Count) return;
            InfoRow row = _rowList[index];
            if (update.Title != "—") row.Title = update.Title;
            if (update.Target != "—") row.Target = update.Target;
            if (!string.IsNullOrEmpty(update.Status)) row.Status = update.Status;
            if (update.Status == "加载网页中") _table.ScrollIntoView(row);
        }

        private void OnProgress(int current, int total)
        {
            _progress.Maximum = Math.Max(1, total);
            _progress.Value = Math.Min(current, _progress.Maximum);
            PageKit.SetOk(_status, $"正在处理 {current}/{total}…");
        }

        // ===================== 供界面冒烟测试查询的状态 =====================
        internal int CandidateCount => _rows.Count;
        internal string ProxyHintText => _proxyHint.Text;
        internal bool ProxyInputsEnabled => _proxyHost.IsEnabled;
        internal NumericBox ProxyPortBox => _proxyPort;
        internal TextBox ProxyHostBox => _proxyHost;
        internal ComboBox ProxyModeCombo => _proxyMode;
        internal TextBox ProxyUserBox => _proxyUser;
        internal PasswordBox ProxyPasswordBox => _proxyPassword;
    }
}
