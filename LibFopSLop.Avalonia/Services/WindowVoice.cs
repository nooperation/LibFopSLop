using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Data.Converters;
using Avalonia.Threading;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Says announcements in the window that is in use. The status bar of the main window shows all of them, but a screen reader
    /// need not listen to a window behind another one; so it is a live region only while no other window of the viewer is in use.
    /// </summary>
    public static class WindowVoice
    {
        private static readonly AttachedProperty<Voice?> s_voiceProperty = AvaloniaProperty.RegisterAttached<Window, Voice?>("Voice", typeof(WindowVoice));
        private static AnnouncementService? s_announcer;

        /// <summary>For the lines of the main window, from <see cref="AnnouncementService.IsOtherWindowInUse"/>.</summary>
        public static readonly IValueConverter PoliteHere = new FuncValueConverter<bool, AutomationLiveSetting>(static isOther => isOther ? AutomationLiveSetting.Off : AutomationLiveSetting.Polite);
        public static readonly IValueConverter AssertiveHere = new FuncValueConverter<bool, AutomationLiveSetting>(static isOther => isOther ? AutomationLiveSetting.Off : AutomationLiveSetting.Assertive);

        public static void Start(AnnouncementService announcer)
        {
            s_announcer = announcer;
            announcer.SayInWindow = Say;
            WindowBase.IsActiveProperty.Changed.AddClassHandler<Window>(static (_, _) => s_announcer!.IsOtherWindowInUse = WindowInUse() is not null);
        }

        /// <summary>The window of the viewer that has the keyboard, unless it is the main one.</summary>
        private static Window? WindowInUse() => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows
            .FirstOrDefault(static window => window is { IsActive: true, IsVisible: true } and not MainWindow);

        private static WindowSpeech Say(string text, AnnouncementPriority priority)
        {
            if (LiveRegions.IsSaying(text))
            {
                return WindowSpeech.SaidByItsStatusLine;
            }

            if (WindowInUse() is not { } window)
            {
                return WindowSpeech.None;
            }

            if (window.GetValue(s_voiceProperty) is not { } voice)
            {
                if (OverlayLayer.GetOverlayLayer(window) is not { } layer)
                {
                    return WindowSpeech.None;
                }

                voice = new Voice(window, layer);
                window.SetValue(s_voiceProperty, voice);
            }

            voice.Say(text, priority);
            return WindowSpeech.Said;
        }

        private sealed class Voice
        {
            private readonly Line _polite;
            private readonly Line _urgent;
            private (string Text, AnnouncementPriority Priority, long At)? _last;

            public Voice(Window window, OverlayLayer layer)
            {
                _polite = new Line(layer, AutomationLiveSetting.Polite);
                _urgent = new Line(layer, AutomationLiveSetting.Assertive);
                window.Closed += (_, _) =>
                {
                    // A question that closes with its answer takes what was just said with it
                    if (_last is { } last && Environment.TickCount64 - last.At < LiveLines.Stay.TotalMilliseconds)
                    {
                        s_announcer?.SayAgain(last.Text, last.Priority);
                    }
                };
            }

            public void Say(string text, AnnouncementPriority priority)
            {
                _last = (text, priority, Environment.TickCount64);
                (priority == AnnouncementPriority.Assertive ? _urgent : _polite).Add(text);
            }
        }

        private sealed class Line
        {
            private readonly TextBlock _block = new() { Width = 1, Height = 1, Opacity = 0, IsHitTestVisible = false };
            private readonly LiveLines _lines;

            public Line(OverlayLayer layer, AutomationLiveSetting setting)
            {
                AutomationProperties.SetLiveSetting(_block, setting);
                _lines = new LiveLines(text => _block.Text = text, static (action, time) => DispatcherTimer.RunOnce(action, time));
                layer.Children.Add(_block);
            }

            public void Add(string text)
            {
                if (_block.IsLoaded)
                {
                    _lines.Add(text);
                    return;
                }

                // Only a change of what is there already is told
                _block.Loaded += OnLoaded;
                void OnLoaded(object? sender, EventArgs e)
                {
                    _block.Loaded -= OnLoaded;
                    Dispatcher.UIThread.Post(() => _lines.Add(text), DispatcherPriority.Background);
                }
            }
        }
    }
}
