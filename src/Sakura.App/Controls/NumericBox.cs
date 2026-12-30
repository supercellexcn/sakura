using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Sakura.App.Controls
{
    /// <summary>带上下步进按钮的数字输入框（对应旧版 QSpinBox）：1–65535 之类范围、失焦钳制。</summary>
    public sealed class NumericBox : Grid
    {
        private readonly TextBox _box;
        private readonly Button _up;
        private readonly Button _down;
        private int _minimum = 0;
        private int _maximum = 999999;
        private int _value;
        private bool _silent;

        public event EventHandler ValueChanged;

        public NumericBox()
        {
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            _box = new TextBox { MinHeight = 34, VerticalContentAlignment = VerticalAlignment.Center, Text = "0" };
            _box.PreviewTextInput += (s, e) => { e.Handled = e.Text.AnyNonDigit(); };
            DataObject.AddPastingHandler(_box, OnPaste);
            _box.TextChanged += (s, e) => OnTextChanged();
            _box.LostFocus += (s, e) => CommitClamp();
            _box.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Up) { Step(1); e.Handled = true; }
                else if (e.Key == Key.Down) { Step(-1); e.Handled = true; }
            };
            SetColumn(_box, 0);
            Children.Add(_box);

            var spinner = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) };
            _up = MakeSpinButton("\uE70E", () => Step(1));
            _down = MakeSpinButton("\uE70D", () => Step(-1));
            spinner.Children.Add(_up);
            spinner.Children.Add(_down);
            SetColumn(spinner, 1);
            Children.Add(spinner);
        }

        private static Button MakeSpinButton(string glyph, Action click)
        {
            var button = new Button
            {
                Width = 20,
                Height = 16,
                MinHeight = 0,
                MinWidth = 0,
                Padding = new Thickness(0),
                Focusable = false,
                Style = (Style)Application.Current.FindResource("Button.Icon"),
                Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            button.Click += (s, e) => click();
            return button;
        }

        public int Minimum { get => _minimum; set => _minimum = value; }
        public int Maximum { get => _maximum; set => _maximum = value; }

        public int Value
        {
            get => _value;
            set
            {
                int clamped = Clamp(value);
                if (_value == clamped && _box.Text == clamped.ToString(CultureInfo.InvariantCulture)) return;
                _value = clamped;
                _silent = true;
                _box.Text = clamped.ToString(CultureInfo.InvariantCulture);
                _silent = false;
                ValueChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public TextBox Box => _box;

        public void SetValueSilent(int value)
        {
            _value = Clamp(value);
            _silent = true;
            _box.Text = _value.ToString(CultureInfo.InvariantCulture);
            _silent = false;
        }

        public void FocusBox() => _box.Focus();

        private void OnTextChanged()
        {
            if (_silent) return;
            if (int.TryParse(_box.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            {
                int clamped = Clamp(parsed);
                if (clamped != _value)
                {
                    _value = clamped;
                    ValueChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        private void CommitClamp()
        {
            int parsed = _value;
            if (int.TryParse(_box.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int raw))
                parsed = Clamp(raw);
            _silent = true;
            _value = parsed;
            _box.Text = _value.ToString(CultureInfo.InvariantCulture);
            _silent = false;
        }

        private void OnPaste(object sender, DataObjectPastingEventArgs e)
        {
            string text = e.DataObject.GetData(typeof(string)) as string ?? "";
            if (text.AnyNonDigit()) e.CancelCommand();
        }

        private void Step(int delta)
        {
            CommitClamp();
            int next = Clamp(_value + delta);
            if (next == _value) return;
            _value = next;
            _silent = true;
            _box.Text = _value.ToString(CultureInfo.InvariantCulture);
            _silent = false;
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }

        private int Clamp(int value)
        {
            if (value < _minimum) return _minimum;
            if (value > _maximum) return _maximum;
            return value;
        }
    }

    internal static class NumericTextExtensions
    {
        public static bool AnyNonDigit(this string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            foreach (char c in text) if (c < '0' || c > '9') return true;
            return false;
        }
    }
}
