using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The Preprocessor menu of the script editor.</summary>
    public partial class EditorWindow
    {
        private ExpandedScriptWindow? _expandedWindow;

        private void OnPreprocessorMenuOpened(object? sender, RoutedEventArgs e)
        {
            if (ViewModel is not { } view)
            {
                return;
            }

            var settings = view.Owner.Settings;
            PreprocessorOnItem.IsChecked = settings.ScriptPreprocessor;
            PreprocessorSwitchItem.IsChecked = settings.ScriptSwitches;
            PreprocessorListsItem.IsChecked = settings.ScriptLazyLists;
            PreprocessorUnusedItem.IsChecked = settings.ScriptRemoveUnused;
            PreprocessorCompactItem.IsChecked = settings.ScriptCompact;
            PreprocessorNoFolderItem.IsVisible = settings.ScriptIncludeFolder.Length > 0;
            PreprocessorNoFolderItem.Header = $"Do not use the folder {Path.GetFileName(Path.TrimEndingDirectorySeparator(settings.ScriptIncludeFolder)).Replace("_", "__", StringComparison.Ordinal)}";
        }

        private async void OnPreprocessorClick(object? sender, RoutedEventArgs e)
        {
            if (ViewModel is not { } view || sender is not MenuItem { Tag: string command } item)
            {
                return;
            }

            var settings = view.Owner.Settings;
            switch (command)
            {
                case "show":
                    await ShowExpandedAsync();
                    return;
                case "on":
                    settings.ScriptPreprocessor = item.IsChecked;
                    break;
                case "switch":
                    settings.ScriptSwitches = item.IsChecked;
                    break;
                case "lists":
                    settings.ScriptLazyLists = item.IsChecked;
                    break;
                case "unused":
                    settings.ScriptRemoveUnused = item.IsChecked;
                    break;
                case "compact":
                    settings.ScriptCompact = item.IsChecked;
                    break;
                case "noFolder":
                    settings.ScriptIncludeFolder = string.Empty;
                    break;
                case "folder":
                    if (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Folder with files for #include" }) is not [var chosen]
                        || chosen.TryGetLocalPath() is not { } path)
                    {
                        return;
                    }

                    settings.ScriptIncludeFolder = path;
                    view.ReportStatus($"#include takes files from {path} too. What a script includes is stored with it.");
                    break;
            }

            settings.Save();
        }

        /// <summary>Opens the text the compiler would get from the script as it is now.</summary>
        internal async Task ShowExpandedAsync()
        {
            if (ViewModel is not { IsScript: true } view)
            {
                return;
            }

            if (view.UsesPreprocessor == false)
            {
                view.ReportStatus(view.IsLuauLanguage ? "The preprocessor is for LSL scripts." : "The preprocessor is switched off, so the compiler gets the script as it is.");
                return;
            }

            try
            {
                view.ReportStatus("Preprocessing…");
                var prepared = await view.PrepareAsync();
                view.ReportStatus("Preprocessed. Nothing was saved.");
                if (_expandedWindow is null)
                {
                    _expandedWindow = new ExpandedScriptWindow();
                    _expandedWindow.Closed += (_, _) => _expandedWindow = null;
                    _expandedWindow.Show(this);
                }

                _expandedWindow.Load(view.ItemName, prepared);
                _expandedWindow.Activate();
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                view.ReportFileError(ErrorText.Describe(exception));
            }
        }
    }
}
