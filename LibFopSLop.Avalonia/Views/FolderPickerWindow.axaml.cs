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

        /// <param name="heading">What the folder is for, instead of a place to put something.</param>
        public FolderPickerWindow(IReadOnlyList<InventoryTreeNodeViewModel> roots, string? heading = null)
            : this()
        {
            if (heading is not null)
            {
                HeadingText.Text = heading;
                global::Avalonia.Automation.AutomationProperties.SetName(this, heading);
            }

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
