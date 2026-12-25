using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class PickEditorWindow : Window
    {
        public PickEditorWindow()
        {
            InitializeComponent();
        }

        public PickEditorWindow(MainViewModel owner, string name, string description, Guid pictureId)
            : this()
        {
            NameBox.Text = name;
            DescriptionBox.Text = description;
            Picture.Attach(owner, pictureId);
        }

        private void OnSaveClick(object? sender, RoutedEventArgs e)
        {
            var name = NameBox.Text?.Trim() ?? string.Empty;
            if (name.Length == 0)
            {
                NameBox.Focus();
                return;
            }

            Close(new PickEditResult(name, DescriptionBox.Text ?? string.Empty, Picture.PictureId));
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e)
        {
            Close(null);
        }
    }
}
