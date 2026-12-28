using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia;

public partial class App : Application
{
    private static ViewerTheme _currentTheme = ViewerTheme.System;
    private static DispatcherTimer? _themeClock;
    private static DiagnosticsServer? s_diagnosticsServer;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            CrashReporter.MarkUiThread();
            // An exception that reaches the dispatcher (a frame callback, an event handler) is written to a crash
            // report; the viewer then carries on unless the reporter says the state is past saving.
            Dispatcher.UIThread.UnhandledException += static (_, e) =>
            {
                if (CrashReporter.HandleUiThreadException(e.Exception) == true)
                {
                    e.Handled = true;
                }
            };
            DataUse.Start(ViewerSettings.DataUsePath);
            DiagnosticsHub.ConfigureFromEnvironment();
            DiagnosticsTraceListener.Attach();
            UiThreadPriority.ApplyStartup();
            var settings = ViewerSettings.Load();
            WindowPlacementKeeper.Start(settings);
            if (ViewerTestHooks.Enabled == true)
            {
                // The live GUI smoke uses a separate neighbour-region limit without changing the saved preference.
                var neighborOverride = Environment.GetEnvironmentVariable("LIBFOPSLOP_VIEWER_TEST_NEIGHBOR_REGIONS");
                if (int.TryParse(neighborOverride, out var neighborLimit) == true)
                {
                    settings.NeighborRegionLimit = Math.Clamp(neighborLimit, 0, 8);
                }

                // Theme screenshots and colour checks can select a theme without changing the saved preference.
                var themeOverride = Environment.GetEnvironmentVariable("LIBFOPSLOP_VIEWER_TEST_THEME");
                if (string.IsNullOrWhiteSpace(themeOverride) == false
                    && Enum.TryParse<ViewerTheme>(themeOverride, ignoreCase: true, out var testTheme) == true)
                {
                    settings.Theme = testTheme;
                }
            }

            var announcer = new AnnouncementService(settings);
            var viewModel = new MainViewModel(settings, announcer);
            RegisterMemoryBudget(viewModel);
            var window = new MainWindow { DataContext = viewModel };
            CrashReporter.AddSection("Session", viewModel.DescribeSessionForCrashReport);
            CrashReporter.AddSection("Renderer", () => window.Viewport?.DescribeForCrashReport());
            CrashReporter.AddSection("Settings", viewModel.DescribeSettingsForCrashReport);
            CrashReporter.Reported += (kind, path) => Dispatcher.UIThread.Post(() => viewModel.NoteCrashReport(kind, path));
            if (CrashReporter.UnseenFatalReportPath is { } unseen)
            {
                viewModel.NoteCrashReport("previous", unseen);
                CrashReporter.MarkSeen();
            }

            viewModel.WatchSaving();
            if (ViewerSettings.UnreadableCopyPath is { } unreadable)
            {
                viewModel.NoteUnreadableSettings(unreadable);
            }

            if (PortableData.NotCopied > 0)
            {
                viewModel.NoteNotCopied(PortableData.NotCopied);
            }

            s_diagnosticsServer = DiagnosticsServer.StartFromEnvironment(
                viewModel,
                () => window.Viewport,
                tab => window.SelectCenterTab(tab));
            if (s_diagnosticsServer is not null)
            {
                s_diagnosticsServer.FocusWorldChat = window.FocusWorldChat;
                s_diagnosticsServer.WorldChatFocused = () => window.WorldChatFocused;
                s_diagnosticsServer.TopLevelAccessor = () => window;
            }
            var closing = new CancellationTokenSource();
            _ = Task.Run(() => OutsideLinks.ListenAsync(
                link => Dispatcher.UIThread.Post(() => _ = window.OpenOutsideLinkAsync(link)),
                closing.Token));
            if (OutsideLinks.StartupLink is { } startupLink)
            {
                window.Opened += (_, _) => _ = window.OpenOutsideLinkAsync(startupLink);
            }

            if (StartArguments.Current is { } start)
            {
                window.Opened += (_, _) => viewModel.Login.SignInTo(start.Account, start.Place);
            }

            desktop.Exit += (_, _) =>
            {
                closing.Cancel();
                DiagnosticsTraceListener.Detach();
                MemoryBudget.Shared.Dispose();
                DataUse.Current?.Dispose();
                _ = s_diagnosticsServer?.DisposeAsync();
                s_diagnosticsServer = null;
                DiagnosticsHub.Shutdown();
            };
            // The focused theme-color smoke uses an isolated settings file; remove it when the app exits.
            var testSettingsPath = Environment.GetEnvironmentVariable("LIBFOPSLOP_VIEWER_TEST_SETTINGS");
            if (ViewerTestHooks.Enabled == true && string.IsNullOrWhiteSpace(testSettingsPath) == false)
            {
                desktop.Exit += (_, _) =>
                {
                    try
                    {
                        File.Delete(testSettingsPath);
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                    }
                };
            }

            IdleClock.Install();
            Window.WindowOpenedEvent.AddClassHandler<Window>((openedWindow, _) =>
            {
                ApplyWindowTheme(openedWindow);
                ScreenPrivacy.ApplyToNew(openedWindow);
            });
            // Menus and hints are windows of their own to the system
            Control.LoadedEvent.AddClassHandler<global::Avalonia.Controls.Primitives.PopupRoot>((popup, _) => ScreenPrivacy.ApplyToNew(popup));
            ScreenPrivacy.SetMode(settings.ScreenPrivacy, desktop.Windows);
            viewModel.PreferencesApplied += (_, _) => ScreenPrivacy.SetMode(settings.ScreenPrivacy, desktop.Windows);
            // The ADM's key_pressed flag (llwebrtc.cpp:72-98): any key in any viewer window arms voice transient suppression.
            global::Avalonia.Input.InputElement.KeyDownEvent.AddClassHandler<Window>((_, _) => viewModel.NoteVoiceKeyPress(),
                global::Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
            ApplyTheme(settings, window);
            viewModel.PreferencesApplied += (_, _) => ApplyTheme(settings, window);
            _themeClock = new DispatcherTimer(TimeSpan.FromSeconds(10), DispatcherPriority.Background, (_, _) => FollowThemeClock(settings, window));
            _themeClock.Start();
            ActualThemeVariantChanged += (_, _) =>
            {
                if (_currentTheme == ViewerTheme.System)
                {
                    ApplyTheme(settings, window);
                }
            };
            desktop.MainWindow = window;
            if (ViewerTestHooks.Enabled == true)
            {
                TryAutoLogin(viewModel);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Registers the session-lifetime caches with the process memory budget (trimmed cheapest first under
    /// pressure; see <see cref="MemoryBudget"/>) and starts its 2 s sampler. The viewport's static cell
    /// cache registers itself.
    /// </summary>
    private static void RegisterMemoryBudget(MainViewModel viewModel)
    {
        var budget = MemoryBudget.Shared;
        foreach (var cache in viewModel.Textures.TrimmableCaches)
        {
            budget.Register(cache);
        }

        budget.Register(viewModel.MapTiles.TrimmableCache);
        budget.Register(viewModel.WorldTextureAssets);
        budget.Register(viewModel.WorldGeometryAssets);
        budget.Register(viewModel.RenderScene);
        budget.Register(DecoderBufferTrim.Instance);
        budget.Register(viewModel.SelfWearables);
        budget.Register(viewModel.Audio);
        budget.Start();
    }

    /// <summary>
    /// Automation hook for the live GUI smoke test and benchmarks (Debug builds, or any build started with the
    /// diagnostics server enabled; see <see cref="ViewerTestHooks"/>). The digest is already password-equivalent,
    /// is read from the process environment, is never displayed, and is only present in local test runs.
    /// </summary>
    /// <param name="suffix">"_2" for the second test account (diagnostics action signInAs).</param>
    internal static void TryAutoLogin(MainViewModel viewModel, string suffix = "", string? startAt = null)
    {
        var user = Environment.GetEnvironmentVariable("LIBFOPSLOP_VIEWER_TEST_USER" + suffix);
        var digestText = Environment.GetEnvironmentVariable("LIBFOPSLOP_VIEWER_TEST_DIGEST" + suffix);
        var start = startAt ?? Environment.GetEnvironmentVariable("LIBFOPSLOP_VIEWER_TEST_START");
        if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(digestText))
        {
            return;
        }

        byte[] digest;
        try
        {
            digest = Convert.FromBase64String(digestText);
        }
        catch (FormatException)
        {
            viewModel.Announcer.Announce("The test login digest is not valid base64.", AnnouncementPriority.Assertive);
            return;
        }

        if (digest.Length == 0)
        {
            return;
        }

        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var credential = LoginCredential.FromDigest(digest);
                await viewModel.ConnectWithCredentialAsync(
                    user,
                    credential,
                    string.IsNullOrWhiteSpace(start) ? "last" : start);
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(digest);
            }
        }, DispatcherPriority.Background);
    }

    /// <summary>Changes the theme when its time has come; signed in or not.</summary>
    internal static void FollowThemeClock(ViewerSettings settings, Window? window)
    {
        var theme = ViewerThemeManager.ThemeNow(settings);
        if (theme == _currentTheme)
        {
            return;
        }

        DiagnosticsHub.Record("theme", "The theme changes by the clock.", new { from = _currentTheme.ToString(), to = theme.ToString() });
        ApplyTheme(settings, window);
    }

    /// <summary>Applies the selected theme's palette to the whole application and the high-contrast class.</summary>
    public static void ApplyTheme(ViewerSettings settings, Window? window = null)
    {
        if (Current is null)
        {
            return;
        }

        ViewerThemeManager.Apply(settings);
        _currentTheme = ViewerThemeManager.ActiveTheme;
        InterfaceFonts.Apply(settings.InterfaceFont);
        foreach (var openWindow in Current.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
                     ? desktop.Windows
                     : (IEnumerable<Window>)Array.Empty<Window>())
        {
            SetHighContrast(openWindow, _currentTheme == ViewerTheme.HighContrast);
        }

        if (window is not null)
        {
            SetHighContrast(window, _currentTheme == ViewerTheme.HighContrast);
        }
    }

    private static void ApplyWindowTheme(Window window)
    {
        SetHighContrast(window, _currentTheme == ViewerTheme.HighContrast);
    }

    private static void SetHighContrast(Window window, bool enabled)
    {
        if (enabled)
        {
            if (!window.Classes.Contains("high-contrast"))
            {
                window.Classes.Add("high-contrast");
            }
        }
        else
        {
            window.Classes.Remove("high-contrast");
        }
    }
}
