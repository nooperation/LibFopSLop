using Avalonia.Controls;
using Avalonia.Interactivity;

namespace LibFopSLop.Avalonia.Views
{
    public partial class ItemPropertiesWindow : Window
    {
        public ItemPropertiesWindow()
        {
            InitializeComponent();
        }

        public ItemPropertiesWindow(string itemName, string details)
            : this()
        {
            Title = $"Properties — {itemName}";
            HeadingText.Text = itemName;
            DetailsBox.Text = details;
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
