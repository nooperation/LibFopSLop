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
            return SendRawAsync(MessageId.SoundTrigger,
                SimMessages.SoundTrigger(soundId, login.RegionHandle, position, gain), reliable: false, zeroCode: false, token);
        }

        private const int MaximumPreloadedSounds = 64;

        private void ObserveSounds(Packet packet)
        {
            switch (packet.Message)
            {
                case MessageId.SoundTrigger when SimMessages.TryReadSoundTrigger(packet.Body, out var trigger):
                    // The viewer drops sounds from a muted owner, object or object parent (llviewermessage.cpp:3790-3805).
                    if (IsMuted(trigger.OwnerId, null, ObjectMuteFlags.MuteObjectSounds) == true
                        || IsMuted(trigger.ObjectId) == true
                        || (trigger.ParentId != Guid.Empty && IsMuted(trigger.ParentId) == true))
                    {
                        break;
                    }

                    _events.TryWrite(new SoundTriggeredEvent(trigger));
                    break;
                case MessageId.AttachedSound when SimMessages.TryReadAttachedSound(packet.Body, out var attached):
                    if (IsMuted(attached.ObjectId) == true
                        || IsMuted(attached.OwnerId, null, ObjectMuteFlags.MuteObjectSounds) == true)
                    {
                        break;
                    }

                    _events.TryWrite(new AttachedSoundEvent(attached));
                    break;
                case MessageId.AttachedSoundGainChange when SimMessages.TryReadAttachedSoundGainChange(packet.Body, out var change):
                    if (IsMuted(change.ObjectId) == true)
                    {
                        break;
                    }

                    _events.TryWrite(new AttachedSoundGainChangedEvent(change));
                    break;
                case MessageId.PreloadSound when SimMessages.TryReadPreloadSound(packet.Body, MaximumPreloadedSounds, out var rows):
                    _events.TryWrite(new SoundPreloadRequestedEvent(rows));
                    break;
            }
        }
    }
}
