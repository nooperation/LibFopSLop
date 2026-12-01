using System.Collections.Concurrent;
using System.Numerics;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record SoundTriggeredEvent(SimSoundTrigger Sound) : ClientEvent;

    public sealed record AttachedSoundEvent(SimAttachedSound Sound) : ClientEvent;

    public sealed record AttachedSoundGainChangedEvent(SimAttachedSoundGainChange Change) : ClientEvent;

    public sealed record SoundPreloadRequestedEvent(IReadOnlyList<SimPreloadSound> Sounds) : ClientEvent;

    public sealed class SoundClient
    {
        private readonly SecondLifeClient _client;

        internal SoundClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>
        /// Plays one sound at the avatar through the viewer's SoundTrigger message. This is audible to nearby
        /// residents as the viewer's gesture/preview path is, so callers own that consequence.
        /// </summary>
        public Task TriggerAsync(Guid soundId, float gain = 1f, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().SendSoundTriggerAsync(soundId, gain, cancellationToken);
        }
    }

    internal sealed partial class ClientSession
    {
        internal Task SendSoundTriggerAsync(Guid soundId, float gain, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(soundId, Guid.Empty);
            if (float.IsFinite(gain) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(gain), "Gain must be finite.");
            }

            var login = _login ?? throw new InvalidOperationException("Triggering a sound requires a ready session.");
            if (_ready == false || _closing == true)
            {
                throw new InvalidOperationException("Triggering a sound requires a ready session.");
            }

            var position = _avatarPosition ?? Vector3.Zero;
            return SendRawAsync(MessageId.SoundTrigger, SimMessages.SoundTrigger(soundId, login.RegionHandle, position, gain), reliable: false, zeroCode: false, token);
        }

        private const int MaximumPreloadedSounds = 64;
        private static readonly TimeSpan PostponedSoundLifetime = TimeSpan.FromSeconds(15);
        private readonly ConcurrentDictionary<Guid, PostponedAttachedSound> _postponedAttachedSounds = new();

        private sealed record PostponedAttachedSound(SimAttachedSound Sound, long ExpiresAt);

        /// <summary>
        /// LLAgent::canAccessMaturityInRegion: an unknown region is permissive; the current and neighbour regions
        /// compare their handshake SimAccess with the account's maximum and preferred maturity.
        /// </summary>
        private bool CanAccessMaturityInRegion(ulong regionHandle)
        {
            if (regionHandle == 0)
            {
                return true;
            }

            byte access;
            if (regionHandle == _login?.RegionHandle)
            {
                access = _regionSimAccess;
            }
            else if (_neighbors.TryGetValue(regionHandle, out var link) == true && link.HandshakeReceived == true)
            {
                access = link.SimAccess;
            }
            else
            {
                return true;
            }

            var maximum = MaturityValue(_login?.AgentAccessMax);
            var preferred = MaturityValue(_login?.AgentRegionAccess);
            return access switch
            {
                21 => maximum >= 21 && preferred >= 21,
                42 => maximum >= 42 && preferred >= 42,
                _ => true,
            };
        }

        private const float RegionWidthMeters = 256f;

        /// <summary>
        /// LLViewerParcelMgr::canHearSound (llviewerparcelmgr.cpp:813-840): a listener in the same parcel as
        /// the sound hears it; otherwise a SoundLocal agent parcel silences everything outside that parcel,
        /// and a SoundLocal bit on the target parcel's overlay cell silences the sound itself.
        /// </summary>
        private bool CanHearSound(ulong regionHandle, Vector3 position)
        {
            if (IsInAgentParcel(regionHandle, position) == true)
            {
                return true;
            }

            if (CurrentParcel is { SoundLocal: true })
            {
                return false;
            }

            // LLViewerParcelOverlay::parcelFlags returns the requested flags for cells outside the region,
            // so a position beyond the region edge is treated as sound-local and stays silent.
            if (position.X is < 0 or >= RegionWidthMeters || position.Y is < 0 or >= RegionWidthMeters)
            {
                return false;
            }

            return GetParcelOverlay(regionHandle)?.IsSoundLocal(position) != true;
        }

        /// <summary>
        /// LLViewerParcelMgr::inAgentParcel: the sound must be in the agent's region and in a parcel cell set
        /// in the agent parcel's packed selection bitmap.
        /// </summary>
        private bool IsInAgentParcel(ulong regionHandle, Vector3 position)
        {
            return regionHandle == _login?.RegionHandle
                && CurrentParcel is { } parcel
                && parcel.ContainsPosition(position);
        }

        private void ObserveSounds(Packet packet)
        {
            switch (packet.Message)
            {
                case MessageId.SoundTrigger when SimMessages.TryReadSoundTrigger(packet.Body, out var trigger):
                    // Don't play a trigger the parcel's local-audio setting would silence (llviewermessage.cpp:3789-3791).
                    if (CanHearSound(trigger.RegionHandle, trigger.Position) == false)
                    {
                        break;
                    }

                    // The viewer drops sounds from a muted owner, object or object parent (llviewermessage.cpp:3790-3805).
                    if (IsMuted(trigger.OwnerId, null, ObjectMuteFlags.MuteObjectSounds) == true
                        || IsMuted(trigger.ObjectId) == true
                        || (trigger.ParentId != Guid.Empty && IsMuted(trigger.ParentId) == true))
                    {
                        break;
                    }

                    // A region above the agent's maturity limit is silent (llviewermessage.cpp:3812-3815).
                    if (CanAccessMaturityInRegion(trigger.RegionHandle) == false)
                    {
                        break;
                    }

                    _events.TryWrite(new SoundTriggeredEvent(trigger));
                    break;
                case MessageId.AttachedSound when SimMessages.TryReadAttachedSound(packet.Body, out var attached):
                    ObserveAttachedSound(attached);
                    break;
                case MessageId.AttachedSoundGainChange when SimMessages.TryReadAttachedSoundGainChange(packet.Body, out var change):
                    // process_attached_sound_gain_change bails when the object is unknown and has no mute check.
                    if (Objects.TryGetObserved(change.ObjectId, out _) == true
                        && Objects.ApplyAttachedSoundGain(change.ObjectId, change.Gain) == true)
                    {
                        _events.TryWrite(new AttachedSoundGainChangedEvent(change));
                    }

                    break;
                case MessageId.PreloadSound when SimMessages.TryReadPreloadSound(packet.Body, MaximumPreloadedSounds, out var rows):
                    // process_preload_sound ignores unknown objects and muted objects or owners before caching.
                    var audible = rows.Where(row => Objects.TryGetObserved(row.ObjectId, out _) == true
                            && IsMuted(row.ObjectId) == false
                            && IsMuted(row.OwnerId, null, ObjectMuteFlags.MuteObjectSounds) == false)
                        .ToArray();
                    if (audible.Length > 0)
                    {
                        _events.TryWrite(new SoundPreloadRequestedEvent(audible));
                    }

                    break;
            }
        }

        private void ObserveAttachedSound(SimAttachedSound attached)
        {
            if (Objects.TryGetObserved(attached.ObjectId, out _) == true)
            {
                ApplyAttachedSound(attached);
                return;
            }

            if (attached.SoundId == Guid.Empty)
            {
                // A stop for an object that never arrived also cancels any postponed start.
                _postponedAttachedSounds.TryRemove(attached.ObjectId, out _);
                return;
            }

            // process_attached_sound postpones sounds for objects that have not arrived yet (llviewermessage.cpp:3885-3904).
            _postponedAttachedSounds[attached.ObjectId] = new PostponedAttachedSound(
                attached,
                _services.Time.GetTimestamp() + (long)(PostponedSoundLifetime.TotalSeconds * _services.Time.TimestampFrequency));
            ApplyPostponedAttachedSounds();
        }

        private void ApplyAttachedSound(SimAttachedSound attached)
        {
            // set_attached_sound drops object-muted and owner-object-sound-muted state (llviewermessage.cpp:3495-3506).
            if (IsMuted(attached.ObjectId) == true
                || IsMuted(attached.OwnerId, null, ObjectMuteFlags.MuteObjectSounds) == true)
            {
                return;
            }

            if (Objects.ApplyAttachedSound(attached.ObjectId, attached.SoundId, attached.OwnerId, attached.Gain, attached.Flags) == true)
            {
                _events.TryWrite(new AttachedSoundEvent(attached));
            }
        }

        /// <summary>Applies postponed attached sounds once their object update arrives, expiring after 15 seconds.</summary>
        internal void ApplyPostponedAttachedSounds()
        {
            if (_postponedAttachedSounds.IsEmpty == true)
            {
                return;
            }

            var now = _services.Time.GetTimestamp();
            foreach (var pair in _postponedAttachedSounds)
            {
                if (pair.Value.ExpiresAt <= now)
                {
                    _postponedAttachedSounds.TryRemove(pair.Key, out _);
                    continue;
                }

                if (Objects.TryGetObserved(pair.Key, out _) == true
                    && _postponedAttachedSounds.TryRemove(pair.Key, out var postponed) == true)
                {
                    ApplyAttachedSound(postponed.Sound);
                }
            }
        }
    }
}
