using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>What turns a music stream into sound: Media Foundation on Windows, the media player of Android.</summary>
    public interface IMusicOutput : IDisposable
    {
        /// <summary>The music ended by itself; not raised by <see cref="Stop"/>. On the UI thread.</summary>
        event EventHandler? PlaybackStopped;

        /// <summary>The playing stream names another song, or stopped. On the UI thread.</summary>
        event Action? MusicTitleChanged;

        /// <summary>The connection that is playing, or null.</summary>
        GuardedMusicStream? MusicStream { get; }

        bool IsPlaying { get; }

        float Volume { get; set; }

        /// <summary>Plays an address the user or their rules agreed to. False when <see cref="Stop"/> or another stream came first.</summary>
        Task<bool> PlayStreamAsync(Uri address, StreamHopApproval approve);

        void Stop();
    }

    public enum MusicState
    {
        Stopped,
        Connecting,
        Playing,
        Paused,
        Reconnecting,
        Ended,
        Blocked,
        Failed,
    }

    /// <summary>
    /// The music of a parcel or of a station. Nothing connects before the saved rules or the user agree (LS4, UF2); a station that
    /// breaks off is tried again.
    /// </summary>
    public sealed class MusicPlayer : IDisposable
    {
        private const string Note = "Playing it connects you to this server, which tells its owner your internet (IP) address.";
        private const float FadeSeconds = 1.5f;
        private static readonly TimeSpan s_fadeStep = TimeSpan.FromMilliseconds(50);
        private static readonly TimeSpan s_steady = TimeSpan.FromMinutes(1);

        private readonly MainViewModel _viewModel;
        private readonly IMusicOutput _output;
        private readonly Func<UrlPermissionRequest, Task<bool>> _ask;
        private readonly DispatcherTimer _retry = new();
        private readonly DispatcherTimer _fade = new() { Interval = s_fadeStep };
        private int _retries;
        private long _startedAt;

        /// <param name="ask">Puts a question to the user and keeps the answer.</param>
        public MusicPlayer(MainViewModel viewModel, IMusicOutput output, Func<UrlPermissionRequest, Task<bool>> ask)
        {
            _viewModel = viewModel;
            _output = output;
            _ask = ask;
            output.MusicTitleChanged += OnTitleChanged;
            output.PlaybackStopped += OnEnded;
            viewModel.SleepTimerDue += OnSleepTimerDue;
            viewModel.ParcelMusicGainChanged += OnGainChanged;
            viewModel.UrlRulesChanged += OnRulesChanged;
            _fade.Tick += (_, _) => FadeOn();
            _retry.Tick += (_, _) =>
            {
                _retry.Stop();
                _ = RetryAsync();
            };
        }

        /// <summary>The state is another one.</summary>
        public event Action? Changed;

        public MusicState State { get; private set; }

        public bool IsFile { get; private set; }

        /// <summary>What played last, and the name of the station if it was one.</summary>
        public (string Url, string? Station)? Last { get; private set; }

        /// <summary>What was asked for last, whether it played or not.</summary>
        public string? TriedUrl { get; private set; }

        /// <summary>The name of the parcel or station that plays, or empty.</summary>
        public string SourceName { get; private set; } = string.Empty;

        /// <summary>How long to wait before the given attempt, counted from 0; null when it is time to give up.</summary>
        internal static TimeSpan? RetryDelay(int attempt)
        {
            return attempt switch
            {
                0 => TimeSpan.FromSeconds(2),
                1 => TimeSpan.FromSeconds(5),
                2 => TimeSpan.FromSeconds(15),
                3 => TimeSpan.FromSeconds(30),
                4 => TimeSpan.FromSeconds(60),
                _ => null,
            };
        }

        /// <summary>Plays the music of the parcel the user is on.</summary>
        public Task<MusicState> PlayParcelAsync() => PlayParcelAsync(_viewModel.CurrentParcel?.MusicUrl);

        public Task<MusicState> PlayParcelAsync(string? url) => PlayAsync(url, station: null);

        /// <summary>Plays one of the user's own stations. Only a rule that blocks it stops that: they entered the address themselves.</summary>
        public Task<MusicState> PlayStationAsync(MusicStation station) => PlayAsync(station.Url, station.Name);

        public void Stop()
        {
            Halt();
            Enter(MusicState.Stopped);
        }

        /// <summary>Goes silent and stays ready to go on. A stream that has not started yet has nothing to go on with.</summary>
        /// <returns>False when it was stopped for good.</returns>
        public bool Pause()
        {
            if (State == MusicState.Paused)
            {
                return true;
            }

            var hasPlayed = State is MusicState.Playing or MusicState.Reconnecting;
            Halt();
            Enter(hasPlayed ? MusicState.Paused : MusicState.Stopped);
            return hasPlayed;
        }

        /// <summary>Waits for the user again, after another station was tried in vain.</summary>
        public void WaitPaused() => Enter(MusicState.Paused);

        /// <summary>Goes on after <see cref="Pause"/>, without asking about the address again.</summary>
        public Task<MusicState> ResumeAsync() => State == MusicState.Paused && Last is { } last
            ? PlayAsync(last.Url, last.Station, agreed: true)
            : Task.FromResult(State);

        /// <summary>A stream cannot change its device, so it starts again on the one the user picked now.</summary>
        public void Move()
        {
            if (State == MusicState.Playing && Last is not null)
            {
                _retries = 0;
                RetryLater();
            }
        }

        /// <summary>Diagnostics: the station's connection ends, as when its server goes away.</summary>
        internal void BreakOff() => _output.MusicStream?.EndConnection();

        internal object Describe(object? keys = null)
        {
            return new
            {
                // The stream can end by itself when the server closes it.
                state = (State == MusicState.Playing && _output.IsPlaying == false ? MusicState.Ended : State).ToString().ToLowerInvariant(),
                playing = _output.IsPlaying,
                volume = _output.Volume,
                source = _output.MusicStream?.Source.AbsoluteUri,
                contentType = _output.MusicStream?.ContentType,
                title = _output.MusicStream?.Title,
                bytes = _output.MusicStream?.BytesRelayed ?? 0,
                parcelUrl = _viewModel.CurrentParcel?.MusicUrl,
                isFile = IsFile,
                retries = _retries,
                last = Last?.Url,
                station = Last?.Station,
                keys,
            };
        }

        public void Dispose()
        {
            _output.MusicTitleChanged -= OnTitleChanged;
            _output.PlaybackStopped -= OnEnded;
            _viewModel.SleepTimerDue -= OnSleepTimerDue;
            _viewModel.ParcelMusicGainChanged -= OnGainChanged;
            _viewModel.UrlRulesChanged -= OnRulesChanged;
            _fade.Stop();
            Halt();
            _output.Dispose();
        }

        private void Halt()
        {
            ForgetRetries();
            _output.Stop();
        }

        private void Enter(MusicState state)
        {
            State = state;
            _viewModel.IsMusicOn = state is MusicState.Connecting or MusicState.Playing or MusicState.Reconnecting;
            Changed?.Invoke();
        }

        /// <param name="agreed">The user agreed to this address before, and it played.</param>
        /// <param name="again">The music broke off and goes on: nothing is said about it.</param>
        private async Task<MusicState> PlayAsync(string? url, string? station, bool agreed = false, bool again = false)
        {
            if (again == false)
            {
                ForgetRetries();
                TriedUrl = url;
            }

            var announcer = _viewModel.Announcer;
            if (string.IsNullOrWhiteSpace(url))
            {
                announcer.Announce("There is no music here.", AnnouncementPriority.Polite);
                return MusicState.Failed;
            }

            // Only web streams: a file or network-share path would make Windows sign in to someone else's server.
            if (LinkSafety.ParseWebAddress(url.Trim()) is not { } address)
            {
                announcer.Announce("The music address of this place is not a web address, so it was not played.", AnnouncementPriority.Assertive);
                return MusicState.Failed;
            }

            var verdict = _viewModel.EvaluateUrl(address, UrlUse.Music);
            if (verdict == UrlVerdict.Block)
            {
                _viewModel.NotifyUrlBlocked(address);
                return MusicState.Blocked;
            }

            var name = station ?? UrlPermissionRequest.Plain(_viewModel.RlvLocationText(_viewModel.CurrentParcel?.Name ?? string.Empty));
            if (verdict == UrlVerdict.Ask && station is null && agreed == false && again == false)
            {
                var request = new UrlPermissionRequest(
                    address,
                    UrlUse.Music,
                    LinkSafety.Check(address.AbsoluteUri),
                    "Play the music of this place?",
                    name.Length == 0 ? "The place you are at supplies this address." : $"\"{name}\" supplies this address.",
                    Note);
                if (await _ask(request).ConfigureAwait(true) == false)
                {
                    return MusicState.Blocked;
                }
            }

            try
            {
                if (agreed == false && again == false)
                {
                    SourceName = name;
                }

                Enter(again ? MusicState.Reconnecting : MusicState.Connecting);
                _output.Volume = 0;
                var isPlaying = await _output.PlayStreamAsync(address, (from, to, isKnown) =>
                    ApproveHopAsync(from, to, isKnown || (station is not null && MusicStation.IsSameSite(address, to)))).ConfigureAwait(true);
                if (isPlaying == false)
                {
                    return MusicState.Stopped;
                }

                IsFile = _output.MusicStream?.IsFile == true;
                Last = (url, station);
                _startedAt = Environment.TickCount64;
                Enter(MusicState.Playing);
                Fade();
                DiagnosticsHub.Record("parcel-music", "Music started.", new { station, again, source = _output.MusicStream?.Source.AbsoluteUri, type = _output.MusicStream?.ContentType });
                if (again == false)
                {
                    announcer.Announce(station is null ? "Music started." : $"Playing {station}.", AnnouncementPriority.Polite);
                }

                return MusicState.Playing;
            }
            catch (MusicStreamBlockedException exception)
            {
                Enter(MusicState.Blocked);
                announcer.Announce(exception.Message, AnnouncementPriority.Assertive);
                return MusicState.Blocked;
            }
            catch (Exception exception)
            {
                Enter(MusicState.Failed);
                DiagnosticsHub.Record("parcel-music", "Parcel music failed.", new { error = exception.Message });
                if (again == false)
                {
                    announcer.Announce($"{station ?? "The music"} could not be played: {exception.Message}", AnnouncementPriority.Assertive);
                }

                return MusicState.Failed;
            }
        }

        // The music server answered with a redirect or a playlist. Runs on a pool thread.
        private async Task<bool> ApproveHopAsync(Uri from, Uri to, bool isKnown)
        {
            return await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var verdict = _viewModel.EvaluateUrl(to, UrlUse.Music);
                if (verdict != UrlVerdict.Ask || isKnown)
                {
                    return verdict != UrlVerdict.Block;
                }

                return await _ask(new UrlPermissionRequest(
                    to,
                    UrlUse.Music,
                    LinkSafety.Check(to.AbsoluteUri),
                    "Follow the music to another site?",
                    $"{LinkSafety.HostOf(from)} sends the player on to a different server.",
                    Note)).ConfigureAwait(true);
            });
        }

        private void ForgetRetries()
        {
            _retry.Stop();
            _retries = 0;
        }

        private void OnEnded(object? sender, EventArgs e)
        {
            if (State != MusicState.Playing)
            {
                return;
            }

            if (IsFile)
            {
                Enter(MusicState.Ended);
                return;
            }

            if (Environment.TickCount64 - _startedAt > s_steady.TotalMilliseconds)
            {
                _retries = 0;
            }

            RetryLater();
        }

        private void RetryLater()
        {
            if (RetryDelay(_retries) is not { } delay)
            {
                Enter(MusicState.Ended);
                _viewModel.Announcer.Announce("The music broke off and the station does not answer.", AnnouncementPriority.Polite);
                return;
            }

            _retries++;
            Enter(MusicState.Reconnecting);
            DiagnosticsHub.Record("parcel-music", "The music broke off.", new { attempt = _retries, seconds = delay.TotalSeconds });
            _retry.Interval = delay;
            _retry.Start();
        }

        private async Task RetryAsync()
        {
            if (State == MusicState.Reconnecting && Last is { } last
                && await PlayAsync(last.Url, last.Station, again: true).ConfigureAwait(true) == MusicState.Failed)
            {
                RetryLater();
            }
        }

        private void OnGainChanged(object? sender, float gain) => Fade();

        /// <summary>Brings the music to its volume within a second and a half, so that it neither bursts in nor breaks off.</summary>
        private void Fade()
        {
            if (_output.IsPlaying)
            {
                _fade.Start();
            }
        }

        private void FadeOn()
        {
            var step = (float)s_fadeStep.TotalSeconds / FadeSeconds;
            var wanted = _viewModel.ParcelMusicGain;
            var missing = wanted - _output.Volume;
            if (_output.IsPlaying == false || Math.Abs(missing) <= step)
            {
                _output.Volume = wanted;
                _fade.Stop();
                return;
            }

            _output.Volume += MathF.CopySign(step, missing);
        }

        private void OnTitleChanged()
        {
            // The station's own words: no control or direction characters, and not without end
            _viewModel.MusicTitle = UrlPermissionRequest.Plain(_output.MusicStream?.Title ?? string.Empty);
            if (_viewModel.MusicTitle.Length > 0)
            {
                _viewModel.Songs.Add(_viewModel.MusicTitle, TrueTime.Now);
                DiagnosticsHub.Record("parcel-music", "Song title.", new { title = _viewModel.MusicTitle });
            }
        }

        private void OnSleepTimerDue(object? sender, EventArgs e) => Stop();

        // A block added while its stream plays stops the stream.
        private void OnRulesChanged(object? sender, EventArgs e)
        {
            if (_output.MusicStream?.Source is { } source && _viewModel.EvaluateUrl(source, UrlUse.Music) == UrlVerdict.Block)
            {
                Stop();
            }
        }
    }
}
