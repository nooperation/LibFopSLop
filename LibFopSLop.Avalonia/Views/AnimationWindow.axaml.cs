using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    public partial class AnimationWindow : Window
    {
        public AnimationWindow()
        {
            InitializeComponent();
        }

        public AnimationWindow(MainViewModel owner, Guid itemId, string name, InventorySource source)
            : this()
        {
            var viewModel = new AnimationWindowViewModel(owner, itemId, name, source);
            DataContext = viewModel;
            Title = $"Animation — {name}";
            Opened += async (_, _) => await viewModel.LoadAsync();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
