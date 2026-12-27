using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.Views;

namespace LibFopSLop.Avalonia;

/// <summary>File > Snapshot to disk: a picture with the last choices of the snapshot window, saved without a question.</summary>
public partial class MainWindow
{
    private bool _isSavingSnapshot;

    private async void OnSnapshotToDiskRequested(object? sender, EventArgs e) => await SaveSnapshotToDiskAsync();

    /// <summary>Returns the file, or null when there is no picture; why not is announced.</summary>
    internal async Task<string?> SaveSnapshotToDiskAsync()
    {
        if (_viewModel is not { } viewModel || _isSavingSnapshot)
        {
            return null;
        }

        _isSavingSnapshot = true;
        try
        {
            CenterTabs.SelectedItem = WorldTab; // Only a view that is showing renders
            UpdateLayout();
            var settings = viewModel.Settings;
            var limit = WorldViewport.MaximumSnapshotSize;
            var (width, height) = SnapshotWindow.FlatSize(settings, WorldViewport);
            var capture = await WorldViewport.CaptureSnapshotAsync(
                new WorldSnapshotOptions(Math.Clamp(width, 16, limit), Math.Clamp(height, 16, limit), settings.SnapshotInterface, settings.SnapshotHud, settings.SnapshotHideAvatars),
                TimeSpan.FromSeconds(20));
            if (capture is null)
            {
                return NoSnapshot(viewModel, "The world view gave no picture.");
            }

            var format = (SnapshotFormat)settings.SnapshotFormat;
            var folder = SnapshotFiles.Folder(settings);
            var quality = settings.SnapshotQuality;
            var now = TrueTime.Now.LocalDateTime;
            var path = await Task.Run(() => SnapshotFiles.Write(folder, SnapshotEncoder.Encode(capture, format, quality), format, now));
            // Only for the resident; the official viewer lets everybody around hear and see it (llviewerwindow.cpp:5251)
            viewModel.PlayUiSound(Audio.SoundIds.UiSnapshot);
            viewModel.AddSystemMessage($"The snapshot is saved: {path}", ChatMessageKind.System);
            viewModel.Announcer.Announce("The snapshot is saved.", AnnouncementPriority.Polite);
            DiagnosticsHub.Record("snapshot", "Snapshot saved to disk.", new { path, capture.Width, capture.Height });
            return path;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            return NoSnapshot(viewModel, exception.Message);
        }
        finally
        {
            _isSavingSnapshot = false;
        }
    }

    private static string? NoSnapshot(ViewModels.MainViewModel viewModel, string reason)
    {
        viewModel.AddSystemMessage("No snapshot was saved. " + reason, ChatMessageKind.System);
        viewModel.Announcer.Announce("No snapshot was saved.", AnnouncementPriority.Assertive);
        DiagnosticsHub.Record("snapshot", "Snapshot not saved.", new { reason });
        return null;
    }
}
