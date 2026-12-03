using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class AttachmentsWindow : Window
    {
        private readonly AttachmentsViewModel? _viewModel;

        public AttachmentsWindow()
        {
            InitializeComponent();
        }

        public AttachmentsWindow(MainViewModel owner)
            : this()
        {
            _viewModel = new AttachmentsViewModel(owner);
            DataContext = _viewModel;
            Closed += (_, _) => _viewModel.Dispose();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
