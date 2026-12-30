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
using System.Windows.Input;
using System.Windows.Media;
using Sakura.App.Dialogs;
using Sakura.App.Services;
using Sakura.Core.Features;
using Sakura.Core.FileOps;
using Sakura.Core.Text;
using Sakura.Platform;

namespace Sakura.App.Pages
{
    public sealed class NoSoundFoldersPage : UserControl, IAppPage
    {
        public enum RowState { Waiting, Processing, Deleted, Skipped, Failed }

        public sealed class MatchRow
        {
            public int Index { get; set; }
            public string Path { get; set; }
            public string Keyword { get; set; }
            public string Status { get; set; }
            public RowState State { get; set; } = RowState.Waiting;
            public FolderMatch Match { get; set; }
            public string IndexText => (Index + 1).ToString();
        }

        private readonly AppServices _services;
        private readonly PathPicker _root = new PathPicker(true, "选择音声作品根目录");
        private readonly Button _scan, _stop, _deleteAll;
        private readonly TextBlock _status = PageKit.Text("选择作品根目录后开始扫描；命中关键词的文件夹会停下来等待审核。", 12.5, false, "Brush.TextMuted");
        private readonly ProgressBar _progress = PageKit.Progressbar();
        private readonly Button _restoreKeywords;
        private readonly WrapPanel _chipsPanel = new WrapPanel();
        private readonly List<string> _keywords;
        private Border _editorPanel;
        private TextBox _editorBox;

        private readonly TextBlock _statTotal = PageKit.Text("0", 18, true);
        private readonly TextBlock _statDeleted = PageKit.Text("0", 18, true);
        private readonly TextBlock _statSkipped = PageKit.Text("0", 18, true);
        private readonly TextBlock _statWaiting = PageKit.Text("0", 18, true);
        private readonly TextBlock _auditIndex = PageKit.Text("[0/0]", 14, true);
        private readonly TextBlock _auditKeyword = PageKit.Text("", 12.5, false, "Brush.AccentText");
        private readonly TextBlock _auditPath = PageKit.Text("尚未扫描。", 12.5);
        private readonly StackPanel _treePanel = new StackPanel();
        private readonly Button _prev, _next, _skip, _deleteOne, _openFolder;
        private readonly CheckBox _noConfirm = new CheckBox { Content = "删除时不再逐个确认" };
        private readonly DataGrid _grid;
        private readonly ObservableCollection<MatchRow> _rows = new ObservableCollection<MatchRow>();
        private readonly List<FolderMatch> _matches = new List<FolderMatch>();
        private int _currentIndex = -1;
        private string _rootFull = "";
        private bool _busy, _syncingGrid;
        private CancellationTokenSource _cts;
        public bool IsBusy => _busy;
        public void Shutdown() { _cts?.Cancel(); }
        public Task<bool> ShutdownAndWaitAsync(TimeSpan timeout) { Shutdown(); return PageKit.WaitIdleAsync(() => IsBusy, timeout); }

        public NoSoundFoldersPage(AppServices services)
        {
            _services = services;
            string saved = _services.Config.GetString("no_sound_folders/keywords", "");
            _keywords = saved.Length > 0 ? NoSoundFolders.ParseKeywords(saved) : NoSoundFolders.DefaultKeywords.ToList();
            string savedRoot = _services.Config.GetString("no_sound_folders/root", "");
            if (savedRoot.Length > 0) _root.Text = savedRoot;
            Margin = new Thickness(24, 20, 24, 24);
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // ---- 配置卡 ----
            var configCard = PageKit.Card(new Thickness(0, 0, 0, 10), 14);
            var config = new StackPanel();
            config.Children.Add(PageKit.Field("音声作品根目录", _root));
            _scan = PageKit.Primary("开始扫描", OnScan, 96);
            _stop = PageKit.Secondary("停止", (s, e) => _cts?.Cancel(), 66, 8); _stop.IsEnabled = false;
            _deleteAll = PageKit.Secondary("删除所有命中", (s, e) => DeleteAllAsync(), 112, 8); _deleteAll.IsEnabled = false;
            var runRow = PageKit.Toolbar(_scan, _stop, _deleteAll);
            runRow.Margin = new Thickness(0, 10, 0, 0);
            config.Children.Add(runRow);
            _progress.Margin = new Thickness(0, 10, 0, 0);
            _progress.Visibility = Visibility.Collapsed;
            config.Children.Add(_progress);
            var kwLabel = PageKit.Caption("无音效关键词（改动自动保存；点击 + 添加，标签内 × 删除）");
            kwLabel.Margin = new Thickness(0, 10, 0, 6);
            config.Children.Add(kwLabel);
            config.Children.Add(_chipsPanel);
            _restoreKeywords = PageKit.Secondary("恢复默认关键词", (s, e) => RestoreDefaultKeywords(), 120, 0);
            _restoreKeywords.Margin = new Thickness(0, 0, 0, 6);
            _restoreKeywords.HorizontalAlignment = HorizontalAlignment.Left;
            config.Children.Add(_restoreKeywords);
            _status.Margin = new Thickness(0, 4, 0, 0);
            config.Children.Add(_status);
            configCard.Child = config;
            root.Children.Add(configCard);

            // ---- 统计卡 ----
            var stats = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            for (int i = 0; i < 4; i++) stats.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            AddStat(stats, 0, "命中文件夹", _statTotal);
            AddStat(stats, 1, "已删除", _statDeleted);
            AddStat(stats, 2, "已跳过", _statSkipped);
            AddStat(stats, 3, "等待审核", _statWaiting);
            Grid.SetRow(stats, 1);
            root.Children.Add(stats);

            // ---- 审核卡 ----
            var auditCard = PageKit.Card(new Thickness(0, 0, 0, 10), 14);
            var audit = new StackPanel();
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            _auditIndex.Margin = new Thickness(0, 0, 10, 0);
            head.Children.Add(_auditIndex);
            var badge = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 2, 8, 2), Child = _auditKeyword };
            badge.SetResourceReference(Border.BackgroundProperty, "Brush.AccentSoft");
            _auditKeyword.SetResourceReference(TextBlock.ForegroundProperty, "Brush.AccentText");
            badge.Visibility = Visibility.Collapsed;
            _auditBadge = badge;
            head.Children.Add(badge);
            audit.Children.Add(head);
            _auditPath.Margin = new Thickness(0, 5, 0, 6);
            _auditPath.TextWrapping = TextWrapping.Wrap;
            audit.Children.Add(_auditPath);
            var treeScroll = new ScrollViewer { MaxHeight = 112, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(0, 0, 0, 8) };
            treeScroll.Content = _treePanel;
            audit.Children.Add(treeScroll);
            _prev = PageKit.Secondary("上一项", (s, e) => Step(-1), 66);
            _next = PageKit.Secondary("下一项", (s, e) => Step(1), 66, 6);
            _skip = PageKit.Secondary("跳过", (s, e) => SkipCurrent(), 58, 6);
            _deleteOne = PageKit.Secondary("删除此文件夹", (s, e) => DeleteCurrentAsync(), 104, 6);
            _openFolder = PageKit.Secondary("打开所在文件夹", (s, e) => OpenCurrentFolder(), 116, 6);
            var actions = new WrapPanel();
            _prev.Margin = new Thickness(0, 0, 6, 4); _next.Margin = new Thickness(0, 0, 6, 4); _skip.Margin = new Thickness(0, 0, 6, 4);
            _deleteOne.Margin = new Thickness(0, 0, 6, 4); _openFolder.Margin = new Thickness(0, 0, 6, 4);
            _noConfirm.Margin = new Thickness(4, 0, 0, 4);
            _noConfirm.VerticalAlignment = VerticalAlignment.Center;
            actions.Children.Add(_prev); actions.Children.Add(_next); actions.Children.Add(_skip); actions.Children.Add(_deleteOne); actions.Children.Add(_openFolder); actions.Children.Add(_noConfirm);
            audit.Children.Add(actions);
            auditCard.Child = audit;
            Grid.SetRow(auditCard, 2);
            root.Children.Add(auditCard);

            // ---- 结果表 ----
            var resultCard = PageKit.Card(new Thickness(0), 8);
            _grid = PageKit.Grid(
                PageKit.TextColumn("#", "IndexText", 44),
                PageKit.TextColumn("路径", "Path", 2.4, true),
                PageKit.TextColumn("关键词", "Keyword", 100),
                PageKit.StatusColumn("状态", "Status", 200));
            _grid.ItemsSource = _rows;
            _grid.SelectionChanged += (s, e) =>
            {
                if (_syncingGrid || _busy) return;
                if (_grid.SelectedItem is MatchRow row && row.Index != _currentIndex) ShowAudit(row.Index);
            };
            resultCard.Child = _grid;
            Grid.SetRow(resultCard, 3);
            root.Children.Add(resultCard);
            Content = root;

            RebuildChips();
            UpdateStats();
            UpdateButtons();
            _root.Box.TextChanged += (s, e) => _services.Config.Set("no_sound_folders/root", _root.Text.Trim());
        }

        private void RestoreDefaultKeywords()
        {
            _keywords.Clear();
            _keywords.AddRange(NoSoundFolders.DefaultKeywords);
            SaveKeywords();
            RebuildChips();
            PageKit.SetOk(_status, $"已恢复默认关键词（{_keywords.Count} 个）。");
        }

        private Border _auditBadge;

        private static void AddStat(Grid parent, int column, string label, TextBlock value)
        {
            var card = PageKit.Card(new Thickness(0, 0, column == 3 ? 0 : 8, 0), 10);
            var stack = new StackPanel();
            stack.Children.Add(PageKit.Text(label, 12, false, "Brush.TextMuted"));
            stack.Children.Add(value);
            card.Child = stack;
            Grid.SetColumn(card, column);
            parent.Children.Add(card);
        }

        // ===================== 关键词标签 =====================
        private void SaveKeywords()
        {
            _services.Config.Set("no_sound_folders/keywords", string.Join("\n", _keywords));
        }

        private void RebuildChips()
        {
            _chipsPanel.Children.Clear();
            _editorPanel = null; _editorBox = null;
            foreach (string word in _keywords.ToList())
            {
                string captured = word;
                var chip = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(9, 3, 4, 3), Margin = new Thickness(0, 0, 6, 6) };
                chip.SetResourceReference(Border.BackgroundProperty, "Brush.ChipBg");
                chip.SetResourceReference(Border.BorderBrushProperty, "Brush.ChipBorder");
                chip.BorderThickness = new Thickness(1);
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                var text = PageKit.Text(word, 12.5);
                var close = new Button { Content = "×", Width = 20, Height = 20, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), Margin = new Thickness(4, 0, 0, 0), Style = PageKit.GhostButtonStyle(), ToolTip = "删除关键词", Focusable = false };
                close.Click += (s, e) => { _keywords.Remove(captured); SaveKeywords(); RebuildChips(); };
                content.Children.Add(text); content.Children.Add(close);
                chip.Child = content;
                _chipsPanel.Children.Add(chip);
            }
            var add = new Button { Content = "+", Width = 30, Height = 28, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), Margin = new Thickness(0, 0, 0, 6), Style = PageKit.GhostButtonStyle(), ToolTip = "添加关键词", Focusable = false };
            add.Click += (s, e) => ShowChipEditor();
            _chipsPanel.Children.Add(add);
        }

        private void ShowChipEditor()
        {
            if (_editorPanel != null) return;
            var editor = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(3), Margin = new Thickness(0, 0, 6, 6) };
            editor.SetResourceReference(Border.BackgroundProperty, "Brush.InputBg");
            editor.SetResourceReference(Border.BorderBrushProperty, "Brush.Accent");
            editor.BorderThickness = new Thickness(1);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            _editorBox = new TextBox { Width = 150, Height = 26, MinHeight = 26, Padding = new Thickness(7, 2, 7, 2), BorderThickness = new Thickness(0), Background = Brushes.Transparent };
            var ok = new Button { Content = "✓", Width = 24, Height = 24, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), Style = PageKit.GhostButtonStyle(), ToolTip = "添加（Enter）", Focusable = false };
            var cancel = new Button { Content = "×", Width = 24, Height = 24, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), Style = PageKit.GhostButtonStyle(), ToolTip = "取消（Esc）", Focusable = false };
            ok.Click += (s, e) => CommitChipEditor();
            cancel.Click += (s, e) => CancelChipEditor();
            _editorBox.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { CommitChipEditor(); e.Handled = true; }
                else if (e.Key == Key.Escape) { CancelChipEditor(); e.Handled = true; }
            };
            row.Children.Add(_editorBox); row.Children.Add(ok); row.Children.Add(cancel);
            editor.Child = row;
            _editorPanel = editor;
            _chipsPanel.Children.Add(editor);
            Dispatcher.BeginInvoke(new Action(() => { _editorBox.Focus(); Keyboard.Focus(_editorBox); }), System.Windows.Threading.DispatcherPriority.Input);
        }

        private void CommitChipEditor()
        {
            string word = (_editorBox?.Text ?? "").Trim();
            if (word.Length == 0) { CancelChipEditor(); return; }
            string norm = NoSoundFolders.NormalizeKeyword(word);
            if (_keywords.Any(k => NoSoundFolders.NormalizeKeyword(k) == norm))
            {
                MessageDialog.Warn(PageKit.Owner(this), "关键词已存在", "新增关键词与现有标签归一化后相同（全角/半角、英文大小写等价）。");
                return;
            }
            _keywords.Add(word);
            SaveKeywords();
            RebuildChips();
        }

        private void CancelChipEditor()
        {
            RebuildChips();
        }

        // ===================== 扫描 =====================
        private async void OnScan(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            string folder = _root.Text;
            if (!Fs.DirectoryExists(folder)) { MessageDialog.Warn(PageKit.Owner(this), "路径无效", "请选择存在的音声作品根目录。"); return; }
            if (_keywords.Count == 0) { MessageDialog.Warn(PageKit.Owner(this), "没有关键词", "请先添加至少一个关键词。"); return; }
            _rootFull = PathUtil.NormalizeDirectory(folder);
            _services.Config.Set("no_sound_folders/root", folder);
            _busy = true; _cts = new CancellationTokenSource(); CancellationToken token = _cts.Token;
            SetBusyState(true);
            _progress.Visibility = Visibility.Visible;
            _progress.IsIndeterminate = true;
            PageKit.SetOk(_status, "正在扫描目录…… 已发现 0 个文件夹。");
            try
            {
                List<string> words = _keywords.ToList();
                var foundProgress = new Progress<int>(count =>
                {
                    if (_busy) PageKit.SetOk(_status, $"正在扫描目录…… 已发现 {count} 个文件夹。");
                });
                List<FolderMatch> matches = await Task.Run(() => NoSoundFolders.FindMatchingFolders(folder, words,
                    count => ((IProgress<int>)foundProgress).Report(count), () => token.IsCancellationRequested), token);
                _matches.Clear(); _rows.Clear(); _matches.AddRange(matches);
                for (int i = 0; i < matches.Count; i++)
                {
                    FolderMatch m = matches[i];
                    _rows.Add(new MatchRow { Index = i, Path = m.Path, Keyword = m.Keyword, Status = "等待审核", State = RowState.Waiting, Match = m });
                }
                _currentIndex = -1;
                UpdateStats(); UpdateButtons();
                PageKit.SetOk(_status, token.IsCancellationRequested ? "扫描已停止。" : $"扫描完成：命中 {matches.Count} 个文件夹。");
                _services.LogAction("删除无音效", "扫描", $"根目录 {_rootFull}，命中 {matches.Count} 个");
                if (matches.Count > 0) SelectAudit(0); else ShowEmptyAudit();
            }
            catch (Exception ex) { PageKit.SetError(_status, "扫描失败：" + ex.Message); }
            finally
            {
                _progress.IsIndeterminate = false; _progress.Visibility = Visibility.Collapsed; _progress.Value = 0;
                _busy = false; _cts.Dispose(); _cts = null; SetBusyState(false);
            }
        }

        private void SetBusyState(bool busy)
        {
            _scan.IsEnabled = !busy; _stop.IsEnabled = busy; _root.Box.IsEnabled = !busy; _root.BrowseButton.IsEnabled = !busy;
            UpdateButtons();
        }

        private void UpdateStats()
        {
            _statTotal.Text = _rows.Count.ToString();
            _statDeleted.Text = _rows.Count(r => r.State == RowState.Deleted).ToString();
            _statSkipped.Text = _rows.Count(r => r.State == RowState.Skipped).ToString();
            _statWaiting.Text = _rows.Count(r => r.State == RowState.Waiting).ToString();
            _deleteAll.IsEnabled = !_busy && _rows.Any(r => r.State == RowState.Waiting);
        }

        private void UpdateButtons()
        {
            bool hasCurrent = _currentIndex >= 0 && _currentIndex < _rows.Count && !_busy;
            bool waiting = hasCurrent && _rows[_currentIndex].State == RowState.Waiting;
            _prev.IsEnabled = !_busy && _rows.Count > 0 && _currentIndex > 0;
            _next.IsEnabled = !_busy && _rows.Count > 0 && _currentIndex < _rows.Count - 1;
            _skip.IsEnabled = waiting; _deleteOne.IsEnabled = waiting;
            _openFolder.IsEnabled = hasCurrent;
            _noConfirm.IsEnabled = !_busy;
            if (_deleteAll != null) _deleteAll.IsEnabled = !_busy && _rows.Any(r => r.State == RowState.Waiting);
        }

        // ===================== 审核卡 =====================
        private void SelectAudit(int index)
        {
            if (index < 0 || index >= _rows.Count) return;
            ShowAudit(index);
        }

        private void ShowEmptyAudit()
        {
            _currentIndex = -1;
            _auditIndex.Text = "[0/0]"; _auditBadge.Visibility = Visibility.Collapsed; _auditPath.Text = "没有命中项。";
            _treePanel.Children.Clear(); UpdateButtons();
        }

        private void ShowAudit(int index)
        {
            if (index < 0 || index >= _rows.Count) return;
            _currentIndex = index;
            MatchRow row = _rows[index];
            _auditIndex.Text = $"[{index + 1}/{_rows.Count}]";
            _auditKeyword.Text = row.Keyword; _auditBadge.Visibility = Visibility.Visible;
            _auditPath.Text = row.Path;
            _syncingGrid = true;
            try { _grid.SelectedItem = row; _grid.ScrollIntoView(row); }
            finally { _syncingGrid = false; }
            _treePanel.Children.Clear();
            ContextTreeNode tree = null;
            try { tree = NoSoundFolders.BuildContextTree(row.Match.ContextRoot, row.Path); } catch { }
            if (tree != null) AddTreeNodes(tree, 0);
            UpdateButtons();
        }

        internal static string TreeLabel(string name, string role)
        {
            if (role == "target") return "【待删除目标】 " + name;
            if (role == "child") return name + "（将随父文件夹一并删除）";
            return name;
        }

        private void AddTreeNodes(ContextTreeNode node, int depth)
        {
            string name = TreeLabel(node.Name, node.Role);
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(depth * 14, 1, 0, 1), Height = 20 };
            TextBlock icon = Icons.Make(node.IsDir ? "file" : "imagefile", 12, node.Role == "target" ? "Brush.AccentText" : "Brush.IconMuted");
            if (node.Role == "hint") icon.Text = "";
            icon.Width = 18;
            panel.Children.Add(icon);
            var text = new TextBlock { Text = name, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            if (node.Role == "target") { text.SetResourceReference(TextBlock.ForegroundProperty, "Brush.AccentText"); text.FontWeight = FontWeights.SemiBold; }
            else if (node.Role == "child") text.SetResourceReference(TextBlock.ForegroundProperty, "Brush.AccentText");
            else if (node.Role == "hint") text.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
            else if (node.Role == "ancestor") text.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
            else text.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text");
            if (!string.IsNullOrEmpty(node.Path)) text.ToolTip = node.Path;
            panel.Children.Add(text);
            if (node.Role == "target")
            {
                var wrap = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(depth * 14, 1, 0, 1), HorizontalAlignment = HorizontalAlignment.Left };
                wrap.SetResourceReference(Border.BackgroundProperty, "Brush.AccentSoft");
                wrap.Child = panel; panel.Margin = new Thickness(0);
                _treePanel.Children.Add(wrap);
            }
            else _treePanel.Children.Add(panel);
            foreach (ContextTreeNode child in node.Children) AddTreeNodes(child, depth + 1);
        }

        private void Step(int delta)
        {
            if (_busy) return;
            int next = _currentIndex + delta;
            if (next >= 0 && next < _rows.Count) ShowAudit(next);
        }

        private void OpenCurrentFolder()
        {
            if (_currentIndex < 0 || _currentIndex >= _rows.Count) return;
            string path = _rows[_currentIndex].Path;
            try { ExplorerHelper.RevealPath(path); }
            catch (Exception ex) { MessageDialog.Warn(PageKit.Owner(this), "无法打开文件夹", ex.Message); }
        }

        private void SkipCurrent()
        {
            if (_busy || _currentIndex < 0) return;
            MatchRow row = _rows[_currentIndex];
            if (row.State != RowState.Waiting) return;
            row.State = RowState.Skipped; row.Status = "已跳过";
            _services.LogAction("删除无音效", "跳过", row.Path);
            _grid.Items.Refresh(); UpdateStats();
            MoveNextWaiting();
        }

        private void MoveNextWaiting()
        {
            for (int i = _currentIndex + 1; i < _rows.Count; i++)
                if (_rows[i].State == RowState.Waiting) { ShowAudit(i); return; }
            for (int i = 0; i < _rows.Count; i++)
                if (_rows[i].State == RowState.Waiting) { ShowAudit(i); return; }
            PageKit.SetOk(_status, "没有待审核的项了。");
            if (_currentIndex >= 0) ShowAudit(_currentIndex);
        }

        // ===================== 删除 =====================
        private async void DeleteCurrentAsync()
        {
            if (_busy || _currentIndex < 0) return;
            MatchRow row = _rows[_currentIndex];
            if (row.State != RowState.Waiting) return;
            if (_noConfirm.IsChecked != true)
            {
                bool network = PathUtil.IsNetworkPath(row.Path);
                var options = new MessageDialogOptions
                {
                    Kind = MessageKind.Warning,
                    Title = network ? "确认删除（永久删除）" : "确认删除",
                    Text = "确定删除此文件夹？",
                    InformativeText = network ? "网络位置没有回收站，删除后无法恢复。" : "",
                    DetailPaths = new[] { row.Path },
                    Buttons = new[]
                    {
                        new MessageButton("删除", "delete", MessageButtonRole.Accept),
                        new MessageButton("删除并本次不再确认", "delete_all", MessageButtonRole.Accept),
                        new MessageButton("取消", "cancel", MessageButtonRole.Reject)
                    },
                    DefaultButtonKey = "cancel"
                };
                string key = MessageDialog.Show(PageKit.Owner(this), options);
                if (key == "delete_all") _noConfirm.IsChecked = true;
                else if (key != "delete") return;
            }
            await DeleteRowsAsync(new List<MatchRow> { row });
        }

        private async void DeleteAllAsync()
        {
            if (_busy) return;
            List<MatchRow> targets = _rows.Where(r => r.State == RowState.Waiting).ToList();
            if (targets.Count == 0) { MessageDialog.Info(PageKit.Owner(this), "没有待审核项", "当前没有等待审核的命中文件夹。"); return; }
            int networkCount = targets.Count(r => PathUtil.IsNetworkPath(r.Path));
            string key = MessageDialog.Show(PageKit.Owner(this), new MessageDialogOptions
            {
                Kind = networkCount > 0 ? MessageKind.Warning : MessageKind.Question,
                Title = $"删除所有命中（{targets.Count}）",
                Text = "确定删除以下仍待审核的文件夹？",
                InformativeText = networkCount > 0 ? $"其中 {networkCount} 个位于网络位置，将永久删除且无法恢复。" : "",
                DetailPaths = targets.Select(r => r.Path).ToList(),
                Buttons = new[]
                {
                    new MessageButton("全部删除", "delete", MessageButtonRole.Accept),
                    new MessageButton("取消", "cancel", MessageButtonRole.Reject)
                },
                DefaultButtonKey = "cancel",
                Width = 520
            });
            if (key != "delete") return;
            await DeleteRowsAsync(targets);
        }

        private sealed class DeleteResult
        {
            public MatchRow Row;
            public DeleteOutcome Outcome;
        }

        private async Task DeleteRowsAsync(List<MatchRow> targets)
        {
            if (targets.Count == 0) return;
            foreach (MatchRow row in targets) { row.State = RowState.Processing; row.Status = "处理中：删除"; }
            _grid.Items.Refresh();
            _busy = true; _cts = new CancellationTokenSource(); CancellationToken token = _cts.Token;
            SetBusyState(true);
            _progress.Visibility = Visibility.Visible;
            _progress.IsIndeterminate = false;
            _progress.Maximum = Math.Max(1, targets.Count);
            _progress.Value = 0;
            PageKit.SetOk(_status, $"正在删除 0/{targets.Count}…");
            string rootFull = _rootFull;
            try
            {
                var progress = new Progress<int>(done =>
                {
                    _progress.Maximum = Math.Max(1, targets.Count);
                    _progress.Value = Math.Min(done, targets.Count);
                    PageKit.SetOk(_status, $"正在删除 {done}/{targets.Count}…");
                });
                List<DeleteResult> results = await Task.Run(() =>
                {
                    var list = new List<DeleteResult>();
                    foreach (MatchRow row in targets)
                    {
                        if (token.IsCancellationRequested) break;
                        DeleteOutcome outcome = NoSoundFolders.DeleteFolder(row.Path, rootFull, ShellFileOperations.MoveToTrash);
                        list.Add(new DeleteResult { Row = row, Outcome = outcome });
                        ((IProgress<int>)progress).Report(list.Count);
                    }
                    return list;
                }, token);
                int ok = 0, failed = 0;
                foreach (DeleteResult result in results)
                {
                    MatchRow row = result.Row; DeleteOutcome outcome = result.Outcome;
                    if (outcome.Ok)
                    {
                        ok++; row.State = RowState.Deleted; row.Status = "成功：" + outcome.Method;
                        _services.LogAction("删除无音效", outcome.Method, row.Path);
                    }
                    else
                    {
                        failed++; row.State = RowState.Failed; row.Status = "删除失败：" + outcome.Reason;
                        _services.LogAction("删除无音效", "删除失败", row.Path + "：" + outcome.Reason);
                    }
                }
                foreach (MatchRow row in targets.Where(r => r.State == RowState.Processing))
                {
                    row.State = RowState.Waiting; row.Status = "等待审核";
                }
                _services.LogAction("删除无音效", "完成", $"成功 {ok}，失败 {failed}，本次 {targets.Count}，取消 {token.IsCancellationRequested}");
                PageKit.SetOk(_status, token.IsCancellationRequested ? $"已停止：成功 {ok}，失败 {failed}。" : $"删除完成：成功 {ok}，失败 {failed}。");
                _grid.Items.Refresh();
                MoveNextWaiting();
            }
            catch (Exception ex) { PageKit.SetError(_status, "删除失败：" + ex.Message); }
            finally
            {
                _progress.Visibility = Visibility.Collapsed; _progress.IsIndeterminate = false; _progress.Maximum = 1; _progress.Value = 0;
                _busy = false; _cts.Dispose(); _cts = null; SetBusyState(false); _grid.Items.Refresh(); UpdateStats();
            }
        }
    }
}
