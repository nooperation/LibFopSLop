using System.ComponentModel;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Audio.Voice;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Client.Voice;

namespace LibFopSLop.Phone;

/// <summary>
/// Voice as a phone needs it over what the view model does: when to take part, the permission for the microphone, and what
/// Android must know to let a talk go on behind other apps. It lives as long as the view model; screens come and go.
/// </summary>
internal sealed class PhoneVoice
{
    // Between two sentences the sound must not change its way
    private static readonly TimeSpan s_routeKept = TimeSpan.FromSeconds(10);

    private readonly MainViewModel _viewModel;
    private readonly Action<string> _tell;
    private readonly Action<PhoneCard> _ask;
    private readonly NearbyVoicePresence _presence = new();
    private long _lastTalked;
    private bool _isHeldOpen;
    private string _shown = string.Empty;

    /// <param name="tell">Shows a line for a moment.</param>
    /// <param name="ask">Shows a card.</param>
    public PhoneVoice(MainViewModel viewModel, Action<string> tell, Action<PhoneCard> ask)
    {
        _viewModel = viewModel;
        _tell = tell;
        _ask = ask;
        viewModel.MayUseMicrophone = static () => MainActivity.MayUseMicrophone;
        viewModel.IsNearbyVoiceWanted = false;
        viewModel.PropertyChanged += OnChanged;
        viewModel.VoicePeopleChanged += (_, _) => Changed?.Invoke();
        viewModel.VoiceCallEnded += (_, text) => tell(text);
        VoiceRoute.Changed += Update;
    }

    /// <summary>Anything that is shown of voice may have changed.</summary>
    public event Action? Changed;

    /// <summary>The setting: without it there are no calls either.</summary>
    public bool IsOn => _viewModel.Settings.EnableVoiceChat;

    public bool IsInCall => _viewModel.InVoiceCall;

    /// <summary>The connection broke; voice comes back with it.</summary>
    public bool IsWaiting => IsOn && _viewModel.IsReconnecting && _presence.IsJoined;

    /// <summary>In the voice of those nearby, or on the way to it.</summary>
    public bool IsNearby => IsOn && _viewModel.IsConnected && IsInCall == false && _viewModel.IsNearbyVoiceWanted;

    /// <summary>The user chose to be in voice: it is shown on every page until they leave, and goes on behind other apps.</summary>
    public bool IsJoined => IsInCall || (IsNearby && _presence.IsJoined);

    /// <summary>The land allows voice and the server has answered.</summary>
    public bool IsConnected => _viewModel.VoiceConnected;

    public bool IsPageOpen { get; private set; }

    public bool IsMicrophoneOn => _viewModel.VoicePttState;

    /// <summary>Whether Android has to be told that the microphone may be used behind other apps.</summary>
    public bool NeedsMicrophoneBehind => (IsJoined || IsWaiting) && MainActivity.MayUseMicrophone;

    /// <summary>Those in voice here but for the user.</summary>
    public IEnumerable<VoiceParticipantState> Others => (_viewModel.Voice?.Participants ?? []).Where(static person => person.IsSelf == false);

    public VoiceConnectionState State => _viewModel.Voice?.State ?? VoiceConnectionState.Stopped;

    /// <summary>One line on how it stands.</summary>
    public string Text
    {
        get
        {
            if (VoiceRoute.IsInterrupted)
            {
                return "Paused by another call";
            }

            var talking = Others.Where(static person => person.IsSpeaking).Select(person => NameOf(person.AgentId)).ToArray();
            if (IsInCall)
            {
                return talking.Length > 0 ? TalkingText(talking) : _viewModel.VoiceCallText;
            }

            return State switch
            {
                VoiceConnectionState.Up when talking.Length > 0 => TalkingText(talking),
                VoiceConnectionState.Up => Others.Count() switch
                {
                    0 => "Nobody else in voice yet",
                    1 => "1 other in voice",
                    var count => $"{count} others in voice",
                },
                VoiceConnectionState.Unavailable => "This place has no voice",
                VoiceConnectionState.Retrying => "Voice broke off, trying again…",
                _ => "Joining voice…",
            };
        }
    }

    private static string TalkingText(string[] names) => names.Length switch
    {
        1 => $"{names[0]} is talking",
        2 => $"{names[0]} and {names[1]} are talking",
        _ => $"{names[0]} and {names.Length - 1} others are talking",
    };

    public string NameOf(Guid id) => _viewModel.VoiceNameOf(id);

    public void JoinNearby()
    {
        if (IsOn == false)
        {
            TellOff();
            return;
        }

        _presence.Join();
        Update();
    }

    /// <summary>Hangs up, or leaves the voice of those nearby.</summary>
    public void Leave()
    {
        if (IsInCall)
        {
            _viewModel.HangUpVoiceCall();
        }
        else
        {
            _presence.Leave();
            _viewModel.SetVoicePttState(false);
        }

        Update();
    }

    public async Task SetMicrophoneAsync(bool isOn)
    {
        _isHeldOpen = false;
        if (isOn && IsMicrophoneOn == false)
        {
            var wasInCall = IsInCall;
            if (wasInCall == false && State == VoiceConnectionState.Unavailable)
            {
                _tell("This place has no voice.");
                return;
            }

            if (await AllowMicrophoneAsync(isNeeded: true).ConfigureAwait(true) == false || IsInCall != wasInCall)
            {
                // Or others than those it was meant for would hear it: the call ended, or began, behind Android's question
                return;
            }

            if (wasInCall == false)
            {
                // Who talks is in it, also when the 3D world is closed after
                _presence.Join();
            }

            // Before the microphone opens: it is another one with a headset
            BeginTalking();
        }

        _viewModel.SetVoicePttState(isOn);
        Update();
    }

    /// <summary>Opens the microphone for as long as a finger holds the button.</summary>
    public async Task HoldMicrophoneAsync()
    {
        await SetMicrophoneAsync(true).ConfigureAwait(true);
        _isHeldOpen = IsMicrophoneOn;
    }

    /// <summary>The finger was lifted, or can not be seen lifting any more.</summary>
    public void LetGoOfMicrophone()
    {
        if (_isHeldOpen)
        {
            _ = SetMicrophoneAsync(false);
        }
    }

    /// <summary>Calls a resident, or joins the call of a group or conference.</summary>
    public async Task CallAsync(Func<Task<string>> call, string name)
    {
        if (IsOn == false)
        {
            TellOff();
            return;
        }

        if (_viewModel.CanStartVoiceCall == false)
        {
            _tell(IsInCall ? "You are in a call already." : "Voice is not ready yet.");
            return;
        }

        await AllowMicrophoneAsync(isNeeded: false).ConfigureAwait(true);
        BeginTalking();
        _ = await call().ConfigureAwait(true);
        if (IsInCall == false)
        {
            _tell($"The call to {name} did not come about.");
        }

        Update();
    }

    public Task CallAsync(Guid id, string name) => CallAsync(() => _viewModel.StartVoiceCallAsync(id, name), name);

    public async Task AnswerAsync()
    {
        if (_viewModel.HasIncomingVoiceCall == false)
        {
            return;
        }

        await AllowMicrophoneAsync(isNeeded: false).ConfigureAwait(true);
        BeginTalking();
        _ = await _viewModel.AcceptVoiceCallAsync().ConfigureAwait(true);
        if (IsInCall == false)
        {
            _tell("The call is over already.");
        }

        Update();
    }

    public void SetWorldOpen(bool isOpen)
    {
        _presence.SetWorldOpen(isOpen);
        Update();
    }

    public void SetInFront(bool isInFront)
    {
        _presence.SetInFront(isInFront, Environment.TickCount64);
        if (isInFront == false)
        {
            LetGoOfMicrophone();
        }

        Update();
        if (isInFront && NeedsMicrophoneBehind)
        {
            // Android may have refused it to the service while the app could not be seen
            SessionService.Refresh();
        }
    }

    private void BeginTalking()
    {
        _lastTalked = Environment.TickCount64;
        VoiceRoute.Start();
    }

    /// <summary>The page of the voice says and does what the bar does.</summary>
    public void SetPageOpen(bool isOpen)
    {
        IsPageOpen = isOpen;
        Changed?.Invoke();
    }

    /// <summary>Called every few seconds, for what only time changes, and whenever something else did.</summary>
    public void Update()
    {
        var now = Environment.TickCount64;
        if (_viewModel is { IsConnected: false, IsReconnecting: false, State: SessionState.Disconnected })
        {
            _presence.Forget();
        }

        _viewModel.IsNearbyVoiceWanted = _presence.IsWanted(_viewModel.Settings.JoinsVoiceInWorld, now);
        _viewModel.VoiceGoesOnBehind = IsJoined;
        _viewModel.VoiceMicMuted = VoiceRoute.IsInterrupted;
        if (IsNearby == false && IsInCall == false && IsMicrophoneOn)
        {
            _viewModel.SetVoicePttState(false);
        }

        // Open: before that an error is one of last time
        if (_viewModel.VoiceMicOpen && _viewModel.VoiceDevice is { IsCapturing: false, LastError: { Length: > 0 } problem })
        {
            // Nobody hears a word, so it must not look as if they did
            _viewModel.SetVoicePttState(false);
            _tell($"The microphone does not work: {problem}");
        }

        if (IsInCall || IsMicrophoneOn)
        {
            _lastTalked = now;
            VoiceRoute.Start();
            VoiceRoute.AskAgain();
        }
        else if (VoiceRoute.IsTalking && now - _lastTalked > s_routeKept.TotalMilliseconds)
        {
            VoiceRoute.Stop();
        }

        MainActivity.UseCallVolume(VoiceRoute.IsTalking);
        // The notification says how it stands, but not who talks
        var shown = $"{IsJoined}|{IsMicrophoneOn}|{_viewModel.VoiceCallText}|{NeedsMicrophoneBehind}";
        if (shown != _shown)
        {
            _shown = shown;
            SessionService.Refresh();
        }

        Changed?.Invoke();
    }

    /// <param name="isNeeded">False for a call, which can be listened to without.</param>
    private async Task<bool> AllowMicrophoneAsync(bool isNeeded)
    {
        if (MainActivity.MayUseMicrophone)
        {
            return true;
        }

        if (MainActivity.Current is not { } activity)
        {
            return false;
        }

        var answer = await activity.AskForMicrophoneAsync().ConfigureAwait(true);
        DiagnosticsHub.Record("phone-voice", "The microphone was asked for.", new { answer = answer.ToString() });
        if (answer == PermissionAnswer.Allowed)
        {
            return true;
        }

        if (answer == PermissionAnswer.RefusedForGood && isNeeded)
        {
            _ask(new PhoneCard(nameof(PhoneVoice), "The microphone is not allowed", "You can listen, but nobody hears you. Android will not ask again: you can allow it in the settings of this app, under Permissions.",
            [
                new CardChoice("Open the settings", static () => MainActivity.Current?.OpenAppSettings(), isMain: true),
                new CardChoice("Not now", static () => { }),
            ]));
        }
        else
        {
            _tell("Nobody hears you without the microphone. You can still listen.");
        }

        return false;
    }

    private void TellOff() => _tell("Voice is off in the settings.");

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.InVoiceCall):
            case nameof(MainViewModel.VoicePttState):
            case nameof(MainViewModel.VoiceConnected):
            case nameof(MainViewModel.VoiceStateText):
            case nameof(MainViewModel.VoiceEnabledSetting):
            case nameof(MainViewModel.IsConnected):
            case nameof(MainViewModel.IsReconnecting):
                // Later: these are told in the middle of a change
                Dispatcher.UIThread.Post(Update);
                break;
            case nameof(MainViewModel.VoiceMicLevel):
                Changed?.Invoke();
                break;
        }
    }
}
