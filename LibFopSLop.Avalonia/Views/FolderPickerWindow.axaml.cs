using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class FolderPickerWindow : Window
    {
        public FolderPickerWindow()
        {
            InitializeComponent();
        }

        public FolderPickerWindow(IReadOnlyList<InventoryTreeNodeViewModel> roots)
            : this()
        {
            FolderTree.ItemsSource = roots;
            Opened += (_, _) =>
            {
                foreach (var root in roots)
                {
                    root.IsExpanded = true;
                }

                FolderTree.Focus();
            };
        }

        private void OnChooseClick(object? sender, RoutedEventArgs e)
        {
            if (FolderTree.SelectedItem is InventoryTreeNodeViewModel folder && folder.IsFolder == true)
            {
                Close(folder);
            }
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e)
        {
            Close(null);
        }
    }
}
