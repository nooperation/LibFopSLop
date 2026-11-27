using System.Collections.Concurrent;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>Mute entry types from LLMute::EType.</summary>
    public enum ObjectMuteType
    {
        ByName = 0,
        Agent = 1,
        Object = 2,
        Group = 3,
        External = 4,
    }

    /// <summary>Mute flag bits from LLMute; unlike most flags, a set bit means "do not mute" that channel.</summary>
    public static class ObjectMuteFlags
    {
        public const uint DontMuteTextChat = 0x00000001;
        public const uint DontMuteVoiceChat = 0x00000002;
        public const uint DontMuteParticles = 0x00000004;
        public const uint MuteObjectSounds = 0x00000008;
        public const uint All = 0x0000000F;
    }

    public sealed record ObjectMuteEntry(Guid Id, string Name, ObjectMuteType Type, uint Flags);

    public sealed record MuteListEntryUpdatedEvent(ObjectMuteEntry Entry) : ClientEvent;

    public sealed record MuteListEntryRemovedEvent(Guid Id) : ClientEvent;

    /// <summary>The simulator offered a mute-list file; fetching it needs the legacy xfer protocol this client does not run.</summary>
    public sealed record MuteListUpdateAvailableEvent(Guid AgentId, string FileName) : ClientEvent;

    /// <summary>The simulator told the viewer to keep using its cached mute list, because no server copy exists.</summary>
    public sealed record MuteListCachePreferredEvent(Guid AgentId) : ClientEvent;

    public sealed class MuteListException : Exception
    {
        public MuteListException(string code) : base(code)
        {
            Code = code;
        }

        public string Code { get; }
    }

    internal sealed partial class ClientSession
    {
        private readonly ConcurrentDictionary<Guid, ObjectMuteEntry> _appliedMutes = new();

        internal IReadOnlyList<ObjectMuteEntry> AppliedMutes => _appliedMutes.Values.ToArray();

        public async Task<ObjectMuteEntry> ApplyMuteAsync(ObjectMuteEntry entry, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(entry);
            ValidateMuteEntry(entry);
            await Objects.SendAsync(MessageId.UpdateMuteListEntry,
                SimMessages.UpdateMuteListEntry(_login!.Agent, _login.Session, entry.Id, entry.Name, (int)entry.Type, entry.Flags),
                token).ConfigureAwait(false);
            _appliedMutes[entry.Id] = entry;
            _events.TryWrite(new MuteListEntryUpdatedEvent(entry));
            return entry;
        }

        public async Task RemoveMuteAsync(Guid id, string name, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
            ArgumentNullException.ThrowIfNull(name);
            if (_appliedMutes.TryGetValue(id, out var applied) == false)
            {
                throw new MuteListException("MuteListEntryNotApplied");
            }

            await Objects.SendAsync(MessageId.RemoveMuteListEntry,
                SimMessages.RemoveMuteListEntry(_login!.Agent, _login.Session, id, name), token).ConfigureAwait(false);
            _appliedMutes.TryRemove(id, out _);
            _ = applied;
            _events.TryWrite(new MuteListEntryRemovedEvent(id));
        }

        private void ObserveMuteListNotifications(Packet packet)
        {
            switch (packet.Message)
            {
                case MessageId.MuteListUpdate when SimMessages.TryReadMuteListUpdate(packet.Body, out var agentId, out var fileName):
                    _events.TryWrite(new MuteListUpdateAvailableEvent(agentId, fileName));
                    break;
                case MessageId.UseCachedMuteList when SimMessages.TryReadUseCachedMuteList(packet.Body, out var cachedAgentId):
                    _events.TryWrite(new MuteListCachePreferredEvent(cachedAgentId));
                    break;
            }
        }

        private static void ValidateMuteEntry(ObjectMuteEntry entry)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(entry.Id, Guid.Empty);
            if (entry.Type is < ObjectMuteType.ByName or > ObjectMuteType.External)
            {
                throw new MuteListException("MuteListTypeInvalid");
            }

            if ((entry.Flags & ~ObjectMuteFlags.All) != 0)
            {
                throw new MuteListException("MuteListFlagsInvalid");
            }

            if (entry.Type == ObjectMuteType.ByName)
            {
                throw new MuteListException("MuteListByNameUnsupported");
            }

            if (entry.Type == ObjectMuteType.External)
            {
                throw new MuteListException("MuteListExternalUnsupported");
            }
        }
    }
}
