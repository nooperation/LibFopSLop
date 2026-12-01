using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Views
{
    public partial class ShortcutsWindow : Window
    {
        public ShortcutsWindow()
        {
            InitializeComponent();
            var builder = new StringBuilder();
            foreach (var shortcut in ViewerShortcuts.All)
            {
                builder.Append(shortcut.Keys);
                builder.Append(" — ");
                builder.AppendLine(shortcut.Action);
            }

            ShortcutText.Text = builder.ToString();
            Opened += (_, _) =>
            {
                ShortcutText.Focus();
                ShortcutText.CaretIndex = 0;
            };
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
