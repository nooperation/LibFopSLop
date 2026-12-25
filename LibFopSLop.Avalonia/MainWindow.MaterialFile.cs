using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.Views;
using LibFopSLop.Client.Models;

namespace LibFopSLop.Avalonia;

/// <summary>Opening a glTF file to upload its materials.</summary>
public partial class MainWindow
{
    private async void OnMaterialFileClick(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a file with materials",
            FileTypeFilter = [new FilePickerFileType("glTF files") { Patterns = ["*.gltf", "*.glb"] }],
        });
        if (files is [var file] && file.TryGetLocalPath() is { } path)
        {
            await ShowMaterialFileAsync(path);
        }
    }

    /// <summary>Shows the materials of a file. Null when shown, otherwise why not (said in the chat as well).</summary>
    public async Task<string?> ShowMaterialFileAsync(string path)
    {
        if (_viewModel is null)
        {
            return "Not ready.";
        }

        try
        {
            var materials = await MaterialFileViewModel.OpenAsync(_viewModel, path);
            new MaterialFileWindow(materials).Show(this);
            return null;
        }
        catch (Exception exception) when (exception is ModelImportException or IOException or UnauthorizedAccessException)
        {
            var text = $"{Path.GetFileName(path)} cannot be used. {exception.Message}";
            _viewModel.AddSystemNotice(text, ChatMessageKind.Error);
            DiagnosticsHub.Record("material-file", "Refused.", new { text });
            return text;
        }
    }
}
