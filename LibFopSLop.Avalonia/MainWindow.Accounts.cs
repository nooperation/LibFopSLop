using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia;

/// <summary>The saved accounts in the taskbar button's menu, and one window for each account that is signed in.</summary>
public partial class MainWindow
{
    private SignedInAccount? _signedInAccount;
    private IReadOnlyList<string> _taskbarMenuAccounts = [];

    internal IReadOnlyList<string> TaskbarMenuAccounts => _taskbarMenuAccounts;

    /// <summary>Whether another viewer that is started for this account comes here.</summary>
    internal bool IsAccountMarked => _signedInAccount is not null;

    private void StartAccounts(MainViewModel model)
    {
        if (OperatingSystem.IsWindows() == false)
        {
            return;
        }

        model.Login.PropertyChanged += OnSavedAccountsChanged;
        model.PreferencesApplied += (_, _) => RefreshTaskbarMenu();
        Closed += (_, _) => MarkAccount(null);
        RefreshTaskbarMenu();
    }

    private void OnSavedAccountsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LoginViewModel.HasSavedAccounts))
        {
            RefreshTaskbarMenu();
        }
    }

    internal void RefreshTaskbarMenu()
    {
        if (OperatingSystem.IsWindows() == false)
        {
            return;
        }

        if (_viewModel is not { } model || AccountShortcut.Program is not { } program)
        {
            return;
        }

        var accounts = model.Settings.ShowAccountsInTaskbarMenu ? TaskbarMenu.AccountsOf(model.Settings.SavedAccounts) : [];
        if (accounts.SequenceEqual(_taskbarMenuAccounts))
        {
            return;
        }

        _taskbarMenuAccounts = accounts;
        try
        {
            var hasTestSettings = ViewerTestHooks.Enabled && Environment.GetEnvironmentVariable("LIBFOPSLOP_VIEWER_TEST_SETTINGS") is { Length: > 0 };
            TaskbarMenu.Show(accounts, program, hasTestSettings ? TaskbarMenu.TestApplication : null);
            DiagnosticsHub.Record("taskbar", "Menu changed.", new { accounts = accounts.Count });
        }
        catch (IOException exception)
        {
            DiagnosticsHub.Record("taskbar", "Menu not changed.", new { error = exception.Message });
        }
    }

    /// <param name="account">The account that signed in, null when none is.</param>
    private void MarkAccount(string? account)
    {
        if (OperatingSystem.IsWindows() == false)
        {
            return;
        }

        _signedInAccount?.Dispose();
        _signedInAccount = null;
        if (string.IsNullOrWhiteSpace(account))
        {
            return;
        }

        try
        {
            _signedInAccount = new SignedInAccount(account, () => Dispatcher.UIThread.Post(() =>
            {
                DiagnosticsHub.Record("start-arguments", "Another viewer was started for this account.", null);
                BringToFront();
            }));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            DiagnosticsHub.Record("start-arguments", "The account could not be marked as signed in.", new { error = exception.Message });
        }
    }

    /// <summary>Shows the window as it was before it was minimised or moved to the notification area.</summary>
    internal void BringToFront()
    {
        if (IsInNotificationArea)
        {
            RestoreFromNotificationArea();
            return;
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = _stateBeforeTray;
        }

        Activate();
    }
}
