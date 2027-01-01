using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;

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
            SetName(YesButton, yesLabel, "Yes", "Yes, continue");
            SetName(NoButton, noLabel, "No", "No, cancel");
            SpokenQuestion.Explain(NoButton, message);
            Opened += (_, _) => NoButton.Focus();
        }

        /// <summary>
        /// Three-button form (the official yesnocancelbuttons template): shown with ShowDialog&lt;int?&gt; (null when the window is closed), it closes with 0
        /// for <paramref name="yesLabel"/>, 1 for <paramref name="altLabel"/> and -1 for Cancel.
        /// </summary>
        public static ConfirmWindow Choice(string title, string message, string yesLabel, string altLabel)
        {
            var window = new ConfirmWindow(title, message, yesLabel, "Cancel") { _choice = true };
            window.AltButton.Content = altLabel;
            window.AltButton.IsVisible = true;
            AutomationProperties.SetName(window.AltButton, altLabel);
            return window;
        }

        /// <summary>A plain yes or no says what it does; any other label is read as it is shown.</summary>
        private static void SetName(Button button, string label, string plain, string spoken) =>
            AutomationProperties.SetName(button, label == plain ? spoken : label);

        private bool _choice;

        private void OnYesClick(object? sender, RoutedEventArgs e)
        {
            Close(_choice ? 0 : true);
        }

        private void OnAltClick(object? sender, RoutedEventArgs e)
        {
            Close(1);
        }

        private void OnNoClick(object? sender, RoutedEventArgs e)
        {
            Close(_choice ? -1 : false);
        }
    }
}
