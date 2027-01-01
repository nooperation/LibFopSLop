using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The text a preprocessed script becomes (the "Preprocessed" tab of other viewers).</summary>
    public partial class ExpandedScriptWindow : Window
    {
        public ExpandedScriptWindow()
        {
            InitializeComponent();
        }

        public void Load(string name, PreparedScript prepared)
        {
            Title = $"What the compiler gets: {name}";
            if (prepared.Result is not { } result)
            {
                NoteText.Show("This script does not use the preprocessor. It goes to the compiler as it is.");
                OutputText.Text = prepared.Upload;
                return;
            }

            var errors = result.Messages.Where(static message => message.IsError).Select(static message => $"Line {message.Line}: {message.Text}");
            var note = EditorViewModel.DescribePreparation(prepared).Trim();
            NoteText.Show(result.HasErrors ? string.Join('\n', errors)
                : note.Length > 0 ? note
                : $"{result.Output.Length:N0} characters.");
            OutputText.Text = result.Output;
        }

        private async void OnCopyClick(object? sender, RoutedEventArgs e)
        {
            if (Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(OutputText.Text ?? string.Empty);
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
