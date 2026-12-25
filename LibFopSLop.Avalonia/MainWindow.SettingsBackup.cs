using System.Text.Json;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia;

/// <summary>Saving the preferences to a file and loading them back (<see cref="SettingsBackup"/>).</summary>
public partial class MainWindow
{
    private static readonly FilePickerFileType s_settingsFile = new("Viewer settings") { Patterns = ["*.json"] };

    private async void OnExportSettingsClick(object? sender, RoutedEventArgs e)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save settings to a file",
            SuggestedFileName = "viewer-settings.json",
            DefaultExtension = "json",
            FileTypeChoices = [s_settingsFile],
        });
        if (file?.TryGetLocalPath() is { } path)
        {
            ExportSettings(path);
        }
    }

    private async void OnImportSettingsClick(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Load settings from a file",
            FileTypeFilter = [s_settingsFile],
        });
        if (files is [var file] && file.TryGetLocalPath() is { } path)
        {
            ImportSettings(path);
        }
    }

    internal bool ExportSettings(string path)
    {
        if (_viewModel is null)
        {
            return false;
        }

        try
        {
            File.WriteAllText(path, SettingsBackup.Export(_viewModel.Settings));
            _viewModel.AddSystemNotice($"Settings saved to {path}. The account and password are not in the file.");
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _viewModel.AddSystemNotice("The settings could not be saved: " + exception.Message, ChatMessageKind.Error);
            return false;
        }
    }

    internal bool ImportSettings(string path)
    {
        if (_viewModel is null)
        {
            return false;
        }

        try
        {
            var count = SettingsBackup.Import(File.ReadAllText(path), _viewModel.Settings);
            _viewModel.ApplyPreferences();
            _viewModel.AddSystemNotice($"{count} settings loaded. Restart the viewer to be sure all of them are in use.");
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _viewModel.AddSystemNotice("The settings could not be loaded: " + exception.Message, ChatMessageKind.Error);
            return false;
        }
    }
}
