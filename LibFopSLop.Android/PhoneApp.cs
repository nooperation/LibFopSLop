using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent2;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using Application = Avalonia.Application;

namespace LibFopSLop.Phone;

/// <summary>The app on Avalonia's side: one view model for the life of the process, and a screen over it whenever Android wants one.</summary>
public sealed class PhoneApp : Application
{
    private static MainViewModel? s_viewModel;
    private static WorldView? s_world;
    private static DiagnosticsServer? s_diagnostics;

    public override void Initialize()
    {
        Styles.Add(new Fluent2Theme());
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
            viewModel.IsWorldViewVisible = isInFront;
            viewModel.SetWindowActive(isInFront);
        }
    }

    private static Control CreateScreen()
    {
        var viewModel = s_viewModel ??= Start();
        s_world = new WorldView { DataContext = viewModel };
        return new PhoneScreen(s_world);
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
        DataUse.Start(ViewerSettings.DataUsePath);
        DiagnosticsHub.ConfigureFromEnvironment();
        DiagnosticsTraceListener.Attach();
        var isFirstStart = File.Exists(ViewerSettings.SettingsPath) == false;
        var settings = ViewerSettings.Load();
        if (isFirstStart)
        {
            // The lightest way of drawing until it is known what a phone can bear
            settings.WorldLiteMode = true;
            settings.WorldUltraLite = true;
        }

        var viewModel = new MainViewModel(settings, new AnnouncementService(settings));
        ViewerCaches.Register(viewModel);
        CrashReporter.AddSection("Session", viewModel.DescribeSessionForCrashReport);
        CrashReporter.AddSection("Renderer", static () => s_world?.DescribeForCrashReport());
        CrashReporter.AddSection("Settings", viewModel.DescribeSettingsForCrashReport);
        viewModel.WatchSaving();
        s_diagnostics = DiagnosticsServer.StartFromEnvironment(viewModel, static () => s_world, static _ => { });
        if (s_diagnostics is not null)
        {
            s_diagnostics.TopLevelAccessor = static () => TopLevel.GetTopLevel(s_world);
        }

        return viewModel;
    }
}
