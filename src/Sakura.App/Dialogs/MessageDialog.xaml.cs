using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Sakura.App.Dialogs
{
    public enum MessageKind
    {
        Information,
        Warning,
        Error,
        Question,
        Success
    }

    public enum MessageButtonRole
    {
        Accept,
        Reject,
        Neutral
    }

    public sealed class MessageButton
    {
        public string Text { get; }
        public string Key { get; }
        public MessageButtonRole Role { get; }

        public MessageButton(string text, string key, MessageButtonRole role = MessageButtonRole.Neutral)
        {
            Text = text;
            Key = key;
            Role = role;
        }
    }

    public sealed class MessageDialogOptions
    {
        public MessageKind Kind { get; set; } = MessageKind.Information;
        public string Title { get; set; } = "";
        public string Text { get; set; } = "";
        public string InformativeText { get; set; } = "";
        public IList<string> DetailPaths { get; set; }
        public IList<MessageButton> Buttons { get; set; }
        public string DefaultButtonKey { get; set; }
        public double Width { get; set; } = 470;
    }

    /// <summary>统一的应用内圆角弹窗：语义徽标在标题栏左侧，支持自定义按钮与路径清单。</summary>
    public partial class MessageDialog : Window
    {
        private string _resultKey = "";
        private Options _options;

        private sealed class Options
        {
            public IList<MessageButton> Buttons;
            public string DefaultKey;
            public string RejectKey;
        }

        private MessageDialog(MessageDialogOptions options)
        {
            InitializeComponent();
            Width = options.Width;
            Title = string.IsNullOrEmpty(options.Title) ? "sakura" : options.Title;
            TitleText.Text = options.Title ?? "";
            BodyText.Text = options.Text ?? "";
            if (!string.IsNullOrEmpty(options.InformativeText))
            {
                InfoText.Text = options.InformativeText;
                InfoText.Visibility = Visibility.Visible;
            }
            if (options.DetailPaths != null && options.DetailPaths.Count > 0)
            {
                DetailBox.Text = string.Join(Environment.NewLine, options.DetailPaths);
                DetailPanel.Visibility = Visibility.Visible;
            }
            ApplyKind(options.Kind);
            BuildButtons(options, out _options);
        }

        private void ApplyKind(MessageKind kind)
        {
            string bg, fg, glyph;
            switch (kind)
            {
                case MessageKind.Warning:
                    bg = "Brush.WarningBg"; fg = "Brush.WarningFg"; glyph = "!"; break;
                case MessageKind.Error:
                    bg = "Brush.DangerBg"; fg = "Brush.DangerFg"; glyph = "✕"; break;
                case MessageKind.Question:
                    bg = "Brush.InfoBg"; fg = "Brush.InfoFg"; glyph = "?"; break;
                case MessageKind.Success:
                    bg = "Brush.SuccessBg"; fg = "Brush.SuccessFg"; glyph = "✓"; break;
                default:
                    bg = "Brush.InfoBg"; fg = "Brush.InfoFg"; glyph = "i"; break;
            }
            Badge.SetResourceReference(Border.BackgroundProperty, bg);
            BadgeGlyph.SetResourceReference(TextBlock.ForegroundProperty, fg);
            BadgeGlyph.Text = glyph;
        }

        private void BuildButtons(MessageDialogOptions options, out Options built)
        {
            IList<MessageButton> buttons = options.Buttons;
            if (buttons == null || buttons.Count == 0)
                buttons = new[] { new MessageButton("知道了", "ok", MessageButtonRole.Accept) };
            string defaultKey = options.DefaultButtonKey;
            if (string.IsNullOrEmpty(defaultKey))
                defaultKey = buttons.Count == 1 ? buttons[0].Key : buttons[buttons.Count - 1].Key;

            string rejectKey = "";
            foreach (MessageButton button in buttons)
            {
                if (button.Role == MessageButtonRole.Reject && rejectKey.Length == 0) rejectKey = button.Key;
                var wpfButton = new Button
                {
                    Content = button.Text,
                    Tag = button.Key,
                    MinWidth = 84,
                    Margin = new Thickness(10, 0, 0, 0),
                    IsDefault = button.Key == defaultKey,
                    IsCancel = button.Role == MessageButtonRole.Reject && button.Key == defaultKey
                };
                wpfButton.SetResourceReference(StyleProperty, button.Key == defaultKey ? "Button.Primary" : "Button.Base");
                wpfButton.Click += (s, e) => Finish(button.Key);
                ButtonPanel.Children.Add(wpfButton);
            }
            if (rejectKey.Length == 0) rejectKey = defaultKey;
            built = new Options { Buttons = buttons, DefaultKey = defaultKey, RejectKey = rejectKey };
        }

        private void Finish(string key)
        {
            _resultKey = key ?? "";
            try { DialogResult = true; } catch { Close(); }
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Finish(_options != null ? _options.RejectKey : "");
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Finish(_options != null ? _options.RejectKey : "");
                e.Handled = true;
                return;
            }
            base.OnPreviewKeyDown(e);
        }

        protected override void OnClosed(EventArgs e)
        {
            if (string.IsNullOrEmpty(_resultKey) && _options != null) _resultKey = _options.RejectKey;
            base.OnClosed(e);
        }

        /// <summary>显示模态弹窗，返回被点击按钮的 Key。</summary>
        public static string Show(Window owner, MessageDialogOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            var dialog = new MessageDialog(options);
            if (owner != null && owner.IsVisible)
            {
                dialog.Owner = owner;
                dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                dialog.Owner = null;
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
            dialog.ShowDialog();
            return dialog._resultKey;
        }

        public static void Info(Window owner, string title, string text, string informative = "")
        {
            Show(owner, new MessageDialogOptions { Kind = MessageKind.Information, Title = title, Text = text, InformativeText = informative });
        }

        public static void Warn(Window owner, string title, string text, string informative = "")
        {
            Show(owner, new MessageDialogOptions { Kind = MessageKind.Warning, Title = title, Text = text, InformativeText = informative });
        }

        public static void Error(Window owner, string title, string text, string informative = "")
        {
            Show(owner, new MessageDialogOptions { Kind = MessageKind.Error, Title = title, Text = text, InformativeText = informative });
        }

        /// <summary>是 / 否 确认框：左「是」右「否」，默认选中「否」。</summary>
        public static bool Confirm(Window owner, string title, string text, string informative = "",
            string acceptText = "是", string rejectText = "否", bool defaultAccept = false, MessageKind kind = MessageKind.Question)
        {
            string key = Show(owner, new MessageDialogOptions
            {
                Kind = kind,
                Title = title,
                Text = text,
                InformativeText = informative,
                Buttons = new[]
                {
                    new MessageButton(acceptText, "accept", MessageButtonRole.Accept),
                    new MessageButton(rejectText, "reject", MessageButtonRole.Reject)
                },
                DefaultButtonKey = defaultAccept ? "accept" : "reject"
            });
            return key == "accept";
        }
    }
}
