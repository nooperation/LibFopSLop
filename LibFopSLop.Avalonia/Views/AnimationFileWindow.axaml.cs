using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>File > Upload an animation: settings, a try on the own avatar, and the upload.</summary>
    public partial class AnimationFileWindow : Window
    {
        public AnimationFileWindow()
        {
            InitializeComponent();
        }

        public AnimationFileWindow(AnimationFileViewModel viewModel)
            : this()
        {
            DataContext = viewModel;
            viewModel.SaveRequested = async suggested =>
            {
                var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Save the animation",
                    SuggestedFileName = suggested,
                    DefaultExtension = "anim",
                    FileTypeChoices = [new FilePickerFileType("Second Life animation") { Patterns = ["*.anim"] }],
                });
                return file?.TryGetLocalPath();
            };
            Closed += (_, _) => viewModel.Dispose();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
