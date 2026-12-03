using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    public partial class GestureWindow : Window
    {
        public GestureWindow()
        {
            InitializeComponent();
        }

        public GestureWindow(MainViewModel owner, Guid itemId, string name, InventorySource source)
            : this()
        {
            var viewModel = new GestureEditorViewModel(owner, itemId, name, source);
            DataContext = viewModel;
            Title = $"Gesture — {name}";
            Opened += async (_, _) => await viewModel.LoadAsync();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
