using System.Numerics;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Audio.Voice;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Client.Voice;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Spatial voice (V7): one <see cref="VoiceSession"/> per logged-in client while EnableVoiceChat is on, pulled by the
    /// platform voice device. Updated from the 50 ms audio timer: the ear follows VoiceEarLocation
    /// (llvoicewebrtc.cpp:1187-1241) and the output gain is mute x master x AudioLevelVoice (llvieweraudio.cpp:488-497).
    /// Talking (V9) follows LLVoiceClient::updateMicMuteLogic (llvoiceclient.cpp:692-793): with PTTCurrentlyEnabled the mic
    /// is open only while the speak state is on (toggled or held per PushToTalkToggle); the voice connection must be up.
    /// With StopMicCaptureWhenMuted the capture device stops MUTE_FADE_DELAY_MS after muting and restarts on unmute.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private VoiceSession? _voice;
        private SecondLifeClient? _voiceClient;
        private IVoiceAudioDevice? _voiceDevice;
        private Task _voiceStopping = Task.CompletedTask;
        private readonly Dictionary<Guid, bool> _voiceSpeaking = [];
        private readonly Dictionary<Guid, string> _voiceNames = [];
        private long _voiceSeenVersion = -1;
        private VoiceConnectionState _voiceSeenState;
        private bool _voicePttState;
        private bool _voiceCaptureStarted;
        private long _voiceMutedAt;
        private VoiceTestFeed? _voiceTestFeed;
        private bool _voiceSeenMicOpen;

        private DispatcherTimer? _speakerVolumeTimer;
        private readonly HashSet<Guid> _voiceRadarMarked = [];
        private readonly HashSet<Guid> _voiceRadarSeen = [];
        private readonly Dictionary<Guid, WorldVoiceIndicator> _voiceIndicatorFrame = [];
        private readonly List<VoiceParticipantState> _voiceParticipantScratch = [];
        private int _voiceGesticulationLevel = -1;
        private long _voiceActivityRaisedAt;

        /// <summary>
        /// Whether people nearby are to be heard while voice is on; calls come and go without. The phone leaves nearby voice
        /// where nobody asked for it.
        /// </summary>
        public bool IsNearbyVoiceWanted { get; set; } = true;

        /// <summary>Voice is heard with the window behind others, whatever "mute when minimized" says: on a phone a call goes on.</summary>
        public bool VoiceGoesOnBehind { get; set; }

        /// <summary>Whether the system lets the app use the microphone; null where it is not asked.</summary>
        public Func<bool>? MayUseMicrophone { get; set; }

        /// <summary>Raised (at most once a second) while you speak: the away timer restarts, like gAwayTimer.reset().</summary>
        public event EventHandler? VoiceActivity;

        /// <summary>Somebody joined, left, began or stopped talking, or the connection changed.</summary>
        public event EventHandler? VoicePeopleChanged;

        /// <summary>The avatars in voice for the viewport's voice dots (one instance; its contents follow the session).</summary>
        public WorldVoiceIndicators VoiceIndicators { get; } = new();
        private string? _voiceOutputInUse;
        private string? _voiceInputInUse;
        private string _voiceStateText = "Voice off";
        private bool _voiceConnected;
        private double _voiceMicLevel;

        /// <summary>The user's speak state (LLVoiceClient::mUserPTTState).</summary>
        public bool VoicePttState => _voicePttState;

        /// <summary>EnableVoiceChat, for showing the status bar voice controls.</summary>
        public bool VoiceEnabledSetting => _settings.EnableVoiceChat;

        /// <summary>Status bar text for the voice connection.</summary>
        public string VoiceStateText
        {
            get => _voiceStateText;
            private set
            {
                if (SetProperty(ref _voiceStateText, value))
                {
                    OnPropertyChanged(nameof(VoiceStateShort));
                }
            }
        }

        /// <summary>For the toolbar: without what stands in brackets, which its tip says.</summary>
        public string VoiceStateShort => VoiceStateText.Split(" (")[0];

        /// <summary>True while the spatial channel is up (the Speak button is usable).</summary>
        public bool VoiceConnected
        {
            get => _voiceConnected;
            private set
            {
                if (SetProperty(ref _voiceConnected, value))
                {
                    OnPropertyChanged(nameof(CanStartVoiceCall));
                }
            }
        }

        /// <summary>Own mic level for the meter next to Speak (0 while the mic is closed).</summary>
        public double VoiceMicLevel
        {
            get => _voiceMicLevel;
            private set => SetProperty(ref _voiceMicLevel, value);
        }

        /// <summary>The Speak button's label.</summary>
        internal bool IsAnyoneSpeaking => _voiceSpeaking.ContainsValue(true);

        public string VoiceSpeakLabel => _voicePttState ? "Speaking" : "Speak";

        /// <summary>The Speak button's help text: what a click does under the current push-to-talk settings.</summary>
        public string VoiceSpeakHelp => !_settings.PttCurrentlyEnabled
            ? "Your microphone is open whenever voice is connected (push to talk is off in Preferences)."
            : _settings.PushToTalkToggle
                ? "Click to turn your microphone on, click again to turn it off. The middle mouse button does the same."
                : "Hold to talk: your microphone is on while the button is held.";

        /// <summary>Per-resident voice volume, official scale 0..1 (0.5 = normal).</summary>
        public double GetVoiceSpeakerVolume(Guid agentId) => _settings.VoiceSpeakerVolumes.TryGetValue(agentId, out var volume) ? volume : 0.5;

        /// <summary>setUserVolume: sends the gain to the server and keeps non-default values (LLSpeakerVolumeStorage).</summary>
        public void SetVoiceSpeakerVolume(Guid agentId, double volume)
        {
            volume = Math.Clamp(volume, 0, 1);
            if (Math.Abs(volume - 0.5) < 0.005)
            {
                _settings.VoiceSpeakerVolumes.Remove(agentId);
                volume = 0.5;
            }
            else
            {
                _settings.VoiceSpeakerVolumes[agentId] = volume;
            }

            _voice?.SetUserVolume(agentId, (float)volume);
            if (_speakerVolumeTimer is null)
            {
                _speakerVolumeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                _speakerVolumeTimer.Tick += (_, _) => KeepSpeakerVolumes();
            }

            // Once the slider rests: saving writes the whole file, and a finger moves it sixty times a second
            _speakerVolumeTimer.Stop();
            _speakerVolumeTimer.Start();
        }

        private void KeepSpeakerVolumes()
        {
            if (_speakerVolumeTimer is not { IsEnabled: true } timer)
            {
                return;
            }

            timer.Stop();
            _settings.Save();
            DiagnosticsHub.Record("voice", "Speaker volumes kept.", new { count = _settings.VoiceSpeakerVolumes.Count });
        }

        /// <summary>
        /// The name of somebody in voice. In a call they may be anywhere on the grid: until it has told the name it is
        /// <paramref name="fallback"/>, and <see cref="VoicePeopleChanged"/> tells when it has.
        /// </summary>
        public string VoiceNameOf(Guid agentId, string fallback = "Someone")
        {
            var isAsked = _voiceNames.TryGetValue(agentId, out var known);
            var name = DisplayNameFor(agentId, known ?? string.Empty);
            if (name.Length > 0)
            {
                return name;
            }

            if (isAsked == false && _session.Client is { } client)
            {
                _voiceNames[agentId] = string.Empty;
                _ = LearnVoiceNameAsync(client, agentId);
            }

            return fallback;
        }

        private async Task LearnVoiceNameAsync(SecondLifeClient client, Guid agentId)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_sessionLifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                _voiceNames[agentId] = (await client.Names.ResolveAgentNameAsync(agentId, timeout.Token).ConfigureAwait(true)).FullName;
                VoicePeopleChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception exception)
            {
                // Asked again when they are named the next time
                _voiceNames.Remove(agentId);
                DiagnosticsHub.Record("voice", "A name in voice was not learned.", new { agentId, exception.Message });
            }
        }

        /// <summary>LLAvatarActions::isVoiceMuted.</summary>
        public bool IsVoiceSpeakerMuted(Guid agentId)
        {
            try
            {
                return _session.Client?.Chat.IsVoiceMuted(agentId) == true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        /// <summary>LLAvatarActions::toggleMuteVoice through the mute list; the session picks the change up within 500 ms.</summary>
        public async Task<bool> ToggleVoiceSpeakerMuteAsync(Guid agentId, string name)
        {
            if (_session.Client is not { } client)
            {
                return false;
            }

            var muted = await client.Chat.ToggleVoiceMuteAsync(agentId, name).ConfigureAwait(true);
            DiagnosticsHub.Record("voice", muted ? "Speaker voice muted." : "Speaker voice unmuted.", new { agentId });
            return muted;
        }

        /// <summary>Mic mute override (LLVoiceClient::mMuteMic): when set, the mic stays closed whatever the speak state.</summary>
        public bool VoiceMicMuted { get; set; }

        /// <summary>True while the mic is open and frames go to the server.</summary>
        public bool VoiceMicOpen => _voice is { Microphone.Muted: false };

        /// <summary>The speak control went down or up (inputUserControlState): toggles on press, or talks while held.</summary>
        public void VoiceInputUserControlState(bool down)
        {
            if (_settings.PushToTalkToggle)
            {
                if (down)
                {
                    SetVoicePttState(!_voicePttState);
                }
            }
            else
            {
                SetVoicePttState(down);
            }
        }

        /// <summary>toggle_voice / the Speak button / the gamepad's Toggle speak.</summary>
        public void ToggleVoicePtt() => SetVoicePttState(!_voicePttState);

        /// <summary>A key went down in a viewer window: typing clicks within the next 150 ms count as transients.</summary>
        public void NoteVoiceKeyPress() => _voice?.Microphone.Processor.NoteKeyPress();

        /// <summary>setUserPTTState (voice_follow_key holds it while the button is down).</summary>
        public void SetVoicePttState(bool on)
        {
            if (_voicePttState == on || (on && _voiceTestFeed is null && MayUseMicrophone?.Invoke() == false))
            {
                return;
            }

            _voicePttState = on;
            OnPropertyChanged(nameof(VoicePttState));
            OnPropertyChanged(nameof(VoiceSpeakLabel));
            DiagnosticsHub.Record("voice", "Speak state changed.", new { ptt = on });
            if (_voice is { } voice)
            {
                // Not at the next tick, which in text only is a quarter of a second away: the first word would be cut
                UpdateVoiceMicrophone(voice, _settings);
            }
        }

        /// <summary>
        /// Diagnostics: talks a test signal through the real talk path (processing, Opus, RTP) instead of the capture device,
        /// for machines without a microphone. Turns the speak state on for <paramref name="seconds"/>, then off.
        /// </summary>
        public void StartVoiceTestTalk(double seconds, double frequency, double amplitude, string? wavPath)
        {
            _voiceTestFeed?.Stop();
            _voiceTestFeed = new VoiceTestFeed(seconds, frequency, amplitude, wavPath);
            if (_voiceCaptureStarted)
            {
                // Swap the running source for the feed.
                _voiceDevice?.StopCapture();
                _voiceCaptureStarted = false;
            }

            SetVoicePttState(true);
        }

        /// <summary>The current spatial voice session, or null while voice is off or logged out.</summary>
        public VoiceSession? Voice => _voice;

        /// <summary>The voice output device, created with the first session.</summary>
        public IVoiceAudioDevice? VoiceDevice => _voiceDevice;

        private void UpdateVoice(in Vector3 eye, in Vector3 at, in Vector3 up)
        {
            var client = _session.Client;
            // Not while signing out: DisconnectAsync has already left voice so its break could use the capabilities.
            var wanted = _settings.EnableVoiceChat && client is not null && State != SessionState.Disconnecting
                && Environment.GetEnvironmentVariable("LIBFOPSLOP_NO_VOICE") != "1";
            if (_voice is not null && (wanted == false || _voiceClient != client))
            {
                StopVoice();
            }

            if (wanted == false || client is null)
            {
                VoiceStateText = _settings.EnableVoiceChat ? "Voice off (not logged in)" : "Voice off";
                VoiceConnected = false;
                VoiceMicLevel = 0;
                return;
            }

            if (_voice is null)
            {
                if (_voiceStopping.IsCompleted == false)
                {
                    return; // let the previous session send its break first
                }

                _voiceDevice ??= Environment.GetEnvironmentVariable("LIBFOPSLOP_NO_AUDIO") == "1"
                    ? new NullVoiceAudioDevice()
                    : VoiceAudioDevices.CreateDefault();
                _voice = new VoiceSession(client);
                _voiceClient = client;
                foreach (var (agentId, volume) in _settings.VoiceSpeakerVolumes)
                {
                    // Remembered per-resident volumes go out when each one joins (llvoicewebrtc.cpp:3485-3489).
                    _voice.SetUserVolume(agentId, (float)volume);
                }

                _voice.Start();
                _voiceOutputInUse = _settings.VoiceOutputAudioDevice;
                _voiceDevice.StartPlayback(_voice.Playback, DeviceId(_voiceOutputInUse));
            }
            else if (_voiceDevice is { } device && _voiceOutputInUse != _settings.VoiceOutputAudioDevice)
            {
                // Preferences picked another output: reopen the render stream there.
                _voiceOutputInUse = _settings.VoiceOutputAudioDevice;
                device.StartPlayback(_voice.Playback, DeviceId(_voiceOutputInUse));
                DiagnosticsHub.Record("voice", "Voice output device changed.", new { device = _voiceOutputInUse });
            }

            _voice.IsNearbyWanted = IsNearbyVoiceWanted;
            RecordVoiceTransitions(_voice);
            UpdateVoiceCall(_voice);
            UpdateVoiceIndicators(_voice);
            var settings = _settings;
            UpdateVoiceMicrophone(_voice, settings);
            VoiceConnected = _voice.State == VoiceConnectionState.Up;
            VoiceStateText = VoiceCallText.Length > 0 ? VoiceCallText : _voice.State switch
            {
                VoiceConnectionState.Up => $"Voice connected ({_voice.ChannelKind.ToLowerInvariant()})",
                VoiceConnectionState.Provisioning or VoiceConnectionState.Connecting => "Connecting to voice…",
                VoiceConnectionState.Retrying => "Voice reconnecting…",
                VoiceConnectionState.Unavailable => "Voice is not available here",
                VoiceConnectionState.Idle => "Not in nearby voice",
                _ => "Voice off",
            };
            var micLevel = Math.Round(_voice.Microphone.Level, 2);
            if (Math.Abs(micLevel - VoiceMicLevel) >= 0.02 || (micLevel == 0 && VoiceMicLevel != 0))
            {
                VoiceMicLevel = micLevel;
            }
            var audioMuted = settings.MuteAudio || (settings.MuteWhenMinimized && VoiceGoesOnBehind == false && IsWindowActive == false);
            _voice.Playback.Volume = settings.MuteVoice || audioMuted
                ? 0f
                : (float)(Math.Clamp(settings.AudioLevelMaster, 0d, 1d) * Math.Clamp(settings.AudioLevelVoice, 0d, 1d));

            AvatarLocation? location;
            try
            {
                location = client.Avatar.Location;
            }
            catch (InvalidOperationException)
            {
                return;
            }

            if (location is null)
            {
                return;
            }

            // Scene coordinates are agent-region local; the region handle carries the region's global origin.
            var originX = (double)((location.RegionHandle >> 32) & 0xFFFF_FFFF);
            var originY = (double)(location.RegionHandle & 0xFFFF_FFFF);
            var left = Vector3.Cross(up, at);
            var cameraRotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(
                at.X, at.Y, at.Z, 0,
                left.X, left.Y, left.Z, 0,
                up.X, up.Y, up.Z, 0,
                0, 0, 0, 1)));
            // Without a view the camera stands where it was last
            _voice.Listener = IsTextOnly ? null : settings.VoiceEarLocation switch
            {
                1 => null, // earLocAvatar: the session uses the avatar head pose
                2 => new VoicePose(location.GlobalX, location.GlobalY, location.GlobalZ + 1, cameraRotation),
                _ => new VoicePose(originX + eye.X, originY + eye.Y, eye.Z, cameraRotation),
            };
        }

        /// <summary>Records state changes, joins, leaves and speaking flips as `voice` diagnostics events (only on a new session version).</summary>
        private void RecordVoiceTransitions(VoiceSession voice)
        {
            var version = voice.Version;
            if (version == _voiceSeenVersion)
            {
                return;
            }

            _voiceSeenVersion = version;
            if (voice.State != _voiceSeenState)
            {
                _voiceSeenState = voice.State;
                DiagnosticsHub.Record("voice", "Voice state changed.", new { state = voice.State.ToString(), channel = voice.ChannelKind, error = voice.LastError });
            }

            var participants = voice.Participants;
            foreach (var participant in participants)
            {
                if (_voiceSpeaking.TryGetValue(participant.AgentId, out var speaking) == false)
                {
                    DiagnosticsHub.Record("voice", "Voice participant joined.", new { agentId = participant.AgentId, self = participant.IsSelf });
                }
                else if (speaking != participant.IsSpeaking)
                {
                    DiagnosticsHub.Record("voice", participant.IsSpeaking ? "Voice participant speaking." : "Voice participant quiet.", new { agentId = participant.AgentId, level = participant.Level });
                }

                _voiceSpeaking[participant.AgentId] = participant.IsSpeaking;
            }

            UpdateNearbyVoiceStates(voice, participants);
            VoicePeopleChanged?.Invoke(this, EventArgs.Empty);

            if (_voiceSpeaking.Count > participants.Count)
            {
                foreach (var agentId in _voiceSpeaking.Keys.ToArray())
                {
                    if (participants.Any(participant => participant.AgentId == agentId) == false)
                    {
                        _voiceSpeaking.Remove(agentId);
                        DiagnosticsHub.Record("voice", "Voice participant left.", new { agentId });
                    }
                }
            }
        }

        /// <summary>updateMicMuteLogic plus the capture lifecycle (llwebrtc.cpp:1206-1265).</summary>
        private void UpdateVoiceMicrophone(VoiceSession voice, ViewerSettings settings)
        {
            var microphone = voice.Microphone;
            microphone.Gain = (float)Math.Clamp(settings.AudioLevelMic, 0d, 2d);
            // Not twice: what the device does itself is left out here, as WebRTC does on phones
            microphone.Processor.NoiseSuppressionLevel = _voiceDevice is { SuppressesNoise: true } ? 0 : settings.VoiceNoiseSuppressionLevel;
            microphone.Processor.AutomaticGainControl = settings.VoiceAutomaticGainControl;
            microphone.Processor.EchoCanceller.Enabled = settings.VoiceEchoCancellation && _voiceDevice is not { CancelsEcho: true };
            if (_voiceTestFeed is { Completed: true })
            {
                _voiceTestFeed = null;
                SetVoicePttState(false);
            }

            var muted = (settings.PttCurrentlyEnabled && _voicePttState == false) || VoiceMicMuted || voice.State != VoiceConnectionState.Up;
            var now = Environment.TickCount64;
            if (microphone.Muted != muted)
            {
                microphone.Muted = muted;
                if (muted)
                {
                    _voiceMutedAt = now;
                }
            }

            if (_voiceSeenMicOpen != !muted)
            {
                _voiceSeenMicOpen = !muted;
                DiagnosticsHub.Record("voice", muted ? "Microphone closed." : "Microphone open.", new { packetsSent = voice.MicrophonePacketsSent });
            }

            var wantCapture = muted == false
                || (voice.State == VoiceConnectionState.Up && settings.StopMicCaptureWhenMuted == false)
                || (_voiceCaptureStarted && now - _voiceMutedAt < VoiceMicrophone.MuteFadeDelayMs);
            if (wantCapture && _voiceCaptureStarted == false)
            {
                microphone.Reset();
                if (_voiceTestFeed is { } feed)
                {
                    feed.Start(microphone.Push);
                }
                else if (_voiceDevice is { } device)
                {
                    _voiceInputInUse = settings.VoiceInputAudioDevice;
                    device.StartCapture(microphone.Push, DeviceId(_voiceInputInUse));
                }

                _voiceCaptureStarted = true;
            }
            else if (wantCapture && _voiceTestFeed is null && _voiceDevice is { } device && _voiceInputInUse != settings.VoiceInputAudioDevice)
            {
                _voiceInputInUse = settings.VoiceInputAudioDevice;
                device.StartCapture(microphone.Push, DeviceId(_voiceInputInUse));
                DiagnosticsHub.Record("voice", "Voice input device changed.", new { device = _voiceInputInUse });
            }
            else if (wantCapture == false && _voiceCaptureStarted)
            {
                StopVoiceCapture();
            }
        }

        private static string? DeviceId(string? setting) => string.IsNullOrEmpty(setting) || setting == "Default" ? null : setting;

        /// <summary>Voice capture or render endpoints for Preferences (empty where the platform has no device backend).</summary>
        public IReadOnlyList<VoiceAudioEndpoint> ListVoiceEndpoints(bool input)
        {
            if (_voiceDevice is { } device)
            {
                return input ? device.ListInputs() : device.ListOutputs();
            }

            using var probe = VoiceAudioDevices.CreateDefault();
            return input ? probe.ListInputs() : probe.ListOutputs();
        }

        /// <summary>The `/status` voice block and the `voice` action's `ui` record: what the status bar, Nearby and dots show.</summary>
        public object VoiceStatusDiagnostics()
        {
            return new
            {
                enabled = _settings.EnableVoiceChat,
                state = _voice?.State.ToString() ?? "Off",
                channel = _voice?.ChannelKind,
                statusText = VoiceStateText,
                connected = VoiceConnected,
                speakLabel = VoiceSpeakLabel,
                ptt = VoicePttState,
                micOpen = _voiceSeenMicOpen,
                micLevel = VoiceMicLevel,
                visualizer = _settings.VoiceVisualizerEnabled,
                participants = _voice?.Participants.Count ?? 0,
                connections = _voice?.Connections.Count(connection => connection.Up) ?? 0,
                primaryFlips = _voice?.PrimaryFlips ?? 0,
                call = VoiceCallDiagnostics(),
                indicators = VoiceIndicators.Count,
                inputDevice = _settings.VoiceInputAudioDevice,
                outputDevice = _settings.VoiceOutputAudioDevice,
                savedSpeakerVolumes = _settings.VoiceSpeakerVolumes.Count,
                lipSync = _settings.LipSyncEnabled,
                lipSyncBuilds = Interlocked.Read(ref _lipSyncBuilds),
                lipSyncPeak = Volatile.Read(ref _lipSyncPeakMilli) / 1000.0,
                gesticulationLevel = _voiceGesticulationLevel,
                nearby = _avatarMap.Values.Where(row => row.InVoice).Select(row => new
                {
                    row.AgentId,
                    name = row.FormattedName,
                    row.IsSpeaking,
                    row.IsVoiceMuted,
                    tip = row.VoiceIndicatorTip,
                }).ToArray(),
            };
        }

        /// <summary>Preferences were applied: refresh the voice bindings that read settings directly.</summary>
        private void NotifyVoicePreferences()
        {
            OnPropertyChanged(nameof(VoiceEnabledSetting));
            OnPropertyChanged(nameof(VoiceSpeakHelp));
            OnPropertyChanged(nameof(VoiceVisualizerEnabled));
            _lipSyncEnabled = _settings.LipSyncEnabled;
        }

        /// <summary>VoiceVisualizerEnabled, read by the viewport for the voice dot.</summary>
        public bool VoiceVisualizerEnabled => _settings.VoiceVisualizerEnabled;

        private void StopVoiceCapture()
        {
            _voiceTestFeed?.Stop();
            _voiceDevice?.StopCapture();
            _voiceCaptureStarted = false;
        }

        /// <summary>
        /// Feeds the voice dots: every participant, speaking only when not muted by us (idleUpdateVoiceVisualizer's
        /// <c>!isInMuteList() || isSelf()</c>, llvoavatar.cpp:3135).
        /// </summary>
        private void UpdateVoiceIndicators(VoiceSession voice)
        {
            var frame = _voiceIndicatorFrame;
            frame.Clear();
            if (voice.State == VoiceConnectionState.Up)
            {
                voice.CopyParticipants(_voiceParticipantScratch);
                foreach (var participant in _voiceParticipantScratch)
                {
                    var speaking = participant.IsSpeaking && (participant.IsSelf || voice.IsUserMuted(participant.AgentId) == false);
                    frame[participant.AgentId] = new WorldVoiceIndicator(speaking, (float)participant.Level);
                    if (participant.IsSelf)
                    {
                        UpdateSelfVoiceActivity(speaking, (float)participant.Level);
                        NoteOwnVoiceModeration(participant.IsModeratorMuted);
                    }
                }
            }

            VoiceIndicators.Replace(frame);
        }

        /// <summary>
        /// While you speak (llvoavatar.cpp:3099-3140): the /voicelevel1-3 gesture fires when the gesticulation level changes
        /// (only if such an active gesture exists), and speaking clears AFK and restarts the away timer.
        /// </summary>
        private void UpdateSelfVoiceActivity(bool speaking, float level)
        {
            var gesticulation = speaking ? WorldLipSync.GesticulationLevel(level) : -1;
            if (gesticulation != _voiceGesticulationLevel)
            {
                _voiceGesticulationLevel = gesticulation;
                if (gesticulation >= 0 && _session.Client is { } client && client.Gestures.IsLoaded)
                {
                    var trigger = "/voicelevel" + (gesticulation + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    var match = client.Gestures.MatchTrigger(trigger);
                    if (match.Found && match.Gesture is { } gesture)
                    {
                        DiagnosticsHub.Record("voice", "Voice level gesture fired.", new { trigger, gesture.Name });
                        _ = PlayGestureAsync(client, gesture, fromKeyPress: false);
                    }
                }
            }

            if (speaking == false)
            {
                return;
            }

            IdleClock.Touch();
            if (IsAway)
            {
                _ = SetAwayAsync(false);
            }

            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (System.Diagnostics.Stopwatch.GetElapsedTime(_voiceActivityRaisedAt, now).TotalSeconds >= 1)
            {
                _voiceActivityRaisedAt = now;
                VoiceActivity?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>Pushes join/speaking/level/mute into the Nearby rows; rows that left voice are cleared.</summary>
        private void UpdateNearbyVoiceStates(VoiceSession voice, IReadOnlyList<VoiceParticipantState> participants)
        {
            var seen = _voiceRadarSeen;
            seen.Clear();
            foreach (var participant in participants)
            {
                if (participant.IsSelf || _avatarMap.TryGetValue(participant.AgentId, out var row) == false)
                {
                    continue;
                }

                seen.Add(participant.AgentId);
                row.SetVoiceState(true, participant.IsSpeaking, participant.Level, voice.IsUserMuted(participant.AgentId));
            }

            foreach (var agentId in _voiceRadarMarked)
            {
                if (seen.Contains(agentId) == false && _avatarMap.TryGetValue(agentId, out var row))
                {
                    row.SetVoiceState(false, false, 0, false);
                }
            }

            _voiceRadarMarked.Clear();
            _voiceRadarMarked.UnionWith(seen);
            seen.Clear();
        }

        private void StopVoice()
        {
            var voice = _voice;
            _voice = null;
            _voiceClient = null;
            KeepSpeakerVolumes();
            StopVoiceCapture();
            _voiceSeenMicOpen = false;
            foreach (var agentId in _voiceRadarMarked)
            {
                if (_avatarMap.TryGetValue(agentId, out var row))
                {
                    row.SetVoiceState(false, false, 0, false);
                }
            }

            _voiceRadarMarked.Clear();
            VoiceIndicators.Clear();
            _voiceCallPeer = string.Empty;
            _voiceCallPeerId = Guid.Empty;
            _voiceCallSession = Guid.Empty;
            _voiceCallSeenState = VoiceCallState.None;
            VoiceCallText = string.Empty;
            SetIncomingCall(null);
            NotifyVoiceCall();
            _voiceDevice?.StopPlayback();
            _voiceSpeaking.Clear();
            _voiceSeenVersion = -1;
            _voiceSeenState = VoiceConnectionState.Stopped;
            if (voice is not null)
            {
                _voiceStopping = voice.StopAsync();
            }
        }

        private async Task DisposeVoiceAsync()
        {
            var voice = _voice;
            StopVoice();
            try
            {
                await _voiceStopping.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }

            if (voice is not null)
            {
                DiagnosticsHub.Record("voice", "Voice left.", new { breaksSent = voice.BreaksSent, lastBreakStatus = voice.LastBreakStatus });
            }

            _voiceDevice?.Dispose();
            _voiceDevice = null;
        }
    }
}
