using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Sakura.App.Controls
{
    /// <summary>按钮忙碌态：保留原内容与可用状态，显示旋转图标 + 文案；恢复时还原。</summary>
    public static class BusyButton
    {
        private sealed class State
        {
            public object Content;
            public bool IsEnabled;
        }

        private static readonly ConditionalWeakTable<Button, State> States = new ConditionalWeakTable<Button, State>();

        public static void Set(Button button, bool busy, string text = "处理中…")
        {
            if (button == null) return;
            if (busy)
            {
                State existing;
                if (States.TryGetValue(button, out existing))
                {
                    var label = button.Content as StackPanel;
                    // 已在忙碌态，仅更新文案
                    if (label != null && label.Children.Count > 1 && label.Children[1] is TextBlock tb) tb.Text = text;
                    return;
                }
                var state = new State { Content = button.Content, IsEnabled = button.IsEnabled };
                States.Add(button, state);
                button.IsEnabled = false;
                var spinner = new TextBlock
                {
                    Text = "\uE895",
                    FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0),
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = new RotateTransform(0)
                };
                spinner.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
                var rotate = (RotateTransform)spinner.RenderTransform;
                var animation = new DoubleAnimation(0, 360, new Duration(TimeSpan.FromMilliseconds(900)))
                {
                    RepeatBehavior = RepeatBehavior.Forever
                };
                rotate.BeginAnimation(RotateTransform.AngleProperty, animation);
                var labelText = new TextBlock
                {
                    Text = text,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 13
                };
                var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                panel.Children.Add(spinner);
                panel.Children.Add(labelText);
                button.Content = panel;
            }
            else
            {
                State state;
                if (!States.TryGetValue(button, out state)) return;
                States.Remove(button);
                button.Content = state.Content;
                button.IsEnabled = state.IsEnabled;
            }
        }

        public static bool IsBusy(Button button)
        {
            return button != null && States.TryGetValue(button, out _);
        }
    }
}
