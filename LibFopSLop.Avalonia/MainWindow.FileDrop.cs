using Avalonia.Input;
using Avalonia.Platform.Storage;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.Views;

namespace LibFopSLop.Avalonia;

/// <summary>Files dropped on the main window open in the window that the File menu has for them. Nothing is uploaded by the drop.</summary>
public partial class MainWindow
{
    private void TakeFileDrops()
    {
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            if (e.DataTransfer.Contains(DataFormat.File))
            {
                e.DragEffects = _viewModel is { IsConnected: true } ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            }
        }, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (_viewModel is { IsConnected: true } && e.DataTransfer.TryGetFiles() is { Length: > 0 } items)
            {
                e.Handled = true;
                var paths = items.Select(item => item.TryGetLocalPath()).OfType<string>().ToArray();
                RunInBackground(() => OpenDroppedAsync(paths));
            }
        }, handledEventsToo: true);
    }

    private async Task OpenDroppedAsync(string[] paths)
    {
        if (_viewModel is null || paths.Length == 0)
        {
            return;
        }

        if (paths is [var folder] && Directory.Exists(folder))
        {
            ShowBulkUploadWindow(await Task.Run(() => BulkUploadPlanner.CollectFilesRecursive(folder)), folder);
            return;
        }

        var use = DroppedFiles.UseOf(paths);
        DiagnosticsHub.Record("file-drop", "Files dropped on the main window.", new { paths, use = use.ToString() });
        if (use == DroppedFileUse.ModelOrMaterials)
        {
            var answer = await ConfirmWindow.Choice(
                Path.GetFileName(paths[0]),
                "Upload the whole model, or only its materials? You see the price first.",
                "Model",
                "Materials").ShowDialog<int?>(this);
            if (answer is not (0 or 1))
            {
                return;
            }

            if (answer == 1)
            {
                await ShowMaterialFileAsync(paths[0]);
                return;
            }

            use = DroppedFileUse.Model;
        }

        switch (use)
        {
            case DroppedFileUse.Animation:
                await ShowAnimationFileAsync(paths[0]);
                break;
            case DroppedFileUse.Model when ShowModelUploadWindow()?.DataContext is ViewModels.ModelUploadViewModel model:
                await model.LoadAsync(paths[0]);
                break;
            case DroppedFileUse.Objects:
                ShowBuildFromFile(paths[0]);
                break;
            case DroppedFileUse.Upload:
                ShowBulkUploadWindow(paths, null);
                break;
            default:
                _viewModel.AddSystemNotice(
                    "These files cannot be used here. Drop pictures, sounds (.wav, .ogg), one animation (.bvh, .anim), one model (.dae, .gltf, .glb, .obj) or a file of saved objects.");
                break;
        }
    }
}
