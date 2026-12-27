using System.Globalization;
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
    private const string MusicNote = "Playing it connects your computer to this server, which tells its owner your internet (IP) address.";

    // A script with an "always allow" page still may not open a stream of browser tabs.
    private static readonly TimeSpan RequestedPageSpacing = TimeSpan.FromSeconds(10);

    private UrlPermissionWindow? _urlPermissionWindow;
    private long? _lastRequestedPage;
    private string _musicState = "stopped";
    private bool _musicIsFile;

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

    /// <summary>What the player does: <c>stopped</c>, <c>connecting</c>, <c>playing</c>, <c>paused</c>, <c>reconnecting</c>, <c>ended</c>, <c>blocked</c> or <c>failed</c>.</summary>
    private void SetMusicState(string state)
    {
        _musicState = state;
        if (_viewModel is { } viewModel)
        {
            viewModel.IsMusicOn = state is "connecting" or "playing" or "reconnecting";
        }

        UpdateMediaKeys();
        RefreshTaskbarButton();
    }

    /// <summary>Plays a parcel's music after the saved rules or the resident agree.</summary>
    internal Task<string> PlayParcelMusicAsync(string? url) => PlayMusicAsync(url, station: null);

    /// <summary>Plays one of the user's own stations. Only a rule that blocks it stops that: they entered the address themselves.</summary>
    internal Task<string> PlayStationAsync(MusicStation station) => PlayMusicAsync(station.Url, station.Name);

    /// <param name="agreed">The resident agreed to this address before, and it played.</param>
    /// <param name="again">The music broke off and goes on: nothing is said about it.</param>
    private async Task<string> PlayMusicAsync(string? url, string? station, bool agreed = false, bool again = false)
    {
        if (again == false)
        {
            ForgetMusicRetries();
            _triedMusicUrl = url;
        }

        var source = station ?? "Parcel music";
        if (_viewModel is not { } viewModel)
        {
            return "no session";
        }

        if (string.IsNullOrWhiteSpace(url) == true)
        {
            viewModel.Announcer.Announce("This parcel has no music stream.", AnnouncementPriority.Polite);
            return "none";
        }

        // Only web streams: a file or network-share path would make Windows sign in to someone else's server.
        if (LinkSafety.ParseWebAddress(url.Trim()) is not { } address)
        {
            viewModel.Announcer.Announce("This parcel's music address is not a web address, so it was not played.", AnnouncementPriority.Assertive);
            return "unsupported";
        }

        var verdict = viewModel.EvaluateUrl(address, UrlUse.Music);
        if (verdict == UrlVerdict.Block)
        {
            viewModel.NotifyUrlBlocked(address);
            return "blocked";
        }

        if (verdict == UrlVerdict.Ask && station is null && agreed == false && again == false)
        {
            var parcel = viewModel.CurrentParcel?.Name;
            var request = new UrlPermissionRequest(
                address,
                UrlUse.Music,
                LinkSafety.Check(address.AbsoluteUri),
                "Play this parcel's music?",
                string.IsNullOrWhiteSpace(parcel) == true ? "The parcel you are on supplies this address." : $"The parcel \"{Plain(parcel)}\" supplies this address.",
                MusicNote);
            if (await AskAboutAddressAsync(viewModel, request) == false)
            {
                return "blocked";
            }
        }

        try
        {
            SetMusicState(again ? "reconnecting" : "connecting");
            _parcelMusic.Volume = 0;
            if (await _parcelMusic.PlayStreamAsync(address, (from, to, knownHost) => ApproveMusicHopAsync(from, to, knownHost || (station is not null && MusicStation.IsSameSite(address, to)))) == false)
            {
                return "stopped";
            }

            _musicIsFile = _parcelMusic.MusicStream?.IsFile == true;
            NoteMusicStarted(url, station);
            SetMusicState("playing");
            FadeParcelMusic();
            DiagnosticsHub.Record("parcel-music", "Music started.", new { station, again, source = _parcelMusic.MusicStream?.Source.AbsoluteUri, type = _parcelMusic.MusicStream?.ContentType });
            if (again)
            {
                return "playing";
            }

            viewModel.Announcer.Announce(station is null ? "Parcel music started." : $"Playing {station}.", AnnouncementPriority.Polite);
            return "playing";
        }
        catch (MusicStreamBlockedException exception)
        {
            SetMusicState("blocked");
            viewModel.Announcer.Announce(exception.Message, AnnouncementPriority.Assertive);
            return "blocked";
        }
        catch (Exception exception)
        {
            SetMusicState("failed");
            DiagnosticsHub.Record("parcel-music", "Parcel music failed.", new { error = exception.Message });
            if (again == false)
            {
                viewModel.Announcer.Announce($"{source} could not be played: {exception.Message}", AnnouncementPriority.Assertive);
            }

            return "failed";
        }
    }

    /// <summary>Brings the music to its volume within a second and a half, so that it neither bursts in nor breaks off.</summary>
    private void FadeParcelMusic()
    {
        if (_parcelMusic.IsPlaying == false)
        {
            return;
        }

        if (_musicFade is null)
        {
            _musicFade = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            _musicFade.Tick += (_, _) =>
            {
                const float Step = 0.05f / 1.5f;
                var wanted = _viewModel?.ParcelMusicGain ?? 0;
                var missing = wanted - _parcelMusic.Volume;
                if (_parcelMusic.IsPlaying == false || Math.Abs(missing) <= Step)
                {
                    _parcelMusic.Volume = wanted;
                    _musicFade.Stop();
                    return;
                }

                _parcelMusic.Volume += MathF.CopySign(Step, missing);
            };
        }

        _musicFade.Start();
    }

    private DispatcherTimer? _musicFade;

    private void OnMusicTitleChanged()
    {
        if (_viewModel is not { } viewModel)
        {
            return;
        }

        // The station's own words: no control or direction characters, and not without end
        viewModel.MusicTitle = Plain(_parcelMusic.MusicStream?.Title ?? string.Empty);
        if (viewModel.MusicTitle.Length > 0)
        {
            viewModel.Songs.Add(viewModel.MusicTitle, TrueTime.Now);
            DiagnosticsHub.Record("parcel-music", "Song title.", new { title = viewModel.MusicTitle });
        }
    }

    internal void StopParcelMusic()
    {
        ForgetMusicRetries();
        _parcelMusic.Stop();
        SetMusicState("stopped");
    }

    /// <summary>Diagnostics: the station's connection ends, as when its server goes away.</summary>
    internal void BreakOffMusic() => _parcelMusic.MusicStream?.EndConnection();

    internal object DescribeParcelMusic()
    {
        return new
        {
            // The stream can end by itself when the server closes it.
            state = _musicState == "playing" && _parcelMusic.IsPlaying == false ? "ended" : _musicState,
            playing = _parcelMusic.IsPlaying,
            volume = _parcelMusic.Volume,
            source = _parcelMusic.MusicStream?.Source.AbsoluteUri,
            contentType = _parcelMusic.MusicStream?.ContentType,
            title = _parcelMusic.MusicStream?.Title,
            bytes = _parcelMusic.MusicStream?.BytesRelayed ?? 0,
            parcelUrl = _viewModel?.CurrentParcel?.MusicUrl,
            isFile = _musicIsFile,
            retries = _musicRetries,
            last = _lastMusic?.Url,
            station = _lastMusic?.Station,
            keys = _mediaKeys?.Held.Select(static key => key.ToString()).ToArray() ?? [],
        };
    }

    // The music server answered with a redirect or a playlist. Runs on a pool thread.
    private async Task<bool> ApproveMusicHopAsync(Uri from, Uri to, bool knownHost)
    {
        return await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (_viewModel is not { } viewModel)
            {
                return false;
            }

            var verdict = viewModel.EvaluateUrl(to, UrlUse.Music);
            if (verdict != UrlVerdict.Ask || knownHost == true)
            {
                return verdict != UrlVerdict.Block;
            }

            return await AskAboutAddressAsync(viewModel, new UrlPermissionRequest(
                to,
                UrlUse.Music,
                LinkSafety.Check(to.AbsoluteUri),
                "Follow the music to another site?",
                $"{LinkSafety.HostOf(from)} sends the player on to a different server.",
                MusicNote));
        });
    }

    private async Task<bool> AskAboutAddressAsync(MainViewModel viewModel, UrlPermissionRequest request)
    {
        UrlPermissionAnswer? answer;
        if (UrlAutoAnswer is { } choice)
        {
            answer = UrlPermissionWindow.CreateAnswer(request, choice, stopAsking: false);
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

        if (answer?.Rule is { } rule)
        {
            viewModel.AddUrlRule(rule);
        }

        if (answer?.StopAsking == true)
        {
            viewModel.Settings.ConfirmWebLinks = false;
            viewModel.Settings.Save();
        }

        var allowed = answer?.Allowed == true;
        DiagnosticsHub.Record("url-rule", "Address question answered.", new
        {
            url = request.Address.AbsoluteUri,
            use = request.Use.ToString(),
            allowed,
            remembered = answer?.Rule?.Scope.ToString(),
        });
        return allowed;
    }

    // A block added while its stream plays stops the stream.
    private void OnUrlRulesChanged(object? sender, EventArgs e)
    {
        if (_viewModel is { } viewModel && _parcelMusic.MusicStream?.Source is { } source
            && viewModel.EvaluateUrl(source, UrlUse.Music) == UrlVerdict.Block)
        {
            StopParcelMusic();
        }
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

    // A name for a question's own text: no invisible or direction-changing characters, on one line, not too long.
    private static string Plain(string text)
    {
        var plain = new string(text
            .Where(character => char.GetUnicodeCategory(character) is not (UnicodeCategory.Format or UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
            .ToArray()).Trim();
        return plain.Length > 160 ? plain[..160] + "..." : plain;
    }

    private void OnPlayParcelMusicClick(object? sender, RoutedEventArgs e)
    {
        RunInBackground(() => PlayParcelMusicAsync(_viewModel?.CurrentParcel?.MusicUrl));
    }

    private void OnStopParcelMusicClick(object? sender, RoutedEventArgs e)
    {
        StopParcelMusic();
        _viewModel?.Announcer.Announce("Music stopped.", AnnouncementPriority.Polite);
    }
}
