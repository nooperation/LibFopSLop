using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>File > Upload materials: the materials of a glTF file, which of them to take, and the upload.</summary>
    public partial class MaterialFileWindow : Window
    {
        public MaterialFileWindow()
        {
            InitializeComponent();
        }

        public MaterialFileWindow(MaterialFileViewModel viewModel)
            : this()
        {
            DataContext = viewModel;
            Closed += (_, _) => viewModel.Dispose();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
