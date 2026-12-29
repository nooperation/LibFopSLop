using System.Numerics;
using LibFopSLop.Avalonia.Audio;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One line of the nearby sounds window.</summary>
    public sealed class NearbySoundRow(SoundJournal.Entry entry) : ObservableObject
    {
        private string _name = string.Empty;
        private string _detail = string.Empty;
        private bool _isPlaying;
        private bool _isSilenced;

        public SoundJournal.Entry Entry { get; } = entry;

        public string Name
        {
            get => _name;
            set
            {
                if (SetProperty(ref _name, value))
                {
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public string Detail
        {
            get => _detail;
            set
            {
                if (SetProperty(ref _detail, value))
                {
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public bool IsPlaying
        {
            get => _isPlaying;
            set => SetProperty(ref _isPlaying, value);
        }

        public bool IsSilenced
        {
            get => _isSilenced;
            set => SetProperty(ref _isSilenced, value);
        }

        public string AccessibleName => $"{Name}. {Detail}";
    }

    /// <summary>What sounds around the user, and the sounds the user does not want to hear.</summary>
    public sealed partial class MainViewModel
    {
        private readonly SoundJournal _soundJournal = new();
        private HashSet<Guid>? _silencedSounds;
        private IReadOnlyDictionary<Guid, float>? _quieterSounds;

        private HashSet<Guid> SilencedSounds => _silencedSounds ??= [.. _settings.SilencedSounds.Where(static sound => sound.Percent == 0).Select(static sound => sound.Id)];

        /// <summary>The sounds that are turned down but not silent. A new one whenever something changes, since the mixer reads it.</summary>
        private IReadOnlyDictionary<Guid, float> QuieterSounds => _quieterSounds ??= _settings.SilencedSounds.Where(static sound => sound.Percent > 0)
            .DistinctBy(static sound => sound.Id).ToDictionary(static sound => sound.Id, static sound => sound.Percent / 100f);

        public IReadOnlyList<SoundJournal.Entry> HeardSounds => _soundJournal.Entries;

        public int SilencedSoundCount => SilencedSounds.Count;

        public int QuieterSoundCount => QuieterSounds.Count;

        public bool IsSoundSilenced(Guid soundId)
        {
            return SilencedSounds.Contains(soundId);
        }

        /// <summary>How loud a sound is, in percent of how it comes; 0 is silent.</summary>
        public int SoundPercent(Guid soundId)
        {
            return IsSoundSilenced(soundId) ? 0
                : QuieterSounds.TryGetValue(soundId, out var level) ? (int)MathF.Round(level * 100f)
                : 100;
        }

        /// <summary>Turns a sound down on this computer, wherever it comes from. 0 silences it, 100 lets it be as it comes.</summary>
        public void SetSoundPercent(Guid soundId, string source, int percent)
        {
            percent = Math.Clamp(percent, 0, 100);
            if (soundId == Guid.Empty || percent == SoundPercent(soundId))
            {
                return;
            }

            _settings.SilencedSounds.RemoveAll(sound => sound.Id == soundId);
            if (percent < 100)
            {
                _settings.SilencedSounds.Add(new SilencedSound(soundId, source, percent));
            }

            _silencedSounds = null;
            _quieterSounds = null;
            _settings.Save();
            DiagnosticsHub.Record("nearby-sound", "Loudness of a sound changed.", new { soundId, percent });
        }

        /// <summary>Silences a sound on this computer, wherever it comes from, or lets it be heard again.</summary>
        public void SilenceSound(Guid soundId, string source, bool silence)
        {
            if (silence != IsSoundSilenced(soundId))
            {
                SetSoundPercent(soundId, source, silence ? 0 : 100);
            }
        }

        /// <summary>Lets every silenced or quieter sound be heard as it comes.</summary>
        public void HearAllSounds()
        {
            _settings.SilencedSounds.Clear();
            _silencedSounds = null;
            _quieterSounds = null;
            _settings.Save();
        }

        public void ForgetHeardSounds()
        {
            _soundJournal.Clear();
        }

        /// <summary>Plays a sound of the list once, for the user alone.</summary>
        public void PlayHeardSound(SoundJournal.Entry entry)
        {
            PlayUiSound(entry.SoundId);
        }

        /// <summary>Brings a row up to date: who and what it is, how far away, whether it plays now.</summary>
        public void DescribeHeardSound(NearbySoundRow row)
        {
            var entry = row.Entry;
            var source = _audio.GetSource(entry.SourceId);
            var playing = source is { Playing: true, Muted: false } && source.SoundId == entry.SoundId;
            row.IsPlaying = playing;
            row.IsSilenced = IsSoundSilenced(entry.SoundId);
            row.Name = HeardSoundSourceName(entry);

            var parts = new List<string>(5);
            if (row.IsSilenced)
            {
                parts.Add("silenced");
            }
            else if (playing)
            {
                parts.Add(entry.Loops ? "playing, repeats" : "playing");
            }
            else
            {
                var ago = TrueTime.UtcNow - entry.LastHeard;
                parts.Add(ago.TotalSeconds < 60 ? $"{Math.Max(1, (int)ago.TotalSeconds)} s ago" : $"{(int)ago.TotalMinutes} min ago");
            }

            if (SoundPercent(entry.SoundId) is > 0 and < 100 and var percent)
            {
                parts.Add($"turned down to {percent}%");
            }

            if (entry.IsAvatar == false && HeardSoundOwnerName(entry) is { } owner)
            {
                parts.Add($"owner {owner}");
            }

            if (DistanceToHeardSound(entry) is { } distance)
            {
                parts.Add($"{distance:0} m");
            }

            if (entry.Times > 1 && entry.Loops == false)
            {
                parts.Add($"{entry.Times} times");
            }

            row.Detail = string.Join(", ", parts);
        }

        /// <summary>Notes a sound for the list. Only what the user could hear gets here.</summary>
        private void NoteHeardSound(Guid sourceId, Guid soundId, Guid ownerId, ulong regionHandle, Vector3 position, bool loops)
        {
            _soundJournal.Hear(sourceId, soundId, ownerId, regionHandle, position, loops, TrueTime.UtcNow);
        }

        private string HeardSoundSourceName(SoundJournal.Entry entry)
        {
            if (entry.IsAvatar)
            {
                return $"{(entry.SourceId == SelfId ? "You" : AgentNameForSound(entry.SourceId))} (gesture)";
            }

            if (SoundIds.CollisionSounds.Contains(entry.SoundId))
            {
                return "Something hit something";
            }

            // Asked again now and then: a script may rename its object
            RequestHoverFamily(entry.SourceId);
            if (_hoverFamilyCache.TryGetValue(entry.SourceId, out var family))
            {
                return string.IsNullOrWhiteSpace(family.Name) ? "(no name)" : family.Name;
            }

            return _session.Client?.Objects.FindObserved(entry.SourceId)?.Properties?.Name is { Length: > 0 } known ? known : "(name not known)";
        }

        private string? HeardSoundOwnerName(SoundJournal.Entry entry)
        {
            if (entry.OwnerId == SelfId)
            {
                return "you";
            }

            if (_hoverFamilyCache.TryGetValue(entry.SourceId, out var family) && family.OwnerId == Guid.Empty && family.GroupId != Guid.Empty)
            {
                return ChatLinkNames.FindGroupName(family.GroupId) ?? "a group";
            }

            return entry.OwnerId == Guid.Empty ? null : AgentNameForSound(entry.OwnerId);
        }

        private string AgentNameForSound(Guid agentId)
        {
            return RlvNameFor(agentId, ChatLinkNames.FindAgentName(agentId, SlUrlLabelLookup.Agent) ?? "someone");
        }

        private float? DistanceToHeardSound(SoundJournal.Entry entry)
        {
            try
            {
                return _session.Client?.Avatar.Location is { } location
                    && TryGetAudioScenePosition(entry.RegionHandle, entry.Position, out var scene)
                    ? Vector3.Distance(scene, location.Position)
                    : null;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }
    }
}
