using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.Views;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia;

/// <summary>
/// The gate in front of every address that residents, objects and parcels supply. Fetching one tells its owner the
/// resident's internet address, so nothing connects before the saved rules or the resident agree (LS4, UF1-UF3).
/// </summary>
public partial class MainWindow
{
    private const string BrowserNote = "Opening the page tells the site your internet (IP) address and that you came.";

    // A script with an "always allow" page still may not open a stream of browser tabs.
    private static readonly TimeSpan RequestedPageSpacing = TimeSpan.FromSeconds(10);

    private UrlPermissionWindow? _urlPermissionWindow;
    private long? _lastRequestedPage;

    /// <summary>Diagnostics: answers the next address questions instead of showing them.</summary>
    internal UrlPermissionChoice? UrlAutoAnswer { get; set; }

    /// <summary>Diagnostics: records web pages instead of starting the browser.</summary>
    internal bool SuppressBrowser { get; set; }

    /// <summary>The open address question, for diagnostics.</summary>
    internal UrlPermissionWindow? UrlPermission => _urlPermissionWindow;

    /// <summary>Opens a web link the resident clicked. Returns "web", "blocked" or "unsupported".</summary>
    private async Task<string> OpenClickedPageAsync(string url, string reason, LinkSafetyReport? safety = null)
    {
        if (_viewModel is not { } viewModel || ParsePageAddress(url) is not { } address)
        {
            return "unsupported";
        }

        safety ??= LinkSafety.Check(address.AbsoluteUri);
        var verdict = viewModel.EvaluateUrl(address, UrlUse.WebLink);
        if (verdict == UrlVerdict.Block)
        {
            viewModel.NotifyUrlBlocked(address);
            return "blocked";
        }

        if (verdict == UrlVerdict.Ask && (viewModel.Settings.ConfirmWebLinks == true || safety.HasWarning == true))
        {
            var request = new UrlPermissionRequest(
                address,
                UrlUse.WebLink,
                safety,
                "Open this web page?",
                reason,
                BrowserNote,
                CanStopAsking: safety.HasWarning == false);
            if (await AskAboutAddressAsync(viewModel, request) == false)
            {
                return "blocked";
            }
        }

        await LaunchBrowserAsync(address);
        return "web";
    }

    /// <summary>Opens a page an object or the region asked for (llLoadURL and the region's web floater).</summary>
    private async Task OpenRequestedPageAsync(string url, string heading, string reason, string message)
    {
        if (_viewModel is not { } viewModel || ParsePageAddress(url) is not { } address)
        {
            return;
        }

        await Interruption.UntilFreeAsync();
        // Judged when it is shown, not when it arrived: an earlier answer in the queue may have settled it.
        var verdict = viewModel.EvaluateUrl(address, UrlUse.RequestedPage);
        if (verdict == UrlVerdict.Block)
        {
            DiagnosticsHub.Record("url-rule", "Requested page ignored by a block rule.", new { url });
            return;
        }

        var tooSoon = _lastRequestedPage is { } last && Environment.TickCount64 - last < RequestedPageSpacing.TotalMilliseconds;
        if (verdict == UrlVerdict.Ask || tooSoon == true)
        {
            var request = new UrlPermissionRequest(
                address,
                UrlUse.RequestedPage,
                LinkSafety.Check(address.AbsoluteUri),
                heading,
                reason,
                BrowserNote,
                message);
            if (await AskAboutAddressAsync(viewModel, request) == false)
            {
                return;
            }
        }

        _lastRequestedPage = Environment.TickCount64;
        await LaunchBrowserAsync(address);
    }

    private async Task<bool> AskAboutAddressAsync(MainViewModel viewModel, UrlPermissionRequest request)
    {
        UrlPermissionAnswer? answer;
        if (UrlAutoAnswer is { } choice)
        {
            answer = UrlPermissionAnswer.Of(request, choice);
        }
        else
        {
            var window = new UrlPermissionWindow(request);
            _urlPermissionWindow = window;
            try
            {
                answer = await window.ShowDialog<UrlPermissionAnswer?>(DialogOwner);
            }
            finally
            {
                if (ReferenceEquals(_urlPermissionWindow, window) == true)
                {
                    _urlPermissionWindow = null;
                }
            }
        }

        return UrlPermissionAnswer.Settle(viewModel, request, answer);
    }

    private Uri? ParsePageAddress(string url)
    {
        if (LinkSafety.ParseWebAddress(url) is { } address)
        {
            return address;
        }

        _viewModel?.Announcer.Announce("The requested web address is not a valid HTTP or HTTPS address.", AnnouncementPriority.Assertive);
        return null;
    }

    private async Task LaunchBrowserAsync(Uri address)
    {
        DiagnosticsHub.Record("web-page", SuppressBrowser ? "Web page not opened (diagnostics)." : "Web page opened.", new { url = address.AbsoluteUri });
        if (SuppressBrowser == true)
        {
            return;
        }

        var launcher = TopLevel.GetTopLevel(this)?.Launcher;
        if (launcher is null)
        {
            _viewModel?.Announcer.Announce("This platform cannot open a web browser from the viewer.", AnnouncementPriority.Assertive);
            return;
        }

        try
        {
            await launcher.LaunchUriAsync(address);
            _viewModel?.Announcer.Announce("Opened the web page in the default browser.", AnnouncementPriority.Polite);
        }
        catch (Exception exception)
        {
            _viewModel?.Announcer.Announce($"Could not open the web page: {exception.Message}", AnnouncementPriority.Assertive);
        }
    }

    private static string Plain(string text) => UrlPermissionRequest.Plain(text);

    private void OnPlayParcelMusicClick(object? sender, RoutedEventArgs e)
    {
        RunInBackground(() => _music?.PlayParcelAsync() ?? Task.CompletedTask);
    }

    private void OnStopParcelMusicClick(object? sender, RoutedEventArgs e)
    {
        _music?.Stop();
        _viewModel?.Announcer.Announce("Music stopped.", AnnouncementPriority.Polite);
    }
}
