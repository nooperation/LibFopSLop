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

    /// <summary>The simulator offered a mute-list file; the client downloads and parses it automatically.</summary>
    public sealed record MuteListUpdateAvailableEvent(Guid AgentId, string FileName) : ClientEvent;

    /// <summary>The simulator told the viewer to keep using its cached mute list, because no server copy exists.</summary>
    public sealed record MuteListCachePreferredEvent(Guid AgentId) : ClientEvent;

    /// <summary>The stored mute list was downloaded and parsed; entries are server state, not local filters.</summary>
    public sealed record MuteListDownloadedEvent(IReadOnlyList<ObjectMuteEntry> Entries) : ClientEvent;

    /// <summary>The server said its mute list is empty through the emptymutelist generic method.</summary>
    public sealed record MuteListClearedEvent : ClientEvent;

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
        private volatile IReadOnlyList<ObjectMuteEntry> _serverMutes = Array.Empty<ObjectMuteEntry>();
        private int _muteListRequested;

        internal IReadOnlyList<ObjectMuteEntry> ServerMutes => _serverMutes;

        /// <summary>
        /// Applies the viewer's emptymutelist dispatcher: server-backed mutes are cleared and the list is treated as a clean
        /// server-empty state. Session-local mutes the caller explicitly applied remain until removed.
        /// </summary>
        internal void ApplyEmptyServerMuteList()
        {
            Volatile.Write(ref _serverMutes, Array.Empty<ObjectMuteEntry>());
            _events.TryWrite(new MuteListClearedEvent());
        }

        internal IReadOnlyList<ObjectMuteEntry> AppliedMutes => _appliedMutes.Values.ToArray();

        /// <summary>
        /// Matches LLMuteList::isMuted: object ids resolve to their linkset root, a mute whose <paramref name="flags"/>
        /// channel bit is set does not suppress that channel, and legacy by-name mutes match the supplied name.
        /// </summary>
        private bool IsMuted(Guid id, string? name = null, uint flags = 0)
        {
            if (_isChatMuted(id) == true)
            {
                return true;
            }

            var target = id == Guid.Empty ? id : Objects.GetMuteTargetId(id);
            if (_appliedMutes.TryGetValue(target, out var applied) == true && (flags & applied.Flags) == 0)
            {
                return true;
            }

            foreach (var mute in _serverMutes)
            {
                var idMatches = mute.Id != Guid.Empty && mute.Id == target;
                var nameMatches = mute.Id == Guid.Empty || mute.Type == ObjectMuteType.ByName;
                if (idMatches == false
                    && (nameMatches == false || string.IsNullOrEmpty(name) == true || string.Equals(mute.Name, name, StringComparison.Ordinal) == false))
                {
                    continue;
                }

                if ((flags & mute.Flags) != 0)
                {
                    continue;
                }

                return true;
            }

            return false;
        }

        public async Task<ObjectMuteEntry> ApplyMuteAsync(ObjectMuteEntry entry, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(entry);
            ValidateMuteEntry(entry);
            await Objects.SendAsync(MessageId.UpdateMuteListEntry,
                SimMessages.UpdateMuteListEntry(_login!.Agent, _login.Session, entry.Id, entry.Name, (int)entry.Type, entry.Flags),
                token).ConfigureAwait(false);
            _appliedMutes[entry.Id] = entry;
            ReplaceServerMute(entry);
            _events.TryWrite(new MuteListEntryUpdatedEvent(entry));
            return entry;
        }

        /// <summary>
        /// Asks the simulator for the stored mute list. The viewer sends MuteListRequest with its saved CRC; a zero CRC
        /// forces the file, and the simulator answers with MuteListUpdate (or UseCachedMuteList when the CRC matches).
        /// Like the viewer, only one request is made per session.
        /// </summary>
        public async Task RequestServerMuteListAsync(uint muteCrc, CancellationToken token)
        {
            if (Interlocked.Exchange(ref _muteListRequested, 1) != 0)
            {
                return;
            }

            try
            {
                await Objects.SendAsync(MessageId.MuteListRequest, SimMessages.MuteListRequest(_login!.Agent, _login.Session, muteCrc), token)
                    .ConfigureAwait(false);
            }
            catch
            {
                Interlocked.Exchange(ref _muteListRequested, 0);
                throw;
            }
        }
        /// <summary>
        /// Removes a legacy by-name (null-uuid) mute, sending RemoveMuteListEntry with an empty id as the viewer does.
        /// </summary>
        public async Task RemoveMuteByNameAsync(string name, CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            var known = _serverMutes.Any(entry => entry.Id == Guid.Empty && string.Equals(entry.Name, name, StringComparison.Ordinal));
            if (known == false)
            {
                throw new MuteListException("MuteListEntryNotApplied");
            }

            await Objects.SendAsync(MessageId.RemoveMuteListEntry,
                SimMessages.RemoveMuteListEntry(_login!.Agent, _login.Session, Guid.Empty, name), token).ConfigureAwait(false);
            _serverMutes = _serverMutes.Where(entry => !(entry.Id == Guid.Empty && string.Equals(entry.Name, name, StringComparison.Ordinal)))
                .ToArray();
            _events.TryWrite(new MuteListEntryRemovedEvent(Guid.Empty));
        }

        public async Task RemoveMuteAsync(Guid id, string name, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
            ArgumentNullException.ThrowIfNull(name);
            var known = _appliedMutes.ContainsKey(id) || _serverMutes.Any(entry => entry.Id == id);
            if (known == false)
            {
                throw new MuteListException("MuteListEntryNotApplied");
            }

            await Objects.SendAsync(MessageId.RemoveMuteListEntry,
                SimMessages.RemoveMuteListEntry(_login!.Agent, _login.Session, id, name), token).ConfigureAwait(false);
            _appliedMutes.TryRemove(id, out _);
            _serverMutes = _serverMutes.Where(entry => entry.Id != id).ToArray();
            _events.TryWrite(new MuteListEntryRemovedEvent(id));
        }

        private async Task AutoRemovePayMuteAsync(Guid ownerId)
        {
            var server = _serverMutes.FirstOrDefault(entry => entry.Id == ownerId);
            var hasApplied = _appliedMutes.TryRemove(ownerId, out var applied);
            if (server is null && hasApplied == false)
            {
                return;
            }

            if (server is not null)
            {
                _serverMutes = _serverMutes.Where(entry => entry.Id != ownerId).ToArray();
            }

            _events.TryWrite(new MuteListEntryRemovedEvent(ownerId));
            if (_login is not { } login)
            {
                return;
            }

            var name = server?.Name ?? applied?.Name ?? string.Empty;
            try
            {
                await Objects.SendAsync(MessageId.RemoveMuteListEntry,
                    SimMessages.RemoveMuteListEntry(login.Agent, login.Session, ownerId, name), CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception error) when (error is ObjectException or InvalidOperationException or OperationCanceledException)
            {
            }
        }

        private void ReplaceServerMute(ObjectMuteEntry entry)
        {
            if (_serverMutes.Any(mute => mute.Id == entry.Id) == false)
            {
                return;
            }

            _serverMutes = _serverMutes.Select(mute => mute.Id == entry.Id ? entry : mute).ToArray();
        }

        private void ObserveMuteListNotifications(Packet packet)
        {
            switch (packet.Message)
            {
                case MessageId.MuteListUpdate when SimMessages.TryReadMuteListUpdate(packet.Body, out var agentId, out var fileName):
                    if (agentId != AgentId || string.IsNullOrWhiteSpace(fileName) == true)
                    {
                        return;
                    }

                    _events.TryWrite(new MuteListUpdateAvailableEvent(agentId, fileName));
                    _ = DownloadMuteListAsync(fileName);
                    break;
                case MessageId.UseCachedMuteList when SimMessages.TryReadUseCachedMuteList(packet.Body, out var cachedAgentId):
                    if (cachedAgentId != AgentId)
                    {
                        return;
                    }

                    _events.TryWrite(new MuteListCachePreferredEvent(cachedAgentId));
                    break;
            }
        }

        /// <summary>Downloads and parses the stored mute list the simulator advertised.</summary>
        public async Task<IReadOnlyList<ObjectMuteEntry>> DownloadMuteListAsync(string fileName, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
            var bytes = await RequestFileAsync(fileName, XferPath.Cache, token).ConfigureAwait(false);
            var entries = ParseMuteList(bytes);
            _serverMutes = entries;
            _events.TryWrite(new MuteListDownloadedEvent(entries));
            return entries;
        }

        private async Task DownloadMuteListAsync(string fileName)
        {
            try
            {
                await DownloadMuteListAsync(fileName, _stopToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is XferException or OperationCanceledException)
            {
                // The server offers the file without a failure reply of its own; the offer event was already published.
            }
        }

        /// <summary>Parses the server mute file, one "type uuid name|flags" line per entry.</summary>
        internal static IReadOnlyList<ObjectMuteEntry> ParseMuteList(ReadOnlySpan<byte> bytes)
        {
            var text = System.Text.Encoding.UTF8.GetString(bytes);
            var entries = new List<ObjectMuteEntry>();
            foreach (var rawLine in text.Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                var bar = line.IndexOf('|');
                if (bar < 0)
                {
                    continue;
                }

                var head = line[..bar].Trim();
                var flagsText = line[(bar + 1)..].Trim();
                var parts = head.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3
                    || int.TryParse(parts[0], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var type) == false
                    || Guid.TryParse(parts[1], out var id) == false
                    || uint.TryParse(flagsText, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var flags) == false)
                {
                    continue;
                }

                entries.Add(new ObjectMuteEntry(id, parts[2], (ObjectMuteType)type, flags));
            }

            return entries.AsReadOnly();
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
