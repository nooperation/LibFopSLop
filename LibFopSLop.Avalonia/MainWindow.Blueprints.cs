using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.Views;
using LibFopSLop.Client.Blueprints;

namespace LibFopSLop.Avalonia;

/// <summary>Saving own objects to a file and building them from one.</summary>
public partial class MainWindow
{
    private static readonly FilePickerFileType s_objectsFile = new("Saved objects") { Patterns = ["*.slobjects.json", "*.json"] };

    private async Task SaveObjectsToFileAsync(IReadOnlyList<Guid> rootIds)
    {
        if (_viewModel is null)
        {
            return;
        }

        try
        {
            _viewModel.AddSystemNotice("Reading the objects…");
            var capture = await _viewModel.CaptureObjectsAsync(rootIds);
            var name = capture.Blueprint.Objects[0].Parts[0].Name;
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save objects to a file",
                SuggestedFileName = string.Concat(name.Split(Path.GetInvalidFileNameChars())) + ".slobjects.json",
                DefaultExtension = "json",
                FileTypeChoices = [s_objectsFile],
            });
            if (file?.TryGetLocalPath() is { } path)
            {
                await File.WriteAllTextAsync(path, capture.Blueprint.Write());
                _viewModel.AddSystemNotice(MainViewModel.DescribeCapture(capture, path));
            }
        }
        catch (Exception exception)
        {
            _viewModel.AddSystemNotice($"The objects were not saved. {ErrorText.Describe(exception)}", ChatMessageKind.Error);
        }
    }

    private async void OnBuildFromFileClick(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Build objects from a file",
            FileTypeFilter = [s_objectsFile],
        });
        if (files is [var file] && file.TryGetLocalPath() is { } path)
        {
            ShowBuildFromFile(path);
        }
    }

    /// <summary>Shows what a file holds and offers to build it. False when it cannot be read.</summary>
    public bool ShowBuildFromFile(string path)
    {
        if (_viewModel is null)
        {
            return false;
        }

        try
        {
            if (new FileInfo(path).Length > ObjectBlueprint.LargestFile)
            {
                throw new BlueprintException("The file is too large.");
            }

            new BlueprintWindow(_viewModel, Path.GetFileName(path), ObjectBlueprint.Read(File.ReadAllText(path))).Show(this);
            return true;
        }
        catch (Exception exception) when (exception is BlueprintException or IOException or UnauthorizedAccessException)
        {
            _viewModel.AddSystemNotice($"The file could not be used. {ErrorText.Describe(exception)}", ChatMessageKind.Error);
            return false;
        }
    }
}
