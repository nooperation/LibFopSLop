using Avalonia.Controls;
using Avalonia.Interactivity;

namespace LibFopSLop.Avalonia.Views
{
    public partial class ConfirmWindow : Window
    {
        public ConfirmWindow()
        {
            InitializeComponent();
        }

        public ConfirmWindow(string title, string message, string yesLabel = "Yes", string noLabel = "No")
            : this()
        {
            Title = title;
            HeadingText.Text = title;
            MessageText.Text = message;
            YesButton.Content = yesLabel;
            NoButton.Content = noLabel;
            Opened += (_, _) => NoButton.Focus();
        }

        private void OnYesClick(object? sender, RoutedEventArgs e)
        {
            Close(true);
        }

        private void OnNoClick(object? sender, RoutedEventArgs e)
        {
            Close(false);
        }
    }
}
