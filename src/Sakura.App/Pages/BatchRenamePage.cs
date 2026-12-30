using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using Sakura.App.Controls;
using Sakura.App.Dialogs;
using Sakura.App.Services;
using Sakura.Core.Features;
using Sakura.Core.FileOps;
using Sakura.Core.Json;
using Sakura.Core.Text;
using Sakura.Platform;

namespace Sakura.App.Pages
{
    public sealed class BatchRenamePage : UserControl, IAppPage
    {
        private sealed class RuleVm : INotifyPropertyChanged
        {
            public Rule Rule { get; }
            private readonly Action _changed;
            public event PropertyChangedEventHandler PropertyChanged;

            public RuleVm(Rule rule, Action changed)
            {
                Rule = rule; _changed = changed;
            }

            public bool Enabled
            {
                get => Rule.Enabled;
                set
                {
                    if (Rule.Enabled == value) return;
                    Rule.Enabled = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Enabled)));
                    _changed();
                }
            }

            public string Title => BatchRename.RuleSpecOf(Rule.Kind).Label;
            public string Summary
            {
                get
                {
                    var parts = new List<string>();
                    foreach (var pair in Rule.Params)
                    {
                        if (pair.Value == null) continue;
                        if (pair.Value is bool b && !b) continue;
                        string text = pair.Value.ToString();
                        if (text.Length == 0) continue;
                        parts.Add(pair.Key + "=" + text);
                        if (parts.Count >= 3) break;
                    }
                    return parts.Count == 0 ? BatchRename.RuleSpecOf(Rule.Kind).Description : string.Join("，", parts);
                }
            }

            public void RefreshView()
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Summary)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Enabled)));
            }
        }

        public sealed class PreviewRow : INotifyPropertyChanged
        {
            private bool _checked;
            private readonly Action<PreviewRow> _checkedChanged;
            public RenameItem Item { get; set; }
            public string Source => Item.Source;
            public string OriginalName => Item.OriginalName;
            public string TargetName => Item.TargetName;
            public string StatusText => Item.Status;
            public string NoteText => (Item.Locked ? "手工指定 · " : "") + Item.Reason;
            public string ManualText => Item.Locked ? "是" : "";
            public event PropertyChangedEventHandler PropertyChanged;

            public PreviewRow(Action<PreviewRow> checkedChanged) { _checkedChanged = checkedChanged; }

            public bool Checked
            {
                get => _checked;
                set
                {
                    if (_checked == value) return;
                    _checked = value;
                    _checkedChanged?.Invoke(this);
                }
            }

            public void InitChecked(bool value) { _checked = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Checked))); }
            public void Refresh() { PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Checked))); }
        }

        private struct ParamEditor
        {
            public FieldSpec Field;
            public Func<object> GetValue;
        }

        private readonly AppServices _services;
        private readonly PathPicker _folder = new PathPicker(true, "选择要批量重命名的文件夹");
        private readonly CheckBox _recursive = new CheckBox { Content = "递归处理子目录" };
        private readonly CheckBox _includeDirs = new CheckBox { Content = "同时重命名子文件夹" };
        private readonly CheckBox _descending = new CheckBox { Content = "降序" };
        private readonly TextBox _includeExt = new TextBox();
        private readonly TextBox _excludeExt = new TextBox();
        private readonly TextBox _nameRegex = new TextBox();
        private readonly ComboBox _sortBy = PageKit.Combo(PageKit.Choices(BatchRename.SortChoices), "name");
        private readonly ComboBox _conflict = PageKit.Combo(PageKit.Choices(BatchRename.ConflictChoices), "skip");
        private readonly PathPicker _listFile = new PathPicker(false, "选择列表 / CSV 文件", new NativeFileDialog.Filter("列表或 CSV 文件", "*.txt;*.csv;*.tsv"), new NativeFileDialog.Filter("所有文件", "*.*"));
        private readonly ComboBox _listDelimiter = PageKit.Combo(PageKit.Choices(new[] { new[] { "每行一个", "line" }, new[] { "CSV（逗号）", "csv" }, new[] { "制表符", "tab" }, new[] { "分号", "semicolon" } }), "line");
        private readonly CheckBox _listHeader = new CheckBox { Content = "跳过表头行" };
        private readonly NumericBox _numStart = new NumericBox { Minimum = 0, Maximum = 999999 };
        private readonly NumericBox _numStep = new NumericBox { Minimum = 1, Maximum = 99999 };
        private readonly NumericBox _numWidth = new NumericBox { Minimum = 0, Maximum = 12 };
        private readonly ComboBox _numStyle = PageKit.Combo(PageKit.Choices(new[] { new[] { "数字", "number" }, new[] { "字母", "letter" }, new[] { "罗马数字", "roman" } }), "number");
        private readonly CheckBox _groupNumbering = new CheckBox { Content = "按父目录分组编号" };
        private readonly CheckBox _advancedToggle = new CheckBox { Content = "显示筛选与列表参数" };
        private readonly StackPanel _advancedPanel = new StackPanel();

        private readonly DataGrid _rulesGrid;
        private readonly ObservableCollection<RuleVm> _ruleVms = new ObservableCollection<RuleVm>();
        private readonly ComboBox _addKind = PageKit.Combo(BatchRename.RuleSpecs.Select(s => new Choice { Label = s.Label, Value = s.Kind }).ToList(), "replace");
        private readonly ComboBox _presetCombo = new ComboBox { MinHeight = 32, MinWidth = 150, DisplayMemberPath = "Label", SelectedValuePath = "Value" };
        private readonly ObservableCollection<Choice> _presetChoices = new ObservableCollection<Choice>();
        private readonly Dictionary<string, List<Rule>> _customPresets = new Dictionary<string, List<Rule>>(StringComparer.Ordinal);
        private readonly StackPanel _paramPanel = new StackPanel();
        private readonly Button _applyParams;
        private readonly List<Button> _ruleButtons = new List<Button>();
        private RuleVm _editingVm;
        private readonly List<ParamEditor> _paramEditors = new List<ParamEditor>();

        private readonly Button _refresh, _execute, _cancel, _undo, _exportManifest, _importManifest, _manualRename, _clearManual;
        private readonly Button _selectAll, _invertSelection, _fixConflicts;
        private readonly ProgressBar _progress = PageKit.Progressbar();
        private readonly TextBlock _progressText = PageKit.Text("", 12, false, "Brush.TextMuted");
        private const int MaxPreviewRows = 3000;
        private readonly TextBlock _scanLabel = PageKit.Text("选择文件夹后会自动生成预览。", 12.5, false, "Brush.TextMuted");
        private readonly TextBlock _summary = PageKit.Text("选择文件夹后将自动生成预览。", 12.5, false, "Brush.TextMuted");
        private readonly TextBlock _status = PageKit.Text("", 12.5, false, "Brush.TextMuted");
        private readonly DataGrid _previewGrid;
        private readonly ObservableCollection<PreviewRow> _rows = new ObservableCollection<PreviewRow>();
        private readonly DispatcherTimer _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(380) };

        private List<Rule> _rules = new List<Rule>();
        private List<RenameItem> _plan = new List<RenameItem>();
        private readonly Dictionary<string, string> _manual = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, bool> _selectedMap = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private List<RenameItem> _lastApplied;
        private List<Rule> _lastRules = new List<Rule>();
        private RenameOptions _lastOptions = new RenameOptions();
        private string _lastFolder = "";
        private CancellationTokenSource _cts;
        private bool _busy, _loadingUi = true, _loadingRows;
        private int _previewSeq;
        public bool IsBusy => _busy;
        public void Shutdown() { _cts?.Cancel(); }
        internal RenameOptions BuildOptionsForTest() => BuildOptions();
        internal NumericBox NumberStartBox => _numStart;
        internal NumericBox NumberStepBox => _numStep;
        internal NumericBox NumberWidthBox => _numWidth;
        internal ComboBox NumberStyleBox => _numStyle;
        internal CheckBox GroupNumberingCheck => _groupNumbering;
        internal DataGrid PreviewGrid => _previewGrid;
        internal Button ClearManualButton => _clearManual;
        internal Button ExecuteButton => _execute;
        internal Task LoadFolderForTestAsync(string folder) { _folder.Text = folder; return RefreshPreviewNow(); }
        internal int PreviewRowCount => _rows.Count;
        internal bool ClearManualEnabled => _clearManual.IsEnabled;
        internal bool ClearManualSelected => _previewGrid.SelectedItem != null;
        internal string ScanLabelText => _scanLabel.Text;
        internal int ManualStateCount => _manual.Count + _selectedMap.Count;
        internal void SeedManualStateForTest(string source, string target) { _manual[source] = target; _selectedMap[source] = false; }
        internal Task ClearManualForTestAsync() => ClearManualAsync();
        internal void SetRulesForTest(IEnumerable<Rule> rules) { _rules = rules.ToList(); RebuildRuleVms(0); }
        public Task<bool> ShutdownAndWaitAsync(TimeSpan timeout) { Shutdown(); return PageKit.WaitIdleAsync(() => IsBusy, timeout); }

        public BatchRenamePage(AppServices services)
        {
            _services = services;
            Margin = new Thickness(24, 20, 24, 24);
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            var root = new StackPanel();

            // ============ 范围卡片 ============
            var rangeCard = PageKit.Card(new Thickness(0, 0, 0, 10), 14);
            var range = new StackPanel();
            range.Children.Add(PageKit.Field("目标文件夹", _folder));
            var sortRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            _sortBy.Width = 170;
            var sortField = PageKit.Field("排序依据", _sortBy);
            sortField.Margin = new Thickness(0, 0, 14, 0);
            sortRow.Children.Add(sortField);
            _descending.Margin = new Thickness(0, 0, 16, 8);
            _descending.VerticalAlignment = VerticalAlignment.Bottom;
            _recursive.Margin = new Thickness(0, 0, 16, 8);
            _recursive.VerticalAlignment = VerticalAlignment.Bottom;
            _includeDirs.Margin = new Thickness(0, 0, 0, 8);
            _includeDirs.VerticalAlignment = VerticalAlignment.Bottom;
            sortRow.Children.Add(_descending);
            sortRow.Children.Add(_recursive);
            sortRow.Children.Add(_includeDirs);
            range.Children.Add(sortRow);

            _advancedToggle.Margin = new Thickness(0, 10, 0, 0);
            _advancedToggle.Checked += (s, e) => _advancedPanel.Visibility = Visibility.Visible;
            _advancedToggle.Unchecked += (s, e) => _advancedPanel.Visibility = Visibility.Collapsed;
            range.Children.Add(_advancedToggle);

            _advancedPanel.Margin = new Thickness(0, 8, 0, 0);
            _advancedPanel.Visibility = Visibility.Collapsed;
            var extGrid = new Grid();
            extGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            extGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            extGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var incField = PageKit.Field("只包含扩展名（留空=全部）", _includeExt);
            _includeExt.ToolTip = "留空表示不限，例如 .mp3,.wav";
            var excField = PageKit.Field("排除扩展名", _excludeExt);
            _excludeExt.ToolTip = "例如 .tmp,.log";
            Grid.SetColumn(excField, 2);
            extGrid.Children.Add(incField); extGrid.Children.Add(excField);
            _advancedPanel.Children.Add(extGrid);
            _nameRegex.ToolTip = "仅处理匹配的文件名，留空表示全部";
            _advancedPanel.Children.Add(PageKit.Field("文件名正则筛选（留空=全部）", _nameRegex, 8));
            var numberGrid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            numberGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            numberGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            numberGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            numberGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            numberGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _numStart.SetValueSilent(1); _numStep.SetValueSilent(1); _numWidth.SetValueSilent(0);
            _numWidth.ToolTip = "模板 {num} 的补零位数，0 = 按文件数量自动决定";
            _groupNumbering.ToolTip = "模板 {num} / {group} 与编号规则共用";
            var startField = PageKit.Field("编号起点", _numStart);
            var stepField = PageKit.Field("编号步长", _numStep);
            var widthField = PageKit.Field("编号补零位数", _numWidth);
            Grid.SetColumn(stepField, 2); Grid.SetColumn(widthField, 4);
            numberGrid.Children.Add(startField); numberGrid.Children.Add(stepField); numberGrid.Children.Add(widthField);
            _advancedPanel.Children.Add(numberGrid);
            var styleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            _numStyle.Width = 160;
            var styleField = PageKit.Field("模板 {num} 样式", _numStyle);
            styleField.Margin = new Thickness(0, 0, 20, 0);
            _groupNumbering.VerticalAlignment = VerticalAlignment.Bottom;
            _groupNumbering.Margin = new Thickness(0, 0, 0, 8);
            styleRow.Children.Add(styleField); styleRow.Children.Add(_groupNumbering);
            _advancedPanel.Children.Add(styleRow);
            _advancedPanel.Children.Add(PageKit.Field("列表映射文件（仅「列表映射」规则使用）", _listFile, 8));
            var listRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            var delimField = PageKit.Field("列表分隔方式", _listDelimiter);
            delimField.Width = 170;
            _listHeader.VerticalAlignment = VerticalAlignment.Bottom;
            _listHeader.Margin = new Thickness(16, 0, 0, 8);
            listRow.Children.Add(delimField); listRow.Children.Add(_listHeader);
            _advancedPanel.Children.Add(listRow);
            range.Children.Add(_advancedPanel);

            _scanLabel.Margin = new Thickness(0, 8, 0, 0);
            range.Children.Add(_scanLabel);
            rangeCard.Child = range;
            root.Children.Add(rangeCard);

            // ============ 规则链卡片 ============
            var rulesCard = PageKit.Card(new Thickness(0, 0, 0, 10), 14);
            var rulesStack = new StackPanel();
            rulesStack.Children.Add(PageKit.Text("规则链", 14, true));
            var ruleDesc = PageKit.Caption("从上到下依次作用于文件名主体；可增删、排序、单独启停，并保存为预设。");
            ruleDesc.Margin = new Thickness(0, 3, 0, 8);
            rulesStack.Children.Add(ruleDesc);
            var presetRow = new StackPanel { Orientation = Orientation.Horizontal };
            _presetCombo.ItemsSource = _presetChoices;
            _presetCombo.Width = 160;
            var loadPreset = PageKit.Secondary("载入预设", (s, e) => LoadSelectedPreset(), 78, 6);
            var savePreset = PageKit.Secondary("保存为预设", (s, e) => SaveCustomPreset(), 92, 6);
            var deletePreset = PageKit.Secondary("删除预设", (s, e) => DeleteSelectedPreset(), 82, 6);
            _ruleButtons.Add(loadPreset); _ruleButtons.Add(savePreset); _ruleButtons.Add(deletePreset);
            presetRow.Children.Add(_presetCombo); presetRow.Children.Add(loadPreset); presetRow.Children.Add(savePreset); presetRow.Children.Add(deletePreset);
            rulesStack.Children.Add(presetRow);
            _rulesGrid = PageKit.Grid(PageKit.CheckColumn("启用", "Enabled", 44), PageKit.TextColumn("规则", "Title", 62), PageKit.TextColumn("参数摘要", "Summary", 1, true));
            _rulesGrid.ItemsSource = _ruleVms;
            _rulesGrid.Height = 128;
            _rulesGrid.Margin = new Thickness(0, 8, 0, 6);
            _rulesGrid.SelectionChanged += (s, e) => OnRuleSelectionChanged();
            rulesStack.Children.Add(_rulesGrid);
            var addRow = new StackPanel { Orientation = Orientation.Horizontal };
            _addKind.Width = 110;
            var addButton = PageKit.Secondary("添加规则", (s, e) => AddRule(), 88, 6);
            var removeButton = PageKit.Secondary("删除", (s, e) => RemoveRule(), 56, 6);
            var upButton = PageKit.Secondary("上移", (s, e) => MoveRule(-1), 56, 6);
            var downButton = PageKit.Secondary("下移", (s, e) => MoveRule(1), 56, 6);
            _ruleButtons.Add(addButton); _ruleButtons.Add(removeButton); _ruleButtons.Add(upButton); _ruleButtons.Add(downButton);
            addRow.Children.Add(_addKind); addRow.Children.Add(addButton); addRow.Children.Add(removeButton); addRow.Children.Add(upButton); addRow.Children.Add(downButton);
            rulesStack.Children.Add(addRow);
            var paramCaption = PageKit.Caption("参数（修改后点「应用参数」刷新预览）");
            paramCaption.Margin = new Thickness(0, 10, 0, 4);
            rulesStack.Children.Add(paramCaption);
            var paramScroll = new ScrollViewer { MaxHeight = 235, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            paramScroll.Content = _paramPanel;
            rulesStack.Children.Add(paramScroll);
            _applyParams = PageKit.Primary("应用参数", (s, e) => ApplyEditor(true), 96);
            _applyParams.Margin = new Thickness(0, 8, 0, 0);
            _applyParams.HorizontalAlignment = HorizontalAlignment.Left;
            rulesStack.Children.Add(_applyParams);
            rulesCard.Child = rulesStack;
            root.Children.Add(rulesCard);

            // ============ 预览与执行卡片 ============
            var previewCard = PageKit.Card(new Thickness(0), 14);
            var preview = new StackPanel();
            preview.Children.Add(PageKit.Text("预览与执行", 14, true));

            var tools = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            var conflictLabel = PageKit.Caption("冲突策略");
            conflictLabel.VerticalAlignment = VerticalAlignment.Center;
            conflictLabel.Margin = new Thickness(0, 0, 8, 6);
            _conflict.Width = 180;
            _conflict.Margin = new Thickness(0, 0, 8, 6);
            tools.Children.Add(conflictLabel);
            tools.Children.Add(_conflict);
            _refresh = PageKit.Secondary("刷新预览", async (s, e) => await RefreshPreviewNow(), 78);
            _selectAll = PageKit.Secondary("全选", async (s, e) => await SelectAllAsync(), 56);
            _invertSelection = PageKit.Secondary("反选", async (s, e) => await InvertSelectionAsync(), 56);
            _fixConflicts = PageKit.Secondary("一键解决冲突", async (s, e) => await FixConflictsAsync(), 102);
            _manualRename = PageKit.Secondary("手动改名…", async (s, e) => await ManualRenameAsync(), 82);
            _clearManual = PageKit.Secondary("清除手改", async (s, e) => await ClearManualAsync(), 74);
            foreach (Button b in new[] { _refresh, _selectAll, _invertSelection, _fixConflicts, _manualRename, _clearManual })
            {
                b.Margin = new Thickness(0, 0, 6, 6);
                tools.Children.Add(b);
            }
            preview.Children.Add(tools);

            var info = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            info.Children.Add(_summary); info.Children.Add(_status);
            preview.Children.Add(info);

            _previewGrid = PageKit.Grid(
                PageKit.CheckColumn("", "Checked", 44),
                PageKit.TextColumn("原文件名", "OriginalName", 1.1, true),
                PageKit.TextColumn("新文件名", "TargetName", 1.5, true),
                PageKit.StatusColumn("状态", "StatusText", 1.2, true),
                PageKit.TextColumn("备注", "NoteText", 1.4, true));
            _previewGrid.ItemsSource = _rows;
            _previewGrid.Height = 320;
            _previewGrid.SelectionChanged += (s, e) => UpdateButtons();
            _previewGrid.MouseDoubleClick += PreviewGrid_MouseDoubleClick;
            preview.Children.Add(_previewGrid);

            var extra = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            _exportManifest = PageKit.Secondary("导出清单", (s, e) => ExportManifest(), 74);
            _importManifest = PageKit.Secondary("导入清单撤销…", async (s, e) => await ImportManifestAsync(), 108);
            _undo = PageKit.Secondary("撤销本次重命名", async (s, e) => await UndoLastAsync(), 112);
            foreach (Button b in new[] { _exportManifest, _importManifest, _undo })
            {
                b.Margin = new Thickness(0, 0, 6, 6);
                extra.Children.Add(b);
            }
            preview.Children.Add(extra);

            _progress.Margin = new Thickness(0, 8, 0, 4);
            preview.Children.Add(_progress);
            preview.Children.Add(_progressText);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
            _execute = PageKit.Primary("执行重命名", async (s, e) => await ExecuteAsync(), 98);
            _cancel = PageKit.Secondary("停止", (s, e) => _cts?.Cancel(), 70, 8);
            actions.Children.Add(_execute);
            actions.Children.Add(_cancel);
            preview.Children.Add(actions);
            previewCard.Child = preview;
            root.Children.Add(previewCard);

            scroll.Content = root;
            Content = scroll;

            // ============ 事件与初始化 ============
            _debounce.Tick += async (s, e) => { _debounce.Stop(); await RefreshPreviewNow(); };
            _folder.Box.TextChanged += (s, e) => OnFolderChanged();
            foreach (CheckBox control in new[] { _recursive, _includeDirs, _descending, _listHeader, _groupNumbering })
            {
                control.Checked += (s, e) => SchedulePreview();
                control.Unchecked += (s, e) => SchedulePreview();
            }
            foreach (NumericBox number in new[] { _numStart, _numStep, _numWidth })
                number.ValueChanged += (s, e) => SchedulePreview();
            _numStyle.SelectionChanged += (s, e) => SchedulePreview();
            foreach (TextBox box in new[] { _includeExt, _excludeExt, _nameRegex, _listFile.Box }) box.TextChanged += (s, e) => SchedulePreview();
            _sortBy.SelectionChanged += (s, e) => SchedulePreview();
            _conflict.SelectionChanged += (s, e) => SchedulePreview();
            _listDelimiter.SelectionChanged += (s, e) => SchedulePreview();

            LoadPresets();
            List<Rule> initialRules = null;
            string savedRules = _services.Config.GetString("batch_rename/last_rules", "");
            if (savedRules.Length > 0)
            {
                try { initialRules = BatchRename.RulesFromJson(savedRules); } catch { initialRules = null; }
            }
            if (initialRules == null || initialRules.Count == 0) initialRules = BatchRename.BuiltinPresets()["统一编号 + 保留原名"];
            _rules = initialRules;
            RebuildRuleVms(0);
            _loadingUi = false;
            UpdateButtons();
        }

        // ===================== 规则列表 / 参数编辑 =====================
        private void RebuildRuleVms(int selectIndex)
        {
            _editingVm = null;
            _ruleVms.Clear();
            foreach (Rule rule in _rules) _ruleVms.Add(new RuleVm(rule, OnRuleToggled));
            if (_ruleVms.Count > 0)
            {
                _rulesGrid.SelectedIndex = Math.Max(0, Math.Min(_ruleVms.Count - 1, selectIndex));
                BuildParamEditor(_rulesGrid.SelectedItem as RuleVm);
            }
            else { _paramPanel.Children.Clear(); _paramEditors.Clear(); _applyParams.IsEnabled = false; }
            UpdateButtons();
        }

        private void OnRuleToggled()
        {
            SaveLastRules();
            SchedulePreview();
        }

        private void OnRuleSelectionChanged()
        {
            RuleVm next = _rulesGrid.SelectedItem as RuleVm;
            if (next == _editingVm) return;
            if (_editingVm != null) ApplyEditor(false);
            BuildParamEditor(next);
            UpdateButtons();
        }

        private void BuildParamEditor(RuleVm vm)
        {
            _editingVm = vm;
            _paramPanel.Children.Clear();
            _paramEditors.Clear();
            _applyParams.IsEnabled = vm != null;
            if (vm == null) return;
            Rule rule = vm.Rule;
            foreach (FieldSpec field in BatchRename.RuleSpecOf(rule.Kind).Fields)
            {
                UIElement control;
                Func<object> getter;
                switch (field.Type)
                {
                    case "check":
                    {
                        var cb = new CheckBox { Content = field.Label, IsChecked = rule.GetBool(field.Key) };
                        if (!string.IsNullOrEmpty(field.Tooltip)) cb.ToolTip = field.Tooltip;
                        control = new StackPanel { Margin = new Thickness(0, 4, 0, 2), Children = { cb } };
                        getter = () => cb.IsChecked == true;
                        break;
                    }
                    case "combo":
                    {
                        var combo = PageKit.Combo(PageKit.Choices(field.Options), rule.GetString(field.Key));
                        combo.Width = 200;
                        if (!string.IsNullOrEmpty(field.Tooltip)) combo.ToolTip = field.Tooltip;
                        var wrapped = PageKit.Field(field.Label, combo, 5);
                        control = wrapped;
                        getter = () => PageKit.ComboValue(combo);
                        break;
                    }
                    default:
                    {
                        var box = new TextBox { Text = rule.GetString(field.Key), MaxWidth = 260, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 180 };
                        if (!string.IsNullOrEmpty(field.Placeholder)) box.ToolTip = field.Placeholder;
                        if (!string.IsNullOrEmpty(field.Tooltip)) box.ToolTip = field.Tooltip;
                        var wrapped = PageKit.Field(field.Label, box, 5);
                        control = wrapped;
                        getter = () =>
                        {
                            string text = box.Text ?? "";
                            if (field.Type != "spin") return text;
                            if (!int.TryParse(text.Trim(), out int value)) value = Convert.ToInt32(field.Default ?? 0);
                            return Math.Max(field.Min, Math.Min(field.Max, value));
                        };
                        break;
                    }
                }
                _paramPanel.Children.Add(control);
                _paramEditors.Add(new ParamEditor { Field = field, GetValue = getter });
            }
        }

        private void ApplyEditor(bool notify)
        {
            if (_editingVm == null) return;
            foreach (ParamEditor editor in _paramEditors) _editingVm.Rule.Params[editor.Field.Key] = editor.GetValue();
            _editingVm.RefreshView();
            if (notify) { SaveLastRules(); SchedulePreview(); }
        }

        private void AddRule()
        {
            if (_loadingUi || _busy) return;
            ApplyEditor(false);
            string kind = PageKit.ComboValue(_addKind);
            Rule rule;
            try { rule = BatchRename.NewRule(kind); } catch { return; }
            _rules.Add(rule);
            RebuildRuleVms(_rules.Count - 1);
            SaveLastRules(); SchedulePreview();
        }

        private void RemoveRule()
        {
            if (_busy) return;
            int index = _rulesGrid.SelectedIndex;
            if (index < 0 || index >= _rules.Count) return;
            _editingVm = null;
            _rules.RemoveAt(index);
            RebuildRuleVms(index);
            SaveLastRules(); SchedulePreview();
        }

        private void MoveRule(int delta)
        {
            if (_busy) return;
            int index = _rulesGrid.SelectedIndex;
            int next = index + delta;
            if (index < 0 || next < 0 || next >= _rules.Count) return;
            ApplyEditor(false);
            Rule rule = _rules[index];
            _rules.RemoveAt(index); _rules.Insert(next, rule);
            RebuildRuleVms(next);
            SaveLastRules(); SchedulePreview();
        }

        private void SaveLastRules()
        {
            try { _services.Config.Set("batch_rename/last_rules", BatchRename.RulesToJson(_rules)); } catch { }
        }

        private static List<Rule> CloneRules(List<Rule> rules) => BatchRename.RulesFromJson(BatchRename.RulesToJson(rules));

        // ===================== 预设 =====================
        private void LoadPresets()
        {
            _presetChoices.Clear();
            _customPresets.Clear();
            foreach (string name in BatchRename.BuiltinPresets().Keys) _presetChoices.Add(new Choice { Label = name, Value = name });
            string saved = _services.Config.GetString("batch_rename/presets", "");
            if (saved.Length > 0)
            {
                try
                {
                    JsonValue root = JsonParser.Parse(saved);
                    if (root.Kind == JsonValue.ValueKind.Object)
                    {
                        foreach (var pair in root.ObjectValue)
                        {
                            try
                            {
                                var rules = BatchRename.RulesFromJson(JsonWriter.Serialize(pair.Value));
                                if (rules.Count == 0) continue;
                                _customPresets[pair.Key] = rules;
                                _presetChoices.Add(new Choice { Label = pair.Key, Value = pair.Key });
                            }
                            catch { }
                        }
                    }
                }
                catch { }
            }
            if (_presetCombo.SelectedItem == null && _presetChoices.Count > 0) _presetCombo.SelectedIndex = 0;
        }

        private void LoadSelectedPreset()
        {
            if (_busy) return;
            Choice choice = _presetCombo.SelectedItem as Choice;
            if (choice == null) return;
            List<Rule> rules;
            if (!_customPresets.TryGetValue(choice.Value, out rules))
            {
                var builtins = BatchRename.BuiltinPresets();
                if (!builtins.TryGetValue(choice.Value, out rules)) return;
            }
            _loadingUi = true;
            _rules = CloneRules(rules);
            RebuildRuleVms(0);
            _loadingUi = false;
            SaveLastRules(); SchedulePreview();
        }

        private void SaveCustomPreset()
        {
            if (_busy) return;
            Window owner = PageKit.Owner(this);
            string name = InputDialog.Show(owner, "保存为预设", "输入预设名称（同名自定义预设会被覆盖；内置预设不可覆盖）", "", "保存", "取消");
            if (string.IsNullOrEmpty(name)) return;
            if (BatchRename.BuiltinPresets().ContainsKey(name)) { MessageDialog.Warn(owner, "名称已占用", "不能覆盖内置预设，请换一个名称。"); return; }
            ApplyEditor(false);
            _customPresets[name] = CloneRules(_rules);
            var obj = new JsonObject();
            foreach (var pair in _customPresets) obj[pair.Key] = JsonParser.Parse(BatchRename.RulesToJson(pair.Value));
            _services.Config.Set("batch_rename/presets", JsonWriter.Serialize(obj));
            LoadPresets();
            _presetCombo.SelectedValue = name;
            PageKit.SetOk(_status, $"已保存自定义预设「{name}」。");
        }

        private void DeleteSelectedPreset()
        {
            if (_busy) return;
            Choice choice = _presetCombo.SelectedItem as Choice;
            if (choice == null) return;
            Window owner = PageKit.Owner(this);
            if (!_customPresets.ContainsKey(choice.Value))
            {
                MessageDialog.Info(owner, "无法删除", "内置预设不能删除，请选择自定义预设。");
                return;
            }
            if (!MessageDialog.Confirm(owner, "删除预设", $"确定删除预设「{choice.Value}」？", kind: MessageKind.Question, defaultAccept: false)) return;
            string name = choice.Value;
            _customPresets.Remove(name);
            var obj = new JsonObject();
            foreach (var pair in _customPresets) obj[pair.Key] = JsonParser.Parse(BatchRename.RulesToJson(pair.Value));
            _services.Config.Set("batch_rename/presets", JsonWriter.Serialize(obj));
            LoadPresets();
            _presetCombo.SelectedIndex = 0;
            PageKit.SetOk(_status, $"已删除预设：{name}");
        }

        // ===================== 范围 / 预览 =====================
        private RenameOptions BuildOptions()
        {
            return new RenameOptions
            {
                Recursive = _recursive.IsChecked == true,
                IncludeDirs = _includeDirs.IsChecked == true,
                IncludeExt = _includeExt.Text ?? "",
                ExcludeExt = _excludeExt.Text ?? "",
                NameRegex = _nameRegex.Text ?? "",
                SortBy = PageKit.ComboValue(_sortBy),
                Descending = _descending.IsChecked == true,
                ConflictPolicy = PageKit.ComboValue(_conflict),
                NumberStart = _numStart.Value, NumberStep = _numStep.Value, NumberWidth = _numWidth.Value,
                NumberStyle = PageKit.ComboValue(_numStyle), NumberCase = "lower",
                GroupNumbering = _groupNumbering.IsChecked == true,
                ListFile = _listFile.Text,
                ListDelimiter = PageKit.ComboValue(_listDelimiter),
                ListHeader = _listHeader.IsChecked == true
            };
        }

        private void OnFolderChanged()
        {
            _manual.Clear(); _selectedMap.Clear();
            SchedulePreview();
        }

        private void SchedulePreview()
        {
            if (_loadingUi) return;
            _debounce.Stop();
            _debounce.Start();
        }

        private sealed class PreviewOutcome
        {
            public List<RenameItem> Plan;
            public string Error;
        }

        private async Task RefreshPreviewNow(bool captureSelection = true)
        {
            _debounce.Stop();
            int seq = ++_previewSeq;
            string folder = _folder.Text;
            if (!Fs.DirectoryExists(folder))
            {
                _rows.Clear(); _plan = new List<RenameItem>();
                _scanLabel.Text = "尚未选择有效的目标文件夹。";
                _summary.Text = "选择文件夹并设置规则后自动生成预览。";
                UpdateButtons();
                return;
            }
            if (captureSelection)
                foreach (PreviewRow row in _rows) _selectedMap[row.Source] = row.Checked;
            RenameOptions options = BuildOptions();
            List<Rule> rules = CloneRules(_rules);
            var manualCopy = new Dictionary<string, string>(_manual, StringComparer.OrdinalIgnoreCase);
            var selectedCopy = new Dictionary<string, bool>(_selectedMap, StringComparer.OrdinalIgnoreCase);

            PreviewOutcome outcome = await Task.Run(() =>
            {
                try
                {
                    List<RenameItem> plan = BatchRename.BuildPlan(folder, rules, options);
                    foreach (RenameItem item in plan)
                    {
                        if (manualCopy.TryGetValue(item.Source, out string manualTarget))
                        {
                            item.TargetName = manualTarget; item.Locked = true; item.Selected = true;
                        }
                        else if (selectedCopy.TryGetValue(item.Source, out bool sel))
                        {
                            item.Selected = sel;
                        }
                    }
                    BatchRename.ResolvePlan(plan, options);
                    return new PreviewOutcome { Plan = plan };
                }
                catch (Exception ex)
                {
                    return new PreviewOutcome { Plan = new List<RenameItem>(), Error = ex.Message };
                }
            });
            if (seq != _previewSeq) return;
            _loadingRows = true;
            _rows.Clear();
            _plan = outcome.Plan;
            if (outcome.Error != null)
            {
                _scanLabel.Text = "规则无法计算：" + outcome.Error;
                _summary.Text = "请修正规则参数或筛选条件后重试。";
                PageKit.SetError(_status, "预览失败：" + outcome.Error);
            }
            else
            {
                foreach (RenameItem item in outcome.Plan.Take(MaxPreviewRows))
                {
                    var row = new PreviewRow(OnRowCheckedChanged) { Item = item };
                    row.InitChecked(item.Selected);
                    _rows.Add(row);
                }
                PageKit.SetOk(_status, "");
            }
            _loadingRows = false;
            UpdateSummary();
            UpdateButtons();
        }

        private void OnRowCheckedChanged(PreviewRow row)
        {
            if (_loadingRows) return;
            _selectedMap[row.Source] = row.Checked;
            row.Item.Selected = row.Checked;
            SchedulePreview();
        }

        private void UpdateSummary()
        {
            _scanLabel.Text = $"已扫描 {_plan.Count} 个条目" + (_plan.Count > MaxPreviewRows ? $"，表格仅显示前 {MaxPreviewRows} 行" : "");
            if (_plan.Count == 0)
            {
                _summary.Text = "当前没有可预览的项目。";
                return;
            }
            int will = _plan.Count(i => i.Status == BatchRename.StatusOk && i.Selected);
            int conflict = _plan.Count(i => i.Status.StartsWith("冲突", StringComparison.Ordinal));
            int same = _plan.Count(i => i.Status == BatchRename.StatusSame);
            int invalid = _plan.Count(i => i.Status.StartsWith("无效", StringComparison.Ordinal));
            int skip = _plan.Count(i => i.Status == BatchRename.StatusSkip);
            _summary.Text = $"将重命名 {will} · 冲突 {conflict} · 无变化 {same} · 无效 {invalid} · 跳过 {skip}（共 {_plan.Count} 项）";
        }

        private void UpdateButtons()
        {
            bool canRun = !_busy;
            _refresh.IsEnabled = canRun;
            _folder.Box.IsEnabled = canRun; _folder.BrowseButton.IsEnabled = canRun;
            _execute.IsEnabled = canRun && _rows.Any(r => r.Item.Status == BatchRename.StatusOk && r.Checked && r.TargetName != r.OriginalName);
            _cancel.IsEnabled = _busy && _cts != null;
            _undo.IsEnabled = canRun && _lastApplied != null && _lastApplied.Count > 0;
            _exportManifest.IsEnabled = canRun && _lastApplied != null && _lastApplied.Count > 0;
            _importManifest.IsEnabled = canRun;
            bool hasRows = _rows.Count > 0;
            _selectAll.IsEnabled = canRun && hasRows;
            _invertSelection.IsEnabled = canRun && hasRows;
            _fixConflicts.IsEnabled = canRun && hasRows;
            bool hasSel = _previewGrid.SelectedItem is PreviewRow;
            _manualRename.IsEnabled = canRun && hasSel;
            _clearManual.IsEnabled = canRun && (hasRows || _manual.Count > 0 || _selectedMap.Count > 0);
            _applyParams.IsEnabled = canRun && _editingVm != null;
            _rulesGrid.IsEnabled = canRun; _presetCombo.IsEnabled = canRun; _addKind.IsEnabled = canRun;
            foreach (Button button in _ruleButtons) button.IsEnabled = canRun;
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _debounce.Stop();
            UpdateButtons();
        }

        private void ReportProgress(string phase, int processed, int total, string current)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _progress.Maximum = Math.Max(1, total);
                _progress.Value = Math.Max(0, Math.Min(total, processed));
                string name = string.IsNullOrEmpty(current) ? "" : "：" + current;
                _progressText.Text = $"{phase} {processed} / {total}{name}";
            }));
        }

        private void ResetProgress()
        {
            _progress.Maximum = 1;
            _progress.Value = 0;
            _progressText.Text = "";
        }

        private async Task ManualRenameAsync()
        {
            PreviewRow row = _previewGrid.SelectedItem as PreviewRow;
            if (row == null) return;
            await EditManualAsync(row);
        }

        private async Task EditManualAsync(PreviewRow row)
        {
            if (row == null || _busy) return;
            string value = InputDialog.Show(PageKit.Owner(this), "手动改名", $"为「{row.OriginalName}」指定新文件名（规则刷新后保留，可用「清除手改」恢复）", row.TargetName, "确定", "取消");
            if (value == null) return;
            _manual[row.Source] = value;
            _selectedMap[row.Source] = true;
            await RefreshPreviewNow();
        }

        private async void PreviewGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (_busy) return;
            var cell = FindVisualAncestor<DataGridCell>(e.OriginalSource as DependencyObject);
            if (cell == null) return;
            int index = cell.Column.DisplayIndex;
            // 第三列「新文件名」允许双击直接手改
            if (index != 2) return;
            var row = cell.DataContext as PreviewRow;
            if (row == null) return;
            e.Handled = true;
            await EditManualAsync(row);
        }

        private static T FindVisualAncestor<T>(DependencyObject start) where T : DependencyObject
        {
            DependencyObject current = start;
            while (current != null)
            {
                if (current is T match) return match;
                current = current is System.Windows.Media.Visual || current is System.Windows.Media.Media3D.Visual3D
                    ? System.Windows.Media.VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }
            return null;
        }

        private async Task ClearManualAsync()
        {
            if (_busy) return;
            _debounce.Stop();
            _manual.Clear();
            _selectedMap.Clear();
            await RefreshPreviewNow(false);
            PageKit.SetOk(_status, "已清除手工改名与勾选状态。");
        }

        // ===================== 勾选与冲突快捷操作（对应旧版结果区按钮） =====================
        private async Task SelectAllAsync()
        {
            if (_busy) return;
            _debounce.Stop();
            foreach (PreviewRow row in _rows)
            {
                row.InitChecked(true);
                _selectedMap[row.Source] = true;
            }
            await RefreshPreviewNow();
        }

        private async Task InvertSelectionAsync()
        {
            if (_busy) return;
            _debounce.Stop();
            foreach (PreviewRow row in _rows)
            {
                bool next = !row.Checked;
                row.InitChecked(next);
                _selectedMap[row.Source] = next;
            }
            await RefreshPreviewNow();
        }

        private async Task FixConflictsAsync()
        {
            if (_busy) return;
            _debounce.Stop();
            PageKit.SetComboValue(_conflict, "suffix");
            foreach (PreviewRow row in _rows)
            {
                if (!row.Item.IsError) continue;
                row.InitChecked(true);
                _selectedMap[row.Source] = true;
            }
            await RefreshPreviewNow();
            PageKit.SetOk(_status, "冲突策略已切换为「自动追加序号」并重新计算预览。");
        }

        // ===================== 执行 / 撤销 / 清单 =====================
        private async Task ExecuteAsync()
        {
            if (_busy) return;
            if (_editingVm != null) { /* 未应用的参数不参与本次执行，提示先应用 */ }
            string folder = _folder.Text;
            if (!Fs.DirectoryExists(folder)) { MessageDialog.Warn(PageKit.Owner(this), "路径无效", "目标文件夹不存在。"); return; }
            foreach (PreviewRow row in _rows) row.Item.Selected = row.Checked;
            List<RenameItem> active = _plan.Where(i => i.Status == BatchRename.StatusOk && i.Selected && i.TargetName != i.OriginalName).ToList();
            if (active.Count == 0) { MessageDialog.Info(PageKit.Owner(this), "没有可执行项", "当前计划中没有可执行的改名项。"); return; }
            List<string> problems = BatchRename.VerifySnapshot(active);
            if (problems.Count > 0)
            {
                MessageDialog.Error(PageKit.Owner(this), "无法执行", "预览后文件发生变化，请重新预览后再执行。", string.Join("\n", problems.Take(12)));
                await RefreshPreviewNow();
                return;
            }
            RenameOptions options = BuildOptions();
            bool overwrite = options.ConflictPolicy == "overwrite";
            string key = MessageDialog.Show(PageKit.Owner(this), new MessageDialogOptions
            {
                Kind = overwrite ? MessageKind.Warning : MessageKind.Question,
                Title = overwrite ? "确认覆盖执行" : "确认重命名",
                Text = overwrite ? $"将执行 {active.Count} 项重命名，其中可能覆盖磁盘上已存在的同名文件，是否继续？" : $"将重命名 {active.Count} 个文件/文件夹，是否继续？",
                InformativeText = "执行后可在本页撤销，或导出撤销清单跨会话还原。",
                DetailPaths = active.Select(i => i.Source).ToList(),
                Buttons = new[] { new MessageButton("执行", "go", MessageButtonRole.Accept), new MessageButton("取消", "cancel", MessageButtonRole.Reject) },
                DefaultButtonKey = "cancel"
            });
            if (key != "go") return;

            List<Rule> rulesSnapshot = CloneRules(_rules);
            _cts = new CancellationTokenSource(); CancellationToken token = _cts.Token;
            SetBusy(true);
            ResetProgress();
            PageKit.SetOk(_status, $"正在重命名 {active.Count} 项…");
            try
            {
                ApplyResult result = await Task.Run(() => BatchRename.ApplyPlan(active, options,
                    (done, total, current) => ReportProgress("正在重命名", done, total, current),
                    () => token.IsCancellationRequested), token);
                foreach (RenameItem item in result.Applied)
                    _services.LogAction("批量重命名", "重命名", $"{item.Source} → {Path.Combine(Path.GetDirectoryName(item.Source) ?? "", item.TargetName)}");
                foreach (string error in result.Errors) _services.LogAction("批量重命名", "失败", error);
                if (result.Errors.Count == 0 && !result.Cancelled)
                {
                    _lastApplied = result.Applied.ToList(); _lastRules = rulesSnapshot; _lastOptions = options; _lastFolder = folder;
                    string manifest = "";
                    try
                    {
                        manifest = Path.Combine(_services.LogDirectory, "rename-undo-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json");
                        BatchRename.ExportManifest(manifest, _lastApplied, folder, rulesSnapshot, options);
                        _services.LogAction("批量重命名", "完成", $"已重命名 {_lastApplied.Count} 项，撤销清单 {manifest}");
                    }
                    catch (Exception ex) { _services.LogAction("批量重命名", "撤销清单写入失败", ex.Message); manifest = ""; }
                    _manual.Clear(); _selectedMap.Clear();
                    PageKit.SetOk(_status, $"已完成 {_lastApplied.Count} 项重命名。");
                    await RefreshPreviewNow();
                    MessageDialog.Info(PageKit.Owner(this), "重命名完成", $"已完成 {_lastApplied.Count} 项重命名。", manifest.Length > 0 ? "撤销清单已保存：" + manifest : "撤销清单写入失败，请手动导出。");
                }
                else
                {
                    string summary = result.Cancelled ? "已停止并回滚。" : "执行失败，已回滚。";
                    _services.LogAction("批量重命名", "中止", summary);
                    PageKit.SetError(_status, summary);
                    await RefreshPreviewNow();
                    MessageDialog.Error(PageKit.Owner(this), result.Cancelled ? "已停止" : "重命名失败", summary, result.Errors.Count > 0 ? string.Join("\n", result.Errors.Take(12)) : "");
                }
            }
            catch (Exception ex) { PageKit.SetError(_status, "执行异常：" + ex.Message); }
            finally { _cts.Dispose(); _cts = null; ResetProgress(); SetBusy(false); }
        }

        private async Task UndoLastAsync()
        {
            if (_busy || _lastApplied == null || _lastApplied.Count == 0) return;
            if (!MessageDialog.Confirm(PageKit.Owner(this), "撤销本次重命名", $"将还原最近一次执行的 {_lastApplied.Count} 项重命名，是否继续？", kind: MessageKind.Question, defaultAccept: false)) return;
            List<RenameItem> entries = _lastApplied.ToList();
            _cts = new CancellationTokenSource();
            SetBusy(true);
            ResetProgress();
            PageKit.SetOk(_status, $"正在撤销 {entries.Count} 项…");
            try
            {
                ApplyResult result = await Task.Run(() => BatchRename.UndoRename(entries,
                    (done, total, current) => ReportProgress("正在撤销", done, total, current),
                    () => _cts.Token.IsCancellationRequested));
                if (result.Errors.Count == 0 && !result.Cancelled)
                {
                    foreach (RenameItem item in result.Applied)
                        _services.LogAction("批量重命名", "撤销", $"{Path.Combine(Path.GetDirectoryName(item.Source) ?? "", item.TargetName)} → {item.Source}");
                    _lastApplied = null;
                    _manual.Clear(); _selectedMap.Clear();
                    PageKit.SetOk(_status, $"已撤销 {entries.Count} 项重命名。");
                    await RefreshPreviewNow();
                    MessageDialog.Info(PageKit.Owner(this), "撤销完成", $"已还原 {entries.Count} 项重命名。");
                }
                else
                {
                    foreach (string error in result.Errors) _services.LogAction("批量重命名", "撤销失败", error);
                    PageKit.SetError(_status, "撤销失败。");
                    MessageDialog.Error(PageKit.Owner(this), "撤销失败", result.Cancelled ? "撤销已取消并回滚。" : "部分项目无法撤销。", string.Join("\n", result.Errors.Take(12)));
                }
            }
            catch (Exception ex) { PageKit.SetError(_status, "撤销异常：" + ex.Message); }
            finally { _cts.Dispose(); _cts = null; ResetProgress(); SetBusy(false); }
        }

        private void ExportManifest()
        {
            if (_lastApplied == null || _lastApplied.Count == 0) return;
            var dialog = new SaveFileDialog
            {
                Title = "导出撤销清单", Filter = "撤销清单 (*.json)|*.json",
                FileName = "sakura-撤销清单-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json"
            };
            if (dialog.ShowDialog(PageKit.Owner(this)) != true) return;
            try
            {
                BatchRename.ExportManifest(dialog.FileName, _lastApplied, _lastFolder, _lastRules, _lastOptions);
                PageKit.SetOk(_status, "撤销清单已导出：" + dialog.FileName);
            }
            catch (Exception ex) { MessageDialog.Error(PageKit.Owner(this), "导出失败", ex.Message); }
        }

        private async Task ImportManifestAsync()
        {
            if (_busy) return;
            var dialog = new OpenFileDialog { Title = "导入撤销清单", Filter = "撤销清单 (*.json)|*.json|所有文件 (*.*)|*.*" };
            if (dialog.ShowDialog(PageKit.Owner(this)) != true) return;
            List<RenameItem> loaded;
            try { loaded = BatchRename.LoadManifest(dialog.FileName); }
            catch (Exception ex) { MessageDialog.Error(PageKit.Owner(this), "无法读取清单", ex.Message); return; }
            if (loaded.Count == 0) { MessageDialog.Warn(PageKit.Owner(this), "清单为空", "清单中没有可撤销的条目。"); return; }
            if (!MessageDialog.Confirm(PageKit.Owner(this), "导入清单撤销", $"将根据清单还原 {loaded.Count} 项重命名，是否继续？", kind: MessageKind.Question, defaultAccept: false)) return;
            _cts = new CancellationTokenSource();
            SetBusy(true);
            ResetProgress();
            PageKit.SetOk(_status, $"正在按清单撤销 {loaded.Count} 项…");
            try
            {
                ApplyResult result = await Task.Run(() => BatchRename.UndoManifest(loaded,
                    (done, total, current) => ReportProgress("正在撤销", done, total, current),
                    () => _cts.Token.IsCancellationRequested));
                if (result.Errors.Count == 0 && !result.Cancelled)
                {
                    foreach (RenameItem item in result.Applied)
                        _services.LogAction("批量重命名", "按清单撤销", $"{Path.Combine(Path.GetDirectoryName(item.Source) ?? "", item.TargetName)} → {item.Source}");
                    PageKit.SetOk(_status, $"已按清单还原 {loaded.Count} 项。");
                    await RefreshPreviewNow();
                    MessageDialog.Info(PageKit.Owner(this), "撤销完成", $"已按清单还原 {loaded.Count} 项重命名。");
                }
                else
                {
                    foreach (string error in result.Errors) _services.LogAction("批量重命名", "按清单撤销失败", error);
                    PageKit.SetError(_status, "按清单撤销失败。");
                    MessageDialog.Error(PageKit.Owner(this), "撤销失败", result.Cancelled ? "撤销已取消并回滚。" : "部分项目无法撤销。", string.Join("\n", result.Errors.Take(12)));
                }
            }
            catch (Exception ex) { PageKit.SetError(_status, "撤销异常：" + ex.Message); }
            finally { _cts.Dispose(); _cts = null; ResetProgress(); SetBusy(false); }
        }
    }
}
