using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record SoundTriggeredEvent(SimSoundTrigger Sound) : ClientEvent;

    public sealed record AttachedSoundEvent(SimAttachedSound Sound) : ClientEvent;

    public sealed record AttachedSoundGainChangedEvent(SimAttachedSoundGainChange Change) : ClientEvent;

    public sealed record SoundPreloadRequestedEvent(IReadOnlyList<SimPreloadSound> Sounds) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private const int MaximumPreloadedSounds = 64;

        private void ObserveSounds(Packet packet)
        {
            switch (packet.Message)
            {
                case MessageId.SoundTrigger when SimMessages.TryReadSoundTrigger(packet.Body, out var trigger):
                    _events.TryWrite(new SoundTriggeredEvent(trigger));
                    break;
                case MessageId.AttachedSound when SimMessages.TryReadAttachedSound(packet.Body, out var attached):
                    _events.TryWrite(new AttachedSoundEvent(attached));
                    break;
                case MessageId.AttachedSoundGainChange when SimMessages.TryReadAttachedSoundGainChange(packet.Body, out var change):
                    _events.TryWrite(new AttachedSoundGainChangedEvent(change));
                    break;
                case MessageId.PreloadSound when SimMessages.TryReadPreloadSound(packet.Body, MaximumPreloadedSounds, out var rows):
                    _events.TryWrite(new SoundPreloadRequestedEvent(rows));
                    break;
            }
        }
    }
}
