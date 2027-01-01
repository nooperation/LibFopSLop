using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Views
{
    public partial class TextPromptWindow : Window
    {
        public TextPromptWindow()
        {
            InitializeComponent();
        }

        public TextPromptWindow(string title, string label, string initialValue = "", bool allowEmpty = false)
            : this()
        {
            Title = title;
            HeadingText.Text = title;
            LabelText.Text = label;
            AutomationProperties.SetName(ValueBox, label);
            ValueBox.Text = initialValue;
            _allowEmpty = allowEmpty;
            Opened += (_, _) =>
            {
                ValueBox.Focus();
                ValueBox.SelectAll();
            };
        }

        private readonly bool _allowEmpty;

        private void OnOkClick(object? sender, RoutedEventArgs e)
        {
            var value = ValueBox.Text?.Trim() ?? string.Empty;
            if (!_allowEmpty && value.Length == 0)
            {
                ErrorText.Show("Enter a value.");
                ErrorText.IsVisible = true;
                ValueBox.Focus();
                return;
            }

            Close(value);
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e)
        {
            Close(null);
        }
    }
}
