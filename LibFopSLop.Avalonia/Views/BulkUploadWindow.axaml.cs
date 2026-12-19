using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>LLFloaterBulkUpload: confirms the count and total cost once, then uploads every file.</summary>
    public partial class BulkUploadWindow : Window
    {
        public BulkUploadWindow()
        {
            InitializeComponent();
        }

        public BulkUploadWindow(BulkUploadViewModel viewModel)
            : this()
        {
            DataContext = viewModel;
            viewModel.Completed += (_, _) => CloseButton.Content = "Close";
            Closing += (_, args) =>
            {
                // The uploads cannot be recalled once sent; keep the window until they finish.
                if (viewModel.IsBusy)
                {
                    args.Cancel = true;
                }
            };
        }

        public BulkUploadViewModel? ViewModel => DataContext as BulkUploadViewModel;

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
