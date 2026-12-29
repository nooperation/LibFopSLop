using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace LibFopSLop.Avalonia.Services;

/// <summary>The buttons under the small picture of the window that the taskbar shows.</summary>
internal enum TaskbarAction
{
    Sound = 1,
    DoNotDisturb,
    Music,
}

/// <param name="HasButtons">Buttons cannot be taken away once they are there, only hidden.</param>
/// <param name="Unread">Messages and mentions; 0 takes the number away.</param>
/// <param name="Music">Null without music, otherwise whether it plays (and not waits after a pause).</param>
/// <param name="Progress">Null, or how much is done from 0 to 1.</param>
internal sealed record TaskbarState(bool HasButtons, int Unread, bool IsSignedIn, bool IsMuted, bool IsBusy, bool? Music, double? Progress)
{
    internal static TaskbarState Nothing { get; } = new(false, 0, false, false, false, null, null);

    /// <summary>What fits into 16 pixels.</summary>
    internal string BadgeText => Unread switch
    {
        <= 0 => string.Empty,
        > 9 => "9+",
        _ => Unread.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    internal string BadgeDescription => Unread switch
    {
        <= 0 => string.Empty,
        1 => "1 unread message",
        _ => $"{Unread} unread messages",
    };

    internal (string Tip, bool IsEnabled, bool IsShown) Describe(TaskbarAction action)
    {
        return action switch
        {
            TaskbarAction.Sound => (IsMuted ? "Turn all sound on" : "Mute all sound", true, HasButtons),
            TaskbarAction.DoNotDisturb => (IsBusy ? "End Do Not Disturb" : "Do Not Disturb", IsSignedIn, HasButtons),
            _ => (Music == true ? "Pause the music" : "Play the music", true, HasButtons && Music is not null),
        };
    }
}

/// <summary>
/// The window's button in the Windows taskbar (ITaskbarList3): the number of unread messages on it, buttons under its
/// preview and the progress of an upload. Does nothing off Windows.
/// </summary>
internal sealed class TaskbarButton(Window window, Action<TaskbarAction> pressed) : IDisposable
{
    internal const uint CommandMessage = 0x0111;
    // THBN_CLICKED, in the high half of wParam
    internal const int ButtonClicked = 0x1800;
    // Beside the numbers of the music keys
    internal const int FirstId = 0x4D20;

    private const int SmallIconWidth = 49;
    private static readonly TaskbarAction[] s_actions = Enum.GetValues<TaskbarAction>();

    private readonly Dictionary<string, IntPtr> _icons = [];
    private ITaskbarList3? _taskbar;
    private IntPtr _handle;
    private uint _createdMessage;
    private bool _hasButtons;

    internal TaskbarState Shown { get; private set; } = TaskbarState.Nothing;

    internal bool IsStarted => _taskbar is not null;

    internal bool HasButtons => _hasButtons;

    /// <summary>The last call that Windows refused, for diagnostics.</summary>
    internal string? Problem { get; private set; }

    internal void Show(TaskbarState state)
    {
        if (state == Shown || (_taskbar is null && Start() == false))
        {
            return;
        }

        var before = Shown;
        Shown = state;
        if (state.BadgeText != before.BadgeText || state.Unread != before.Unread)
        {
            ShowBadge();
        }

        if (state.Progress != before.Progress)
        {
            ShowProgress();
        }

        ShowButtons();
    }

    public void Dispose()
    {
        if (_taskbar is not { } taskbar)
        {
            return;
        }

        Win32Properties.RemoveWndProcHookCallback(window, OnMessage);
        _taskbar = null;
        Marshal.FinalReleaseComObject(taskbar);
        foreach (var icon in _icons.Values)
        {
            DestroyIcon(icon);
        }

        _icons.Clear();
    }

    private bool Start()
    {
        if (OperatingSystem.IsWindows() == false || Problem is not null || window.TryGetPlatformHandle() is not { Handle: var handle } || handle == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            var taskbar = (ITaskbarList3)new TaskbarListComObject();
            if (Succeeded(taskbar.HrInit(), "HrInit") == false)
            {
                Marshal.FinalReleaseComObject(taskbar);
                return false;
            }

            _taskbar = taskbar;
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException)
        {
            // Windows without its own shell
            Problem = exception.Message;
            return false;
        }

        _handle = handle;
        // Sent when the button is made: again after the shell restarted, and when the window comes back from the notification area
        _createdMessage = RegisterWindowMessageW("TaskbarButtonCreated");
        Win32Properties.AddWndProcHookCallback(window, OnMessage);
        return true;
    }

    private IntPtr OnMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == _createdMessage)
        {
            _hasButtons = false;
            ShowBadge();
            ShowProgress();
            ShowButtons();
        }
        else if (message == CommandMessage && ActionOf(wParam) is { } action)
        {
            handled = true;
            pressed(action);
        }

        return IntPtr.Zero;
    }

    internal static TaskbarAction? ActionOf(IntPtr wParam)
    {
        var word = wParam.ToInt64();
        var action = (TaskbarAction)((word & 0xFFFF) - FirstId);
        return ((word >> 16) & 0xFFFF) == ButtonClicked && Enum.IsDefined(action) ? action : null;
    }

    private void ShowBadge()
    {
        var icon = Shown.BadgeText.Length == 0 ? IntPtr.Zero : IconFor(Shown.BadgeText, (context, size) => DrawBadge(context, size, Shown.BadgeText));
        Succeeded(_taskbar!.SetOverlayIcon(_handle, icon, Shown.BadgeDescription), "SetOverlayIcon");
    }

    private void ShowProgress()
    {
        if (Shown.Progress is not { } progress)
        {
            Succeeded(_taskbar!.SetProgressState(_handle, 0), "SetProgressState");
            return;
        }

        Succeeded(_taskbar!.SetProgressValue(_handle, (ulong)(Math.Clamp(progress, 0, 1) * 1000), 1000), "SetProgressValue");
    }

    private void ShowButtons()
    {
        var buttons = Array.ConvertAll(s_actions, Button);
        if (_hasButtons)
        {
            Succeeded(_taskbar!.ThumbBarUpdateButtons(_handle, (uint)buttons.Length, buttons), "ThumbBarUpdateButtons");
            return;
        }

        // Refused until Windows has made the taskbar button; its message asks again then
        _hasButtons = _taskbar!.ThumbBarAddButtons(_handle, (uint)buttons.Length, buttons) >= 0;
    }

    private ThumbButton Button(TaskbarAction action)
    {
        const uint WithIcon = 0x2;
        const uint WithTip = 0x4;
        const uint WithFlags = 0x8;
        const uint Disabled = 0x1;
        const uint Hidden = 0x8;
        var (tip, isEnabled, isShown) = Shown.Describe(action);
        var isOn = action switch
        {
            TaskbarAction.Sound => Shown.IsMuted,
            TaskbarAction.DoNotDisturb => Shown.IsBusy,
            _ => Shown.Music == true,
        };
        return new ThumbButton
        {
            Mask = WithIcon | WithTip | WithFlags,
            Id = (uint)(FirstId + (int)action),
            Icon = IconFor($"{action} {isOn}", (context, size) => DrawButton(context, size, action, isOn)),
            Tip = tip,
            Flags = (isEnabled ? 0 : Disabled) | (isShown ? 0 : Hidden),
        };
    }

    private IntPtr IconFor(string key, Action<DrawingContext, double> draw)
    {
        if (_icons.TryGetValue(key, out var known))
        {
            return known;
        }

        var size = Math.Max(16, GetSystemMetrics(SmallIconWidth));
        var bytes = Draw(size, draw);
        // An icon may be a PNG since Windows Vista
        var icon = CreateIconFromResourceEx(bytes, (uint)bytes.Length, true, 0x00030000, size, size, 0);
        if (icon != IntPtr.Zero)
        {
            _icons[key] = icon;
        }

        return icon;
    }

    /// <summary>All pictures as files, to look at them.</summary>
    internal static void Save(string folder, int size)
    {
        foreach (var text in (string[])["1", "8", "9+"])
        {
            File.WriteAllBytes(Path.Combine(folder, $"badge {text}.png"), Draw(size, (context, side) => DrawBadge(context, side, text)));
        }

        foreach (var action in s_actions)
        {
            File.WriteAllBytes(Path.Combine(folder, $"{action} off.png"), Draw(size, (context, side) => DrawButton(context, side, action, isOn: false)));
            File.WriteAllBytes(Path.Combine(folder, $"{action} on.png"), Draw(size, (context, side) => DrawButton(context, side, action, isOn: true)));
        }
    }

    private static byte[] Draw(int size, Action<DrawingContext, double> draw)
    {
        using var bitmap = new RenderTargetBitmap(new PixelSize(size, size));
        using (var context = bitmap.CreateDrawingContext())
        // Not the coloured edges of ClearType: what lies behind the icon is not known
        using (context.PushTextOptions(new TextOptions { TextRenderingMode = TextRenderingMode.Antialias }))
        {
            draw(context, size);
        }

        using var stream = new MemoryStream();
        bitmap.Save(stream);
        return stream.ToArray();
    }

    private static void DrawBadge(DrawingContext context, double size, string text)
    {
        context.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C)), null, new Rect(0, 0, size, size));
        var number = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default, weight: FontWeight.Bold), size * (text.Length > 1 ? 0.6 : 0.75), Brushes.White);
        context.DrawText(number, new Point((size - number.Width) / 2, (size - number.Height) / 2));
    }

    /// <summary>White on a blue disc, to be seen on a light taskbar as on a dark one.</summary>
    private static void DrawButton(DrawingContext context, double size, TaskbarAction action, bool isOn)
    {
        using var scale = context.PushTransform(Matrix.CreateScale(size / 16, size / 16));
        context.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x0B, 0x5C, 0xAD)), null, new Rect(0, 0, 16, 16));
        var line = new Pen(Brushes.White, 1.4, lineCap: PenLineCap.Round);
        switch (action)
        {
            case TaskbarAction.Sound:
                context.DrawGeometry(Brushes.White, null, Geometry.Parse("M3,6.3 L5,6.3 L8,3.6 L8,12.4 L5,9.7 L3,9.7 Z"));
                if (isOn)
                {
                    context.DrawLine(line, new Point(9.7, 6.3), new Point(13, 9.7));
                    context.DrawLine(line, new Point(13, 6.3), new Point(9.7, 9.7));
                }
                else
                {
                    context.DrawGeometry(null, line, Geometry.Parse("M10,6 A2.8,2.8 0 0 1 10,10"));
                    context.DrawGeometry(null, line, Geometry.Parse("M11.6,4.3 A5.2,5.2 0 0 1 11.6,11.7"));
                }

                break;
            case TaskbarAction.DoNotDisturb when isOn:
                context.DrawEllipse(Brushes.White, null, new Rect(3, 3, 10, 10));
                context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C)), null, new Rect(4.6, 7, 6.8, 2));
                break;
            case TaskbarAction.DoNotDisturb:
                context.DrawEllipse(null, line, new Rect(3.7, 3.7, 8.6, 8.6));
                context.DrawLine(line, new Point(5.8, 8), new Point(10.2, 8));
                break;
            default:
                context.DrawGeometry(Brushes.White, null, Geometry.Parse(isOn
                    ? "M5,4.5 L7.2,4.5 L7.2,11.5 L5,11.5 Z M8.8,4.5 L11,4.5 L11,11.5 L8.8,11.5 Z"
                    : "M6,4.2 L12,8 L6,11.8 Z"));
                break;
        }
    }

    private bool Succeeded(int result, string call)
    {
        if (result >= 0)
        {
            return true;
        }

        Problem = $"{call}: 0x{result:X8}";
        return false;
    }

    [ComImport]
    [Guid("56FDF344-FD6D-11D0-958A-006097C9A090")]
    private class TaskbarListComObject
    {
    }

    /// <summary>shobjidl_core.h. What is not used keeps the order.</summary>
    [ComImport]
    [Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        [PreserveSig]
        int HrInit();

        void AddTab(IntPtr window);

        void DeleteTab(IntPtr window);

        void ActivateTab(IntPtr window);

        void SetActiveAlt(IntPtr window);

        void MarkFullscreenWindow(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool isFullscreen);

        [PreserveSig]
        int SetProgressValue(IntPtr window, ulong completed, ulong total);

        [PreserveSig]
        int SetProgressState(IntPtr window, uint flags);

        void RegisterTab(IntPtr tab, IntPtr window);

        void UnregisterTab(IntPtr tab);

        void SetTabOrder(IntPtr tab, IntPtr before);

        void SetTabActive(IntPtr tab, IntPtr window, uint reserved);

        [PreserveSig]
        int ThumbBarAddButtons(IntPtr window, uint count, [MarshalAs(UnmanagedType.LPArray)] ThumbButton[] buttons);

        [PreserveSig]
        int ThumbBarUpdateButtons(IntPtr window, uint count, [MarshalAs(UnmanagedType.LPArray)] ThumbButton[] buttons);

        void ThumbBarSetImageList(IntPtr window, IntPtr images);

        [PreserveSig]
        int SetOverlayIcon(IntPtr window, IntPtr icon, [MarshalAs(UnmanagedType.LPWStr)] string description);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ThumbButton
    {
        public uint Mask;
        public uint Id;
        public uint Image;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string Tip;
        public uint Flags;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string name);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateIconFromResourceEx(byte[] bits, uint size, [MarshalAs(UnmanagedType.Bool)] bool isIcon, uint version, int width, int height, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);
}
