using System.Runtime.InteropServices;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia;

/// <summary>What the viewer's button in the taskbar shows, and what the buttons under its preview do.</summary>
public partial class MainWindow
{
    private TaskbarButton? _taskbarButton;

    internal TaskbarButton? TaskbarButton => _taskbarButton;

    private void StartTaskbarButton()
    {
        _taskbarButton = new TaskbarButton(this, OnTaskbarAction);
        Closed += (_, _) => _taskbarButton.Dispose();
        RefreshTaskbarButton();
    }

    private void RefreshTaskbarButton()
    {
        if (_taskbarButton is not { } button || _viewModel is not { } model)
        {
            return;
        }

        if (model.ShowsTaskbarState == false)
        {
            button.Show(TaskbarState.Nothing);
            return;
        }

        bool? music = _music?.State switch
        {
            MusicState.Connecting or MusicState.Playing or MusicState.Reconnecting => true,
            MusicState.Paused => false,
            _ => null,
        };
        button.Show(new TaskbarState(true, model.UnreadForTaskbar, model.IsConnected, model.MuteAllAudio, model.IsDoNotDisturb, music, model.LongWorkProgress));
    }

    /// <summary>What Windows sends when a button under the preview is clicked.</summary>
    internal void SendTaskbarPress(TaskbarAction action)
    {
        if (OperatingSystem.IsWindows() && TryGetPlatformHandle() is { Handle: var handle })
        {
            PostMessageW(handle, TaskbarButton.CommandMessage, (TaskbarButton.ButtonClicked << 16) | (TaskbarButton.FirstId + (int)action), 0);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);

    internal void OnTaskbarAction(TaskbarAction action)
    {
        DiagnosticsHub.Record("taskbar", "Button under the preview.", new { action = action.ToString() });
        switch (action)
        {
            case TaskbarAction.Sound when _viewModel is { } model:
                model.MuteAllAudio = model.MuteAllAudio == false;
                model.Announcer.Announce(model.MuteAllAudio ? "All sound is off." : "Sound is on.", AnnouncementPriority.Polite);
                break;
            case TaskbarAction.DoNotDisturb when _viewModel is { } model:
                RunInBackground(model.ToggleDoNotDisturbAsync);
                break;
            case TaskbarAction.Music:
                OnMediaKey(MediaKey.PlayPause);
                break;
        }
    }
}
