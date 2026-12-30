using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using Sakura.App.Controls;
using Sakura.App.Dialogs;
using Sakura.Platform;

namespace Sakura.App.Pages
{
    internal sealed class Choice
    {
        public string Label { get; set; }
        public string Value { get; set; }
        public override string ToString() => Label;
    }

    /// <summary>文本输入框 + 浏览… 按钮的路径选择控件。</summary>
    internal sealed class PathPicker : Grid
    {
        public TextBox Box { get; }
        public Button BrowseButton { get; }

        public PathPicker(bool folder, string title, params NativeFileDialog.Filter[] filters)
        {
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Box = new TextBox { MinHeight = 34 };
            BrowseButton = new Button { Content = "浏览…", MinWidth = 78, Margin = new Thickness(8, 0, 0, 0), Style = PageKit.SecondaryButtonStyle() };
            BrowseButton.Click += (s, e) =>
            {
                Window owner = Window.GetWindow(this);
                string picked = folder ? NativeFileDialog.PickFolder(owner, title) : NativeFileDialog.PickFile(owner, title, filters);
                if (!string.IsNullOrEmpty(picked)) Box.Text = picked;
            };
            SetColumn(Box, 0);
            SetColumn(BrowseButton, 1);
            Children.Add(Box);
            Children.Add(BrowseButton);
        }

        public string Text
        {
            get => (Box.Text ?? "").Trim();
            set => Box.Text = value ?? "";
        }
    }

    internal static class PageKit
    {
        private static Style _secondary;
        private static Style _primary;
        private static Style _ghost;

        internal static Style SecondaryButtonStyle() => _secondary ?? (_secondary = (Style)Application.Current.FindResource("Button.Base"));
        internal static Style PrimaryButtonStyle() => _primary ?? (_primary = (Style)Application.Current.FindResource("Button.Primary"));
        internal static Style GhostButtonStyle() => _ghost ?? (_ghost = (Style)Application.Current.FindResource("Button.Ghost"));

        public static Window Owner(FrameworkElement element) => Window.GetWindow(element);

        public static Border Card(Thickness margin, double padding = 16)
        {
            var card = new Border { Padding = new Thickness(padding), Margin = margin };
            card.SetResourceReference(FrameworkElement.StyleProperty, "Card");
            return card;
        }

        public static TextBlock Caption(string text)
        {
            var tb = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
            tb.SetResourceReference(TextBlock.StyleProperty, "Caption");
            return tb;
        }

        public static TextBlock Text(string text, double size = 13, bool bold = false, string brushKey = "Brush.Text")
        {
            var tb = new TextBlock { Text = text, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            if (!string.IsNullOrEmpty(brushKey)) tb.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
            return tb;
        }

        public static StackPanel Field(string label, UIElement control, double top = 0)
        {
            var stack = new StackPanel { Margin = new Thickness(0, top, 0, 0) };
            var caption = Caption(label);
            caption.Margin = new Thickness(0, 0, 0, 6);
            stack.Children.Add(caption);
            stack.Children.Add(control);
            return stack;
        }

        public static Button Primary(string text, RoutedEventHandler click, double minWidth = 88)
        {
            var button = new Button { Content = text, MinWidth = minWidth, Style = PrimaryButtonStyle() };
            button.Click += click;
            return button;
        }

        public static Button Secondary(string text, RoutedEventHandler click, double minWidth = 78, double marginLeft = 0)
        {
            var button = new Button { Content = text, MinWidth = minWidth, Margin = new Thickness(marginLeft, 0, 0, 0), Style = SecondaryButtonStyle() };
            button.Click += click;
            return button;
        }

        public static List<Choice> Choices(IEnumerable<string[]> options)
        {
            return options.Select(o => new Choice { Label = o[0], Value = o[1] }).ToList();
        }

        public static ComboBox Combo(IList<Choice> choices, string selected = null)
        {
            var combo = new ComboBox { ItemsSource = choices, DisplayMemberPath = "Label", SelectedValuePath = "Value", MinHeight = 34, MinWidth = 110 };
            if (selected != null) combo.SelectedValue = selected;
            if (combo.SelectedItem == null && choices.Count > 0) combo.SelectedIndex = 0;
            return combo;
        }

        public static string ComboValue(ComboBox combo)
        {
            if (combo.SelectedItem is Choice choice) return choice.Value;
            return combo.SelectedValue?.ToString() ?? "";
        }

        public static void SetComboValue(ComboBox combo, string value)
        {
            combo.SelectedValue = value;
            if (combo.SelectedItem == null && combo.Items.Count > 0) combo.SelectedIndex = 0;
        }

        public static DataGrid Grid(params DataGridColumn[] columns)
        {
            var grid = new DataGrid { IsReadOnly = false };
            foreach (DataGridColumn column in columns) grid.Columns.Add(column);
            return grid;
        }

        private static void ApplyColumnWidth(DataGridColumn column, double width, bool star)
        {
            if (star) column.Width = new DataGridLength(width <= 0 ? 1 : width, DataGridLengthUnitType.Star);
            else if (width > 0) column.Width = new DataGridLength(width);
            else column.Width = DataGridLength.Auto;
        }

        /// <summary>文本列：中间省略（保留首尾），悬停显示完整内容。</summary>
        public static DataGridTemplateColumn TextColumn(string header, string path, double width = 0, bool star = false, string tooltipPath = null)
        {
            var factory = new FrameworkElementFactory(typeof(MiddleEllipsisTextBlock));
            factory.SetBinding(MiddleEllipsisTextBlock.FullTextProperty, new Binding(path) { Mode = BindingMode.OneWay });
            if (!string.IsNullOrEmpty(tooltipPath))
                factory.SetBinding(MiddleEllipsisTextBlock.ToolTipTextProperty, new Binding(tooltipPath) { Mode = BindingMode.OneWay });
            var column = new DataGridTemplateColumn
            {
                Header = header,
                CellTemplate = new DataTemplate { VisualTree = factory },
                IsReadOnly = true
            };
            ApplyColumnWidth(column, width, star);
            return column;
        }

        /// <summary>状态列：语义色圆角徽章（对应旧版 StatusDelegate）。</summary>
        public static DataGridTemplateColumn StatusColumn(string header, string path, double width = 0, bool star = false)
        {
            var factory = new FrameworkElementFactory(typeof(StatusBadge));
            factory.SetBinding(StatusBadge.TextProperty, new Binding(path) { Mode = BindingMode.OneWay });
            var column = new DataGridTemplateColumn
            {
                Header = header,
                CellTemplate = new DataTemplate { VisualTree = factory },
                IsReadOnly = true
            };
            ApplyColumnWidth(column, width, star);
            return column;
        }

        public static ProgressBar Progressbar()
        {
            return new ProgressBar { Minimum = 0, Maximum = 1, Value = 0, Height = 8, Margin = new Thickness(0, 0, 0, 8) };
        }

        /// <summary>等待页面结束忙碌状态（带超时），供退出收尾使用。</summary>
        public static async Task<bool> WaitIdleAsync(Func<bool> isBusy, TimeSpan timeout)
        {
            if (isBusy == null) return true;
            if (!isBusy()) return true;
            DateTime deadline = DateTime.UtcNow + timeout;
            while (isBusy() && DateTime.UtcNow < deadline)
                await Task.Delay(40).ConfigureAwait(true);
            return !isBusy();
        }

        public static DataGridTemplateColumn CheckColumn(string header, string path, double width = 44, string enabledPath = null)
        {
            var factory = new FrameworkElementFactory(typeof(CheckBox));
            factory.SetBinding(ToggleButton.IsCheckedProperty, new Binding(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
            if (!string.IsNullOrEmpty(enabledPath))
                factory.SetBinding(UIElement.IsEnabledProperty, new Binding(enabledPath) { Mode = BindingMode.OneWay });
            factory.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            factory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            return new DataGridTemplateColumn
            {
                Header = header,
                CellTemplate = new DataTemplate { VisualTree = factory },
                Width = width,
                IsReadOnly = false
            };
        }

        public static Border Banner(string text, string bgKey = "Brush.InfoBg", string fgKey = "Brush.InfoFg")
        {
            var tb = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
            tb.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
            var border = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(12, 9, 12, 9), Child = tb };
            border.SetResourceReference(Border.BackgroundProperty, bgKey);
            return border;
        }

        public static StackPanel Toolbar(params UIElement[] elements)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (UIElement element in elements) panel.Children.Add(element);
            return panel;
        }

        public static void SetError(TextBlock status, string text)
        {
            status.SetResourceReference(TextBlock.ForegroundProperty, "Brush.DangerFg");
            status.Text = text;
        }

        public static void SetOk(TextBlock status, string text)
        {
            status.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
            status.Text = text;
        }
    }
}
