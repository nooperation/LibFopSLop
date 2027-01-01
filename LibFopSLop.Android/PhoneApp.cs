using Android.Views.Accessibility;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Media;
using Avalonia.Themes.Fluent2;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.Audio.Voice;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using Application = Avalonia.Application;

namespace LibFopSLop.Phone;

/// <summary>The app on Avalonia's side: one view model for the life of the process, and a screen over it whenever Android wants one.</summary>
public sealed class PhoneApp : Application
{
    // Looking at another app for a moment must not cost a new loading
    private static readonly TimeSpan s_worldKept = TimeSpan.FromMinutes(3);

    // Who looks at a phone for a minute will not spend half of it before a cover
    private static readonly TimeSpan s_longestArrival = TimeSpan.FromSeconds(10);

    private static MainViewModel? s_viewModel;
    private static PhoneScreen? s_screen;
    private static DiagnosticsServer? s_diagnostics;
    private static DispatcherTimer? s_freeing;
    private static PhoneClock? s_clock;
    private static PhoneMusic? s_music;

    internal static PhoneVoice? Voice { get; private set; }

    public override void Initialize()
    {
        // The app's own blue, not the colour of the wallpaper: it stands next to the chosen tab and the headings
        foreach (var (name, colour) in new[] { ("", "#3A8FCB"), ("Light1", "#63ACE0"), ("Light2", "#8CC8FF"), ("Light3", "#B5DCFF"), ("Dark1", "#2B77AB"), ("Dark2", "#1F5F8B"), ("Dark3", "#17496B") })
        {
            Resources[$"SystemAccentColor{name}"] = Color.Parse(colour);
        }

        Styles.Add(new Fluent2Theme());
        Styles.Add(PhoneStyle.RestingRows());
        // Until the settings are read. Android's clock and battery are drawn to be seen over it.
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    /// <summary>Light or dark: what was chosen in Settings, else what the phone is set to.</summary>
    private static PhoneLook WantedLook(ViewerSettings settings) => settings.PhoneLook switch
    {
        1 => PhoneStyle.Light,
        2 => PhoneStyle.Dark,
        _ => MainActivity.IsNight ? PhoneStyle.Dark : PhoneStyle.Light,
    };

    private static void UseLook(PhoneLook look)
    {
        PhoneStyle.Look = look;
        if (Current is { } app)
        {
            // What the theme draws by itself: boxes to write in, switches, buttons
            app.RequestedThemeVariant = look.IsLight ? ThemeVariant.Light : ThemeVariant.Dark;
        }
    }

    /// <summary>
    /// The phone went from light to dark, or the choice in Settings changed. Everything on the screen keeps the colours it
    /// was made with, so the screen is made again; the view model lives on.
    /// </summary>
    internal static void FollowLook(bool isFromSettings = false)
    {
        if (s_viewModel is not { } viewModel || MainActivity.Current is not { } activity || ReferenceEquals(WantedLook(viewModel.Settings), PhoneStyle.Look))
        {
            return;
        }

        var place = s_screen?.Place;
        var offers = s_screen?.Offers ?? [];
        activity.Content = CreateScreen();
        s_screen?.AskAgain(offers);
        // Once the new screen stands where the old one stood, nothing may still list the old one
        var screen = s_screen;
        Dispatcher.UIThread.Post(() =>
        {
            for (var above = screen?.GetVisualParent(); above is not null; above = above.GetVisualParent())
            {
                PhoneStyle.ForgetGone(above as Control);
            }
        }, DispatcherPriority.Background);
        if (place is not { } was)
        {
            return;
        }

        // The new screen begins where the old one was: the tab, and the chat that was read or these settings
        s_screen?.Return(isFromSettings ? (was.Tab, null) : was);
        if (isFromSettings)
        {
            s_screen?.OpenSettings();
        }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IActivityApplicationLifetime lifetime)
        {
            lifetime.MainViewFactory = CreateScreen;
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Whether somebody can see the app. In the background it may do as little as it can.</summary>
    internal static void SetInFront(bool isInFront)
    {
        if (s_viewModel is { } viewModel)
        {
            viewModel.SetWindowActive(isInFront);
            if (isInFront == false && viewModel.IsConnected)
            {
                viewModel.CompactTextOnlyMemory();
            }
        }

        s_screen?.SetInFront(isInFront);
        s_clock?.SetInFront(isInFront);
        Voice?.SetInFront(isInFront);
        PhoneNotifications.SetInFront(isInFront);
        s_freeing ??= new DispatcherTimer(s_worldKept, DispatcherPriority.Background, static (timer, _) =>
        {
            (timer as DispatcherTimer)?.Stop();
            FreeMemory();
        });
        s_freeing.Stop();
        if (isInFront)
        {
            SessionService.Refresh();
        }
        else
        {
            s_freeing.Start();
        }
    }

    /// <summary>
    /// Nobody sees the world, so its textures can go; Android ends the apps that take much memory first. They come back from
    /// the disk cache.
    /// </summary>
    private static void FreeMemory() => Dispatcher.UIThread.Post(static () => s_viewModel?.FreeUnseenWorldMemory(TimeSpan.Zero));

    internal static void OpenConversation(Guid target) => Dispatcher.UIThread.Post(() => s_screen?.OpenConversation(target));

    /// <summary>"Answer" was tapped in the notification of a call.</summary>
    internal static void AnswerCall() => Dispatcher.UIThread.Post(static () => _ = Voice?.AnswerAsync());

    /// <summary>A Second Life link was tapped in another app.</summary>
    internal static void OpenLink(string link) => Dispatcher.UIThread.Post(() => s_screen?.OpenLink(link));

    internal static void OpenNotice(Guid id) => Dispatcher.UIThread.Post(() => s_screen?.OpenNotice(id));

    /// <summary>For tests: "world" or "chat".</summary>
    private static void SelectView(string view)
    {
        if (view == "world")
        {
            s_screen?.OpenWorld();
        }
        else
        {
            s_screen?.CloseWorld();
        }
    }

    private static Control CreateScreen()
    {
        var viewModel = s_viewModel ??= Start();
        UseLook(WantedLook(viewModel.Settings));
        // Before the next one is made: letting go also takes back what a 3D view has told the view model
        s_screen?.Release();
        return s_screen = new PhoneScreen(viewModel, s_music!, Voice!);
    }

    /// <summary>Has TalkBack say it, when it is on.</summary>
    private static void Speak(string text)
    {
        var context = Android.App.Application.Context;
        if (context.GetSystemService(Android.Content.Context.AccessibilityService) is not AccessibilityManager { IsEnabled: true } manager)
        {
            return;
        }

#pragma warning disable CA1422 // Its successor asks for a view that shows the text; most of these are shown nowhere
        var spoken = OperatingSystem.IsAndroidVersionAtLeast(30) ? new AccessibilityEvent((int)EventTypes.Announcement) : AccessibilityEvent.Obtain(EventTypes.Announcement);
#pragma warning restore CA1422
        if (spoken is null)
        {
            return;
        }

        spoken.PackageName = context.PackageName;
        spoken.Text?.Add(new Java.Lang.String(text));
        manager.SendAccessibilityEvent(spoken);
    }

    private static MainViewModel Start()
    {
        CrashReporter.MarkUiThread();
        Dispatcher.UIThread.UnhandledException += static (_, e) =>
        {
            if (CrashReporter.HandleUiThreadException(e.Exception))
            {
                e.Handled = true;
            }
        };
        CredentialProtector.Vault = new KeyStoreCredentials();
        VoiceAudioDevices.Factory = static isForVoice => new AndroidAudioDevice(isForVoice);
        DataUse.Start(ViewerSettings.DataUsePath);
        DiagnosticsHub.ConfigureFromEnvironment();
        DiagnosticsTraceListener.Attach();
        var isFirstStart = File.Exists(ViewerSettings.SettingsPath) == false;
        var settings = ViewerSettings.Load();
        // The list of chats on a phone is there until one is closed, not until the next sign-in
        settings.ReopenChats = true;
        var announcer = new AnnouncementService(settings);
        announcer.Announced += static (_, announcement) =>
        {
            Speak(announcement.Text);
            s_screen?.Hear(announcement);
        };
        var viewModel = new MainViewModel(settings, announcer)
        {
            LongestWorldSettling = s_longestArrival,
            MusicGoesOnBehind = true,
            IsTextOnly = settings.StartsInWorld == false && PhoneScreen.IsFixture == false,
        };
        if (isFirstStart)
        {
            // The lightest way of drawing until it is known what a phone can bear. Through the view model, which sets
            // everything else that lite mode stands for.
            viewModel.WorldLiteMode = true;
            viewModel.WorldUltraLite = true;
            // Sharper and cooler than 60, which the picture would be made smaller for
            viewModel.WorldMaximumFrameRate = 30;
            // Tapping twice walks there
            viewModel.WorldDoubleClickAction = 1;
            // A phone changes its network every time it leaves the house
            viewModel.ReconnectAutomatically = true;
            settings.ShowMessagePopups = true;
            // The sounds of the world stop behind other apps
            settings.MuteWhenMinimized = true;
            // The keys at the side of the phone set how loud music is
            settings.AudioLevelMusic = 1;
            settings.Save();
        }

        if (settings.HasPhoneVoiceLevel == false)
        {
            // Not only at the first start: the app was there before it had voice
            settings.HasPhoneVoiceLevel = true;
            settings.AudioLevelVoice = 1;
            settings.Save();
        }

        FrameHints.Start(global::Android.App.Application.Context);
        PhoneNotifications.Follow(viewModel);
        SessionService.Follow(viewModel);
        s_music = new PhoneMusic(viewModel, static request => s_screen?.AskForMusicAsync(request) ?? Task.FromResult(false));
        Voice = new PhoneVoice(viewModel, static text => s_screen?.Tell(text), static card => s_screen?.Ask(card));
        s_clock = new PhoneClock(viewModel, static () => s_screen?.World);
        s_clock.Checked += Voice.Update;
        s_clock.Start();

        ViewerCaches.Register(viewModel);
        CrashReporter.AddSection("Session", viewModel.DescribeSessionForCrashReport);
        CrashReporter.AddSection("Renderer", static () => s_screen?.World?.DescribeForCrashReport());
        CrashReporter.AddSection("Settings", viewModel.DescribeSettingsForCrashReport);
        viewModel.WatchSaving();
        s_diagnostics = DiagnosticsServer.StartFromEnvironment(viewModel, static () => s_screen?.World, SelectView);
        if (s_diagnostics is not null)
        {
            s_diagnostics.TopLevelAccessor = static () => TopLevel.GetTopLevel(s_screen);
            s_diagnostics.MusicAccessor = static () => s_music?.Player;
            s_diagnostics.AppAction = static (name, value) => FrameHints.Try(name, value) ?? PhoneNotifications.Try(name, value);
        }

        if (ViewerTestHooks.Enabled)
        {
            ViewerTestHooks.TryAutoLogin(viewModel);
        }

        return viewModel;
    }
}
