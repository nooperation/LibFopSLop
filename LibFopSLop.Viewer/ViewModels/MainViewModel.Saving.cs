using System.Diagnostics;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels;

/// <summary>Tells when what belongs to the user cannot be saved, tries again, and tells when it could be.</summary>
public sealed partial class MainViewModel
{
    private static readonly TimeSpan s_savingPause = TimeSpan.FromSeconds(15);
    private DispatcherTimer? _savingTimer;
    private bool _toldUnsaved;

    internal void WatchSaving()
    {
        OwnFiles.Changed += () => Dispatcher.UIThread.Post(CheckSaving);
        CheckSaving();
    }

    private void CheckSaving()
    {
        var unsaved = OwnFiles.Unsaved;
        if (unsaved.Count == 0)
        {
            _savingTimer?.Stop();
            if (_toldUnsaved)
            {
                _toldUnsaved = false;
                AddSystemNotice("Everything is saved again.");
            }

            return;
        }

        if (_savingTimer is null)
        {
            _savingTimer = new DispatcherTimer { Interval = s_savingPause };
            _savingTimer.Tick += (_, _) => RetrySaving();
        }

        _savingTimer.Start();
        if (_toldUnsaved == false && SavingTrouble(unsaved, s_savingPause) is { } text)
        {
            _toldUnsaved = true;
            AddSystemNotice(text, ChatMessageKind.Error);
            DiagnosticsHub.Record("saving", "Not everything can be saved.", new { files = unsaved.Select(static file => new { file.Path, reason = file.Reason.Message }).ToArray() });
        }
    }

    private async void RetrySaving()
    {
        await TrySavingAsync().ConfigureAwait(true);
        CheckSaving();
    }

    /// <summary>Tries everything that is not saved once more. False when something still is not.</summary>
    internal async Task<bool> TrySavingAsync()
    {
        if (OwnFiles.Unsaved.Any(static file => file.Path == ViewerSettings.SettingsPath))
        {
            _settings.Save();
        }

        await Task.Run(OwnFiles.Retry).ConfigureAwait(true);
        await ChatLogService.FlushAsync().ConfigureAwait(true);
        return OwnFiles.Unsaved.Count == 0;
    }

    /// <summary>
    /// What to tell; null as long as it is not worth it. A full disk is told at once. Other things pass by themselves, such as a virus
    /// scanner that has the file open.
    /// </summary>
    internal static string? SavingTrouble(IReadOnlyList<UnsavedFile> unsaved, TimeSpan patience)
    {
        if (unsaved.FirstOrDefault(static file => OwnFiles.IsDiskFull(file.Reason)) is { } full)
        {
            return $"The disk {Path.GetPathRoot(full.Path)} is full. Settings, chat logs and notes cannot be saved there. The viewer keeps them and saves them as soon as there is room.";
        }

        if (unsaved.FirstOrDefault(file => Stopwatch.GetElapsedTime(file.Since) >= patience) is not { } stuck)
        {
            return null;
        }

        var reason = stuck.Reason is UnauthorizedAccessException ? "the viewer may not write there." : stuck.Reason.Message;
        return $"{stuck.Path} cannot be saved: {reason} The viewer keeps what it would write and tries again.";
    }
}
