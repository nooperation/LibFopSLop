using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia;

/// <summary>
/// The minimised viewer as an icon in the notification area (QL11), for those who leave it running for its messages: the
/// icon has a dot while something is unread. The window is hidden by Windows itself, since hiding it through the
/// framework would close the way back for the windows it owns.
/// </summary>
public partial class MainWindow
{
    private const int HideWindowCommand = 0;
    private const int ShowMinimizedWithoutFocusCommand = 7;
    private const int TrayIconSize = 32;
    private TrayIcon? _trayIcon;
    private WindowIcon? _trayPlainIcon;
    private WindowIcon? _trayUnreadIcon;
    private WindowState _stateBeforeTray = WindowState.Normal;

    /// <summary>Whether the window is only an icon in the notification area now.</summary>
    internal bool IsInNotificationArea { get; private set; }

    internal string NotificationAreaText => _trayIcon?.ToolTipText ?? string.Empty;

    private void OnWindowStateChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != WindowStateProperty)
        {
            return;
        }

        if (WindowState == WindowState.Minimized)
        {
            _stateBeforeTray = e.OldValue is WindowState before && before != WindowState.Minimized ? before : WindowState.Normal;
            MoveToNotificationArea();
        }
        else if (IsInNotificationArea)
        {
            // Something else brought the window back
            LeaveNotificationArea();
        }

        // Not only at the next look at the foreground: the 3D view would be blank until then
        CheckForeground();
    }

    private void MoveToNotificationArea()
    {
        if (IsInNotificationArea || _viewModel is not { MinimizesToNotificationArea: true } model || SetNativeVisibility(HideWindowCommand) == false)
        {
            return;
        }

        IsInNotificationArea = true;
        _trayIcon ??= CreateTrayIcon();
        model.PropertyChanged += OnUnreadChanged;
        RefreshTrayIcon(model);
        _trayIcon.IsVisible = true;
        DiagnosticsHub.Record("notification-area", "Moved to the notification area.", new { text = NotificationAreaText });
    }

    /// <summary>Shows the window again as it was before it was minimised.</summary>
    internal void RestoreFromNotificationArea()
    {
        if (IsInNotificationArea == false)
        {
            return;
        }

        SetNativeVisibility(ShowMinimizedWithoutFocusCommand);
        WindowState = _stateBeforeTray;
        LeaveNotificationArea();
        Activate();
    }

    private void LeaveNotificationArea()
    {
        if (IsInNotificationArea == false)
        {
            // The change of the window's state was here first
            return;
        }

        IsInNotificationArea = false;
        if (_viewModel is { } model)
        {
            model.PropertyChanged -= OnUnreadChanged;
        }

        if (_trayIcon is not null)
        {
            _trayIcon.IsVisible = false;
        }

        DiagnosticsHub.Record("notification-area", "Back from the notification area.", new { state = WindowState.ToString() });
    }

    private TrayIcon CreateTrayIcon()
    {
        var open = new NativeMenuItem("Open FopSLop Viewer");
        open.Click += (_, _) => RestoreFromNotificationArea();
        var exit = new NativeMenuItem("Exit");
        exit.Click += (_, _) =>
        {
            RestoreFromNotificationArea();
            Close();
        };
        var icon = new TrayIcon { Menu = [open, new NativeMenuItemSeparator(), exit] };
        icon.Clicked += (_, _) => RestoreFromNotificationArea();
        if (Application.Current is { } application)
        {
            TrayIcon.SetIcons(application, [icon]);
        }

        return icon;
    }

    private void OnUnreadChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.UnreadSummary) or nameof(MainViewModel.UnreadForTaskbar) or nameof(MainViewModel.State) && sender is MainViewModel model)
        {
            RefreshTrayIcon(model);
        }
    }

    private void RefreshTrayIcon(MainViewModel model)
    {
        if (_trayIcon is not { } icon)
        {
            return;
        }

        icon.Icon = model.HasUnreadConversations || model.UnreadForTaskbar > 0
            ? _trayUnreadIcon ??= DrawTrayIcon(hasUnread: true)
            : _trayPlainIcon ??= DrawTrayIcon(hasUnread: false);
        icon.ToolTipText = TrayText(model.IsConnected, model.HasUnreadConversations ? model.UnreadSummary : model.UnreadForTaskbar > 0 ? $"{model.UnreadForTaskbar} unread in the open chat." : string.Empty);
    }

    /// <summary>Windows shows at most 127 characters.</summary>
    internal static string TrayText(bool isConnected, string unread)
    {
        var text = "FopSLop Viewer: " + (unread.Length > 0 ? unread : isConnected ? "signed in" : "not signed in");
        return text.Length > 127 ? text[..126] + "…" : text;
    }

    private static WindowIcon DrawTrayIcon(bool hasUnread)
    {
        var bitmap = new RenderTargetBitmap(new PixelSize(TrayIconSize, TrayIconSize));
        using (var context = bitmap.CreateDrawingContext())
        {
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x0B, 0x5C, 0xAD)), null, new Rect(0, 0, TrayIconSize, TrayIconSize), 7, 7);
            var letter = new FormattedText("F", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily.Default, weight: FontWeight.Bold), 24, Brushes.White);
            context.DrawText(letter, new Point((TrayIconSize - letter.Width) / 2, (TrayIconSize - letter.Height) / 2));
            if (hasUnread)
            {
                context.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xFF, 0x8C, 0x00)), new Pen(Brushes.White, 2), new Point(23, 9), 7, 7);
            }
        }

        return new WindowIcon(bitmap);
    }

    private bool SetNativeVisibility(int command)
    {
        if (OperatingSystem.IsWindows() == false || TryGetPlatformHandle() is not { Handle: var handle } || handle == IntPtr.Zero)
        {
            return false;
        }

        ShowWindow(handle, command);
        return true;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr window, int command);
}
