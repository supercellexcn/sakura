using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Sakura.App.Dialogs
{
    /// <summary>轻量圆角输入框（用于保存预设名称、手动改名等）。</summary>
    public sealed class InputDialog : Window
    {
        private readonly TextBox _box;
        private readonly string _acceptKey;

        private InputDialog(string title, string prompt, string initial, string acceptText, string rejectText, string acceptKey)
        {
            _acceptKey = acceptKey;
            Title = title;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = System.Windows.Media.Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            SizeToContent = SizeToContent.Height;
            Width = 430;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI");
            FontSize = 13;
            UseLayoutRounding = true;

            var grid = new Grid { Margin = new Thickness(18) };
            var card = new Border
            {
                CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(20, 16, 20, 18)
            };
            card.SetResourceReference(Border.BackgroundProperty, "Brush.WindowOpaque");
            card.SetResourceReference(Border.BorderBrushProperty, "Brush.CardBorder");
            card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Direction = 270, Opacity = 0.35 };
            var stack = new StackPanel();
            var titleText = new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
            titleText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text");
            var promptText = new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
            promptText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
            promptText.FontSize = 12.5;
            _box = new TextBox { Text = initial ?? "", MinHeight = 34 };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            var cancel = new Button { Content = rejectText, MinWidth = 80, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
            cancel.SetResourceReference(StyleProperty, "Button.Base");
            cancel.Click += (s, e) => { DialogResult = false; };
            var ok = new Button { Content = acceptText, MinWidth = 80, IsDefault = true };
            ok.SetResourceReference(StyleProperty, "Button.Primary");
            ok.Click += (s, e) => { DialogResult = true; };
            buttons.Children.Add(cancel);
            buttons.Children.Add(ok);
            stack.Children.Add(titleText);
            stack.Children.Add(promptText);
            stack.Children.Add(_box);
            stack.Children.Add(buttons);
            card.Child = stack;
            grid.Children.Add(card);
            Content = grid;
            Loaded += (s, e) => { _box.Focus(); _box.SelectAll(); };
        }

        /// <summary>返回 null 表示取消，否则返回非空文本。</summary>
        public static string Show(Window owner, string title, string prompt, string initial = "", string acceptText = "确定", string rejectText = "取消")
        {
            var dialog = new InputDialog(title, prompt, initial, acceptText, rejectText, "ok") { Owner = owner };
            bool? result = dialog.ShowDialog();
            if (result != true) return null;
            string text = (dialog._box.Text ?? "").Trim();
            return text.Length == 0 ? null : text;
        }
    }
}
