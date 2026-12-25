using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.Views;

namespace LibFopSLop.Avalonia;

/// <summary>Opening an animation file to try and upload it.</summary>
public partial class MainWindow
{
    private async void OnAnimationFileClick(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose an animation",
            FileTypeFilter = [new FilePickerFileType("Animations") { Patterns = ["*.bvh", "*.anim"] }],
        });
        if (files is [var file] && file.TryGetLocalPath() is { } path)
        {
            await ShowAnimationFileAsync(path);
        }
    }

    /// <summary>Shows the animation of a file. Null when shown, otherwise why not (said in the chat as well).</summary>
    public async Task<string?> ShowAnimationFileAsync(string path)
    {
        if (_viewModel is null)
        {
            return "Not ready.";
        }

        try
        {
            var animation = await AnimationFileViewModel.OpenAsync(_viewModel, path);
            new AnimationFileWindow(animation).Show(this);
            return null;
        }
        catch (Exception exception) when (exception is BvhException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            var text = $"{Path.GetFileName(path)} cannot be used. {exception.Message}";
            _viewModel.AddSystemNotice(text, ChatMessageKind.Error);
            DiagnosticsHub.Record("animation-file", "Refused.", new { text });
            return text;
        }
    }
}
