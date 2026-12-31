using System.Collections.Concurrent;
using LibFopSLop.Protocol.Http;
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

    public enum MuteAutoRemoval
    {
        InstantMessage,
        Money,
        Inventory,
    }

    /// <summary>The viewer auto-removed a mute because this agent was IM'd, paid, or given an item. A <see cref="MuteListEntryRemovedEvent"/> comes with it.</summary>
    public sealed record MuteListAutoRemovedEvent(Guid AgentId, MuteAutoRemoval Reason, string Name = "") : ClientEvent;

    public sealed record MuteListEntryRemovedEvent(Guid Id) : ClientEvent;

    /// <summary>The simulator offered a mute-list file; the client downloads and parses it automatically.</summary>
    public sealed record MuteListUpdateAvailableEvent(Guid AgentId, string FileName) : ClientEvent;

    /// <summary>The simulator told the viewer to keep using its cached mute list, because no server copy exists.</summary>
    public sealed record MuteListCachePreferredEvent(Guid AgentId) : ClientEvent;

    /// <summary>The stored mute list was downloaded and parsed; entries are server state, not local filters.</summary>
    public sealed record MuteListDownloadedEvent(IReadOnlyList<ObjectMuteEntry> Entries) : ClientEvent;

    /// <summary>UseCachedMuteList restored the entries from the per-account cache file.</summary>
    public sealed record MuteListCacheLoadedEvent(IReadOnlyList<ObjectMuteEntry> Entries) : ClientEvent;

    /// <summary>UseCachedMuteList arrived but no usable per-account cache file exists.</summary>
    public sealed record MuteListCacheMissingEvent : ClientEvent;

    /// <summary>The server said its mute list is empty through the emptymutelist generic method.</summary>
    public sealed record MuteListClearedEvent : ClientEvent;

    /// <summary>
    /// A mute list as a text file, in the format the official viewer keeps its own copy in ("cached_mute"), so that one can
    /// be read here and the other way round.
    /// </summary>
    public static class MuteListFile
    {
        public static string Write(IReadOnlyList<ObjectMuteEntry> entries)
        {
            ArgumentNullException.ThrowIfNull(entries);
            return ClientSession.FormatMuteList(entries);
        }

        /// <summary>The entries of a file. Lines that are none are passed over.</summary>
        public static IReadOnlyList<ObjectMuteEntry> Read(ReadOnlySpan<byte> bytes)
        {
            var usable = bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? bytes[3..] : bytes;
            return [.. ClientSession.ParseMuteList(usable).Where(static entry => entry.Type is >= ObjectMuteType.ByName and <= ObjectMuteType.Group
                && (entry.Flags & ~ObjectMuteFlags.All) == 0 && (entry.Id == Guid.Empty) == (entry.Type == ObjectMuteType.ByName))];
        }
    }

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
        private readonly ConcurrentDictionary<string, ObjectMuteEntry> _appliedNameMutes = new(StringComparer.Ordinal);
        private volatile IReadOnlyList<ObjectMuteEntry> _serverMutes = Array.Empty<ObjectMuteEntry>();
        private int _muteListRequested;
        private volatile bool _muteListSatisfied;

        // The request did not go out: no answer and no fallback will come until it is made again
        private volatile bool _muteListRequestFailed;
        private int _muteListRegionRetry;
        private int _muteListLoadGeneration;

        /// <summary>
        /// Marks the startup mute list load finished (server file, cache, empty list or cache fallback) and lets the
        /// idle offline-message poll proceed, as LLMuteList::updateLoadState feeding requestOfflineMessages does.
        /// </summary>
        private void SetMuteListSatisfied()
        {
            _muteListSatisfied = true;
            TryAutoRequestOfflineMessages();
            WriteInbox(new MutesKnown());
        }

        // The list usually comes within a second or two of the region
        private static readonly TimeSpan s_longestQuestionHold = TimeSpan.FromSeconds(10);
        private const int MostHeldQuestions = 32;

        // Used by the session's reader only
        private readonly List<HeldQuestion> _heldQuestions = [];
        private TimeSpan _questionsHeldSince;

        private sealed record MutesKnown : Input;

        /// <summary>What a script asked before it was known whether the script's object is blocked.</summary>
        private readonly record struct HeldQuestion(SimScriptDialog? Dialog, SimScriptQuestion? Question, uint Sequence, ulong Region);

        /// <summary>
        /// Whether a script's question has to wait. What is worn asks right after signing in, before the simulator has
        /// told what is blocked: a blocked object's question came up at every sign-in. It waits until the list is there,
        /// and no longer than <see cref="s_longestQuestionHold"/>.
        /// </summary>
        private bool HoldsQuestion(HeldQuestion question)
        {
            if (_services.HoldQuestionsUntilMutesAreKnown == false)
            {
                return false;
            }

            if (_muteListSatisfied == true || _muteListRequestFailed == true)
            {
                // The ones that waited go first. The list can count as known while MutesKnown is still behind this packet
                // in the inbox, and a later question of the same script would make the earlier one look like a repeat.
                ReleaseHeldQuestions();
                return false;
            }

            if (_heldQuestions.Count >= MostHeldQuestions)
            {
                // Here too the ones that waited go first
                ReleaseHeldQuestions();
                return false;
            }

            if (_heldQuestions.Count == 0)
            {
                _questionsHeldSince = Now;
            }

            _heldQuestions.Add(question);
            return true;
        }

        private void ReleaseHeldQuestions()
        {
            if (_heldQuestions.Count == 0)
            {
                return;
            }

            HeldQuestion[] held = [.. _heldQuestions];
            _heldQuestions.Clear();
            foreach (var question in held)
            {
                if (question.Dialog is { } dialog)
                {
                    AcceptScriptDialog(dialog, question.Sequence, question.Region);
                }
                else if (question.Question is { } asked)
                {
                    AcceptScriptQuestion(asked, question.Sequence, question.Region);
                }
            }
        }

        /// <summary>
        /// LLMuteList::updateLoadState gives the request (and any advertised file download) 30 seconds before falling
        /// back to the per-account cache and treating the list as loaded or failed.
        /// </summary>
        private void ScheduleMuteListTimeout()
        {
            var generation = Interlocked.Increment(ref _muteListLoadGeneration);
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), _services.Time, _stopToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                if (_muteListSatisfied == true || Volatile.Read(ref _muteListLoadGeneration) != generation)
                {
                    return;
                }

                ApplyMuteCacheFallback();
            });
        }

        internal IReadOnlyList<ObjectMuteEntry> ServerMutes => _serverMutes;

        /// <summary>True once the startup MuteListRequest was answered by a file, the cache, or emptymutelist.</summary>
        internal bool ServerMuteListSatisfied => _muteListSatisfied;

        /// <summary>
        /// Applies the viewer's emptymutelist dispatcher: server-backed mutes are cleared and the list is treated as a clean
        /// server-empty state. Session-local mutes the caller explicitly applied remain until removed.
        /// </summary>
        internal void ApplyEmptyServerMuteList()
        {
            _serverMutes = Array.Empty<ObjectMuteEntry>();
            SetMuteListSatisfied();
            SaveMuteCache(Array.Empty<ObjectMuteEntry>());
            _events.TryWrite(new MuteListClearedEvent());
        }

        internal IReadOnlyList<ObjectMuteEntry> AppliedMutes
            => _appliedMutes.Values.Concat(_appliedNameMutes.Values).ToArray();

        /// <summary><c>LLMuteList::isMuted(id, LLMute::flagTextChat)</c>: text from this resident or object is muted.</summary>
        internal bool IsTextMuted(Guid id) => IsMuted(id, null, ObjectMuteFlags.DontMuteTextChat);

        /// <summary><c>LLMuteList::isMuted(id, LLMute::flagObjectSounds)</c>: sounds from this avatar or object are muted.</summary>
        internal bool IsSoundMuted(Guid id) => IsMuted(id, null, ObjectMuteFlags.MuteObjectSounds);

        /// <summary><c>LLMuteList::isMuted(id, LLMute::flagVoiceChat)</c>: this resident's voice is muted.</summary>
        /// <remarks>Reads only the mute list, not the local text filter, as the official check does.</remarks>
        internal bool IsVoiceMuted(Guid id) => IsMuted(id, null, ObjectMuteFlags.DontMuteVoiceChat, includeTextFilter: false);

        /// <summary>
        /// Matches LLMuteList::isMuted: a mute of what an object hangs on covers the object, a mute whose <paramref name="flags"/>
        /// channel bit is set does not suppress that channel, and legacy by-name mutes match the supplied name.
        /// </summary>
        private bool IsMuted(Guid id, string? name = null, uint flags = 0, bool includeTextFilter = true)
        {
            if (includeTextFilter && _isChatMuted(id) == true)
            {
                return true;
            }

            IReadOnlyList<Guid> targets = id == Guid.Empty ? [] : Objects.GetMuteTargetIds(id);
            foreach (var target in targets)
            {
                if (_appliedMutes.TryGetValue(target, out var applied) == true && (flags & applied.Flags) == 0)
                {
                    return true;
                }
            }

            if (string.IsNullOrEmpty(name) == false && _appliedNameMutes.TryGetValue(name, out var appliedName) == true
                && (flags & appliedName.Flags) == 0)
            {
                return true;
            }

            foreach (var mute in _serverMutes)
            {
                var idMatches = mute.Id != Guid.Empty && targets.Contains(mute.Id);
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

        /// <summary>
        /// Mutes an object for what its script asks. What an avatar wears has another id after the next sign-in, so it is
        /// muted by name as well, or the mute would not last.
        /// </summary>
        internal async Task MuteAskingObjectAsync(Guid objectId, string objectName, CancellationToken token)
        {
            await ApplyMuteAsync(new ObjectMuteEntry(objectId, objectName, ObjectMuteType.Object, 0), token).ConfigureAwait(false);
            if (Objects.IsWorn(objectId) == true && string.IsNullOrWhiteSpace(objectName) == false)
            {
                await ApplyMuteAsync(new ObjectMuteEntry(Guid.Empty, objectName, ObjectMuteType.ByName, 0), token).ConfigureAwait(false);
            }
        }

        public async Task<ObjectMuteEntry> ApplyMuteAsync(ObjectMuteEntry entry, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(entry);
            ValidateMuteEntry(entry);
            if (entry.Type == ObjectMuteType.ByName)
            {
                // LLMuteList::add ignores a duplicate legacy by-name mute without sending an update.
                if (_appliedNameMutes.TryGetValue(entry.Name, out var appliedName) == true)
                {
                    return appliedName;
                }

                var serverName = _serverMutes.FirstOrDefault(mute => mute.Id == Guid.Empty
                    && string.Equals(mute.Name, entry.Name, StringComparison.Ordinal));
                if (serverName is not null)
                {
                    return serverName;
                }
            }
            else
            {
                // The viewer keeps an existing entry's flags, then turns off the newly muted channels; flags=0
                // mutes every channel (llmutelist.cpp:394-421).
                var existing = _appliedMutes.TryGetValue(entry.Id, out var applied) == true
                    ? applied
                    : _serverMutes.FirstOrDefault(mute => mute.Id == entry.Id && mute.Type != ObjectMuteType.ByName);
                var flags = existing?.Flags ?? ObjectMuteFlags.All;
                entry = entry with { Flags = entry.Flags != 0 ? flags & ~entry.Flags : 0 };
            }

            await Objects.SendAsync(
                MessageId.UpdateMuteListEntry,
                SimMessages.UpdateMuteListEntry(_login!.Agent, _login.Session, entry.Id, entry.Name, (int)entry.Type, entry.Flags),
                token).ConfigureAwait(false);
            if (entry.Type == ObjectMuteType.ByName)
            {
                _appliedNameMutes[entry.Name] = entry;
            }
            else
            {
                _appliedMutes[entry.Id] = entry;
            }

            ReplaceServerMute(entry);
            CacheCurrentMutes();
            _events.TryWrite(new MuteListEntryUpdatedEvent(entry));
            DropQuestionsOfMutedOwners();
            return entry;
        }

        /// <summary>
        /// Asks for the stored mute list using the CRC of the per-account cache file, exactly as the viewer does; a
        /// missing cache produces CRC 0, which forces the simulator to send its file.
        /// </summary>
        public Task RequestServerMuteListAsync(CancellationToken token)
        {
            return RequestServerMuteListAsync(ReadMuteCacheCrc(), token);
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

            _muteListSatisfied = false;
            _muteListRequestFailed = false;
            try
            {
                await Objects.SendAsync(MessageId.MuteListRequest, SimMessages.MuteListRequest(_login!.Agent, _login.Session, muteCrc), token)
                    .ConfigureAwait(false);
                ScheduleMuteListTimeout();
            }
            catch
            {
                Interlocked.Exchange(ref _muteListRequested, 0);
                // Nothing is on its way that a script's question could wait for
                _muteListRequestFailed = true;
                WriteInbox(new MutesKnown());
                throw;
            }
        }

        /// <summary>
        /// The viewer retries one time after a region change while the mute list is still degraded
        /// (llmutelist.cpp:1067-1075).
        /// </summary>
        internal async Task RetryMuteListAfterRegionChangeAsync()
        {
            if (_muteListRequested == 0
                || _muteListSatisfied == true
                || Interlocked.Exchange(ref _muteListRegionRetry, 1) != 0)
            {
                return;
            }

            Interlocked.Exchange(ref _muteListRequested, 0);
            try
            {
                await RequestServerMuteListAsync(ReadMuteCacheCrc(), _stopToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is ObjectException or OperationCanceledException)
            {
            }
        }
        /// <summary>
        /// Removes a legacy by-name (null-uuid) mute, sending RemoveMuteListEntry with an empty id as the viewer does.
        /// </summary>
        public async Task RemoveMuteByNameAsync(string name, CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            var known = _appliedNameMutes.ContainsKey(name)
                || _serverMutes.Any(entry => entry.Id == Guid.Empty && string.Equals(entry.Name, name, StringComparison.Ordinal));
            if (known == false)
            {
                throw new MuteListException("MuteListEntryNotApplied");
            }

            await Objects.SendAsync(MessageId.RemoveMuteListEntry, SimMessages.RemoveMuteListEntry(_login!.Agent, _login.Session, Guid.Empty, name), token).ConfigureAwait(false);
            _appliedNameMutes.TryRemove(name, out _);
            _serverMutes = _serverMutes.Where(entry => !(entry.Id == Guid.Empty && string.Equals(entry.Name, name, StringComparison.Ordinal)))
                .ToArray();
            CacheCurrentMutes();
            _events.TryWrite(new MuteListEntryRemovedEvent(Guid.Empty));
        }

        /// <summary>
        /// Partial unmute matching LLMuteList::remove(mute, flags): the flags become allowed again, the updated entry
        /// is resent while any channel remains muted, and the entry is removed once all flags are restored.
        /// </summary>
        public async Task RemoveMuteFlagsAsync(ObjectMuteEntry entry, uint flags, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(entry);
            if ((flags & ~ObjectMuteFlags.All) != 0)
            {
                throw new MuteListException("MuteListFlagsInvalid");
            }

            var existing = entry.Type == ObjectMuteType.ByName || entry.Id == Guid.Empty
                ? (_appliedNameMutes.TryGetValue(entry.Name, out var appliedName) == true ? appliedName
                    : _serverMutes.FirstOrDefault(mute => mute.Id == Guid.Empty && string.Equals(mute.Name, entry.Name, StringComparison.Ordinal)))
                : (_appliedMutes.TryGetValue(entry.Id, out var applied) == true ? applied
                    : _serverMutes.FirstOrDefault(mute => mute.Id == entry.Id && mute.Type != ObjectMuteType.ByName));
            if (existing is null)
            {
                throw new MuteListException("MuteListEntryNotApplied");
            }

            var combined = flags == 0 ? ObjectMuteFlags.All : existing.Flags | flags;
            if (combined == ObjectMuteFlags.All)
            {
                if (existing.Id == Guid.Empty)
                {
                    await RemoveMuteByNameAsync(existing.Name, token).ConfigureAwait(false);
                }
                else
                {
                    await RemoveMuteAsync(existing.Id, existing.Name, token).ConfigureAwait(false);
                }

                return;
            }

            var updated = existing with { Flags = combined };
            await Objects.SendAsync(
                MessageId.UpdateMuteListEntry,
                SimMessages.UpdateMuteListEntry(_login!.Agent, _login.Session, updated.Id, updated.Name, (int)updated.Type, updated.Flags),
                token).ConfigureAwait(false);
            if (updated.Type == ObjectMuteType.ByName)
            {
                _appliedNameMutes[updated.Name] = updated;
            }
            else
            {
                _appliedMutes[updated.Id] = updated;
            }

            ReplaceServerMute(updated);
            CacheCurrentMutes();
            _events.TryWrite(new MuteListEntryUpdatedEvent(updated));
        }

        /// <summary>
        /// The viewer removes an agent-id mute when an IM of the heard dialog types is sent to that agent
        /// (llimview.cpp:2090-2107). This is the synchronous actor-path form.
        /// </summary>
        internal void AutoRemoveMuteOnIm(Guid agentId, LoginData login)
        {
            if (agentId == Guid.Empty)
            {
                return;
            }

            var server = _serverMutes.FirstOrDefault(mute => mute.Id == agentId && mute.Type != ObjectMuteType.ByName);
            _appliedMutes.TryRemove(agentId, out var applied);
            if (server is null && applied is null)
            {
                return;
            }

            _serverMutes = _serverMutes.Where(mute => mute.Id != agentId).ToArray();
            var name = server?.Name ?? applied?.Name ?? string.Empty;
            _ = _circuit.Send(MessageId.RemoveMuteListEntry, SimMessages.RemoveMuteListEntry(login.Agent, login.Session, agentId, name), true, false, Now);
            CacheCurrentMutes();
            _events.TryWrite(new MuteListEntryRemovedEvent(agentId));
            _events.TryWrite(new MuteListAutoRemovedEvent(agentId, MuteAutoRemoval.InstantMessage, name));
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

            await Objects.SendAsync(MessageId.RemoveMuteListEntry, SimMessages.RemoveMuteListEntry(_login!.Agent, _login.Session, id, name), token).ConfigureAwait(false);
            _appliedMutes.TryRemove(id, out _);
            _serverMutes = _serverMutes.Where(entry => entry.Id != id).ToArray();
            CacheCurrentMutes();
            _events.TryWrite(new MuteListEntryRemovedEvent(id));
        }

        /// <summary>
        /// LLMuteList::autoRemove for money (llfloaterpay.cpp:599, llselectmgr.cpp:6183) and inventory given
        /// (llgiveinventory.cpp:423, 585). Does nothing for someone who is not muted.
        /// </summary>
        private async Task AutoRemoveMuteAsync(Guid ownerId, MuteAutoRemoval reason)
        {
            if (ownerId == Guid.Empty)
            {
                return;
            }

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

            CacheCurrentMutes();
            var name = server?.Name ?? applied?.Name ?? string.Empty;
            _events.TryWrite(new MuteListEntryRemovedEvent(ownerId));
            _events.TryWrite(new MuteListAutoRemovedEvent(ownerId, reason, name));
            if (_login is not { } login)
            {
                return;
            }

            try
            {
                await Objects.SendAsync(MessageId.RemoveMuteListEntry, SimMessages.RemoveMuteListEntry(login.Agent, login.Session, ownerId, name), CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception error) when (error is ObjectException or InvalidOperationException or OperationCanceledException)
            {
            }
        }

        private void ReplaceServerMute(ObjectMuteEntry entry)
        {
            bool Matches(ObjectMuteEntry mute)
                => entry.Id != Guid.Empty
                    ? mute.Id == entry.Id && mute.Type != ObjectMuteType.ByName
                    : mute.Id == Guid.Empty && string.Equals(mute.Name, entry.Name, StringComparison.Ordinal);

            // LLMuteList::add inserts a new entry into mMutes / mLegacyMutes (llmutelist.cpp:384-428), so the list a
            // Blocked panel shows gains it at once rather than after the next MuteListUpdate download.
            _serverMutes = _serverMutes.Any(Matches) == false
                ? [.. _serverMutes, entry]
                : _serverMutes.Select(mute => Matches(mute) ? entry : mute).ToArray();
        }

        private void ObserveMuteListNotifications(Packet packet, ulong regionHandle = 0)
        {
            switch (packet.Message)
            {
                case MessageId.MuteListUpdate when SimMessages.TryReadMuteListUpdate(packet.Body, out var agentId, out var fileName):
                    if (agentId != AgentId || string.IsNullOrWhiteSpace(fileName) == true)
                    {
                        return;
                    }

                    _events.TryWrite(new MuteListUpdateAvailableEvent(agentId, fileName));
                    // The advertised file download restarts the viewer's 30-second load window.
                    ScheduleMuteListTimeout();
                    _ = DownloadMuteListWithFallbackAsync(fileName, regionHandle);
                    break;
                case MessageId.UseCachedMuteList when SimMessages.TryReadUseCachedMuteList(packet.Body, out var cachedAgentId):
                    if (cachedAgentId != AgentId)
                    {
                        return;
                    }

                    // The list first: who waits for it looks at it as soon as it counts as known
                    var cached = LoadMuteCache();
                    if (cached is not null)
                    {
                        _serverMutes = cached;
                    }

                    SetMuteListSatisfied();
                    _events.TryWrite(new MuteListCachePreferredEvent(cachedAgentId));
                    _events.TryWrite(cached is not null ? new MuteListCacheLoadedEvent(cached) : new MuteListCacheMissingEvent());

                    break;
            }
        }

        /// <summary>Downloads and parses the stored mute list the simulator advertised.</summary>
        public Task<IReadOnlyList<ObjectMuteEntry>> DownloadMuteListAsync(string fileName, CancellationToken token = default)
        {
            return DownloadMuteListCoreAsync(fileName, 0, token);
        }

        private async Task<IReadOnlyList<ObjectMuteEntry>> DownloadMuteListCoreAsync(string fileName, ulong regionHandle, CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
            // LLDir::getScrubbedFileName keeps the offered file in the cache directory, and the viewer asks the
            // simulator that sent MuteListUpdate to delete the temporary copy after downloading it.
            var bytes = await RequestFileAsync(ScrubXferFileName(fileName), XferPath.Cache, token, deleteOnCompletion: true, regionHandle)
                .ConfigureAwait(false);
            var entries = ParseMuteList(bytes);
            _serverMutes = entries;
            SetMuteListSatisfied();
            // The viewer caches the downloaded list under the per-account name; the offered file is temporary.
            SaveMuteCache(entries);
            _events.TryWrite(new MuteListDownloadedEvent(entries));
            return entries;
        }

        /// <summary>
        /// LLDir::getScrubbedFileName equivalent for a server-offered name: drop directory components and replace
        /// characters that cannot appear in a cache file name.
        /// </summary>
        private static string ScrubXferFileName(string fileName)
        {
            var name = Path.GetFileName(fileName.Replace('\\', '/'));
            if (string.IsNullOrEmpty(name) == true)
            {
                return fileName;
            }

            var invalid = Path.GetInvalidFileNameChars();
            return new string(name.Select(character => invalid.Contains(character) ? '_' : character).ToArray());
        }

        /// <summary>The per-account cache file the viewer names <c>&lt;agent id&gt;.cached_mute</c>.</summary>
        private string? MuteCachePath()
        {
            var directory = _services.MuteCacheDirectory;
            return string.IsNullOrWhiteSpace(directory) == false
                ? Path.Combine(directory, AgentId.ToString("D") + ".cached_mute")
                : null;
        }

        private uint ReadMuteCacheCrc()
        {
            var path = MuteCachePath();
            if (path is null)
            {
                return 0;
            }

            try
            {
                return File.Exists(path) == true ? Crc32(File.ReadAllBytes(path)) : 0;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return 0;
            }
        }

        private IReadOnlyList<ObjectMuteEntry>? LoadMuteCache()
        {
            var path = MuteCachePath();
            if (path is null)
            {
                return null;
            }

            try
            {
                return File.Exists(path) == true ? ParseMuteList(File.ReadAllBytes(path)) : null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        private void CacheCurrentMutes()
        {
            var entries = _serverMutes
                .Concat(_appliedMutes.Values.Where(applied => _serverMutes.All(server => server.Id != applied.Id)))
                .ToArray();
            SaveMuteCache(entries);
        }

        private void SaveMuteCache(IReadOnlyList<ObjectMuteEntry> entries)
        {
            var path = MuteCachePath();
            if (path is null)
            {
                return;
            }

            try
            {
                var directory = Path.GetDirectoryName(path);
                if (string.IsNullOrEmpty(directory) == false)
                {
                    Directory.CreateDirectory(directory);
                }

                File.WriteAllText(path, FormatMuteList(entries), new System.Text.UTF8Encoding(false));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }

        /// <summary>The mute file as LLMuteList::saveToFile writes it.</summary>
        internal static string FormatMuteList(IReadOnlyList<ObjectMuteEntry> entries)
        {
            // Same line format as LLMuteList::saveToFile: legacy by-name entries carry a null id and no
            // flags field ("0 0000... Name|"), regular entries carry "type uuid name|flags". The order is
            // the viewer's and the server's: legacy mutes by upper-case name, then regular mutes by the
            // raw big-endian UUID bytes (LLUUID::operator<), so the cache file stays byte-identical to the
            // server copy and its CRC keeps matching.
            var text = new System.Text.StringBuilder();
            var legacy = entries.Where(entry => entry.Type == ObjectMuteType.ByName || entry.Id == Guid.Empty)
                .Where(entry => entry.Type != ObjectMuteType.External)
                .OrderBy(entry => entry.Name.ToUpperInvariant(), StringComparer.Ordinal);
            foreach (var entry in legacy)
            {
                text.Append((int)ObjectMuteType.ByName).Append(' ').Append(Guid.Empty.ToString("D")).Append(' ').Append(entry.Name).Append("|\n");
            }

            var regular = entries.Where(entry => entry.Type != ObjectMuteType.ByName && entry.Id != Guid.Empty)
                .Where(entry => entry.Type != ObjectMuteType.External)
                .OrderBy(entry => entry.Id.ToString("N"), StringComparer.Ordinal);
            foreach (var entry in regular)
            {
                text.Append((int)entry.Type).Append(' ').Append(entry.Id.ToString("D")).Append(' ').Append(entry.Name)
                    .Append('|').Append(entry.Flags).Append('\n');
            }
            return text.ToString();
        }

        /// <summary>LLCRC (standard reflected CRC-32) over the cache file bytes, matching the viewer's MuteCRC.</summary>
        internal static uint Crc32(ReadOnlySpan<byte> bytes)
        {
            var crc = 0xFFFFFFFFu;
            foreach (var value in bytes)
            {
                crc ^= value;
                for (var bit = 0; bit < 8; bit++)
                {
                    crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
                }
            }

            return ~crc;
        }

        private async Task DownloadMuteListWithFallbackAsync(string fileName, ulong regionHandle)
        {
            try
            {
                await DownloadMuteListCoreAsync(fileName, regionHandle, _stopToken).ConfigureAwait(false);
            }
            catch (XferException)
            {
                // LLMuteList::onFileMuteList falls back to the per-account cache when the transfer fails.
                ApplyMuteCacheFallback();
            }
            catch (OperationCanceledException)
            {
                // The server offers the file without a failure reply of its own; a canceled session has nothing to load.
            }
        }

        /// <summary>Loads the per-account cache after a failed transfer and publishes the same events as UseCachedMuteList.</summary>
        private IReadOnlyList<ObjectMuteEntry> ApplyMuteCacheFallback()
        {
            var cached = LoadMuteCache();
            _serverMutes = cached ?? [];
            SetMuteListSatisfied();
            if (cached is not null)
            {
                _events.TryWrite(new MuteListCacheLoadedEvent(cached));
                return cached;
            }

            _events.TryWrite(new MuteListCacheMissingEvent());
            return Array.Empty<ObjectMuteEntry>();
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

                // The last one: an object's name may have a bar in it (the official sscanf cuts such a name short).
                var bar = line.LastIndexOf('|');
                if (bar < 0)
                {
                    continue;
                }

                var head = line[..bar].Trim();
                var flagsText = line[(bar + 1)..].Trim();
                var parts = head.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                // LLMuteList::saveToFile omits the flags field for legacy by-name mutes ("0 <null> Name|");
                // sscanf then leaves flags at 0, so an empty tail parses as zero rather than dropping the line.
                var flags = 0u;
                if (flagsText.Length > 0
                    && uint.TryParse(flagsText, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out flags) == false)
                {
                    continue;
                }

                if (parts.Length < 3
                    || int.TryParse(parts[0], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var type) == false
                    || Guid.TryParse(parts[1], out var id) == false)
                {
                    continue;
                }

                entries.Add(new ObjectMuteEntry(id, parts[2], (ObjectMuteType)type, flags));
            }

            return entries.AsReadOnly();
        }

        private void ValidateMuteEntry(ObjectMuteEntry entry)
        {
            if (entry.Type is < ObjectMuteType.ByName or > ObjectMuteType.External)
            {
                throw new MuteListException("MuteListTypeInvalid");
            }

            if ((entry.Flags & ~ObjectMuteFlags.All) != 0)
            {
                throw new MuteListException("MuteListFlagsInvalid");
            }

            if (entry.Type == ObjectMuteType.External)
            {
                throw new MuteListException("MuteListExternalUnsupported");
            }

            if (entry.Type == ObjectMuteType.ByName)
            {
                // LLMuteList::add requires a null uuid and a non-empty name for legacy by-name mutes.
                if (entry.Id != Guid.Empty)
                {
                    throw new MuteListException("MuteListByNameRequiresNullId");
                }

                if (string.IsNullOrEmpty(entry.Name) == true)
                {
                    throw new MuteListException("MuteListByNameRequiresName");
                }
            }
            else
            {
                ArgumentOutOfRangeException.ThrowIfEqual(entry.Id, Guid.Empty);
            }

            // LLMuteList::add refuses self, text-chat Lindens and a full list (llmutelist.cpp:341-368).
            if (entry.Type == ObjectMuteType.Agent)
            {
                if (entry.Id == AgentId)
                {
                    throw new MuteListException("MuteListSelfUnsupported");
                }

                if (LindenNames.IsLinden(entry.Name) == true && (entry.Flags == 0 || (entry.Flags & ObjectMuteFlags.DontMuteTextChat) != 0))
                {
                    throw new MuteListException("MuteListLindenUnsupported");
                }
            }

            var known = _serverMutes.Count
                + _appliedMutes.Keys.Count(id => _serverMutes.All(mute => mute.Id != id))
                + _appliedNameMutes.Keys.Count(name => _serverMutes.All(mute =>
                    mute.Id != Guid.Empty || string.Equals(mute.Name, name, StringComparison.Ordinal) == false));
            if (known >= MuteListLimit)
            {
                throw new MuteListException("MuteListLimitReached");
            }
        }

        private const int MuteListLimit = 1000;
    }
}
