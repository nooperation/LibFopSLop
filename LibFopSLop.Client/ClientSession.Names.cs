using System.Collections.Concurrent;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>An agent name resolved through the legacy name cache (UUIDNameReply).</summary>
    public sealed record CachedAgentName(Guid AgentId, string FirstName, string LastName)
    {
        public string FullName => new SimAgentName(AgentId, FirstName, LastName).FullName;

        internal static CachedAgentName FromReply(SimAgentName row)
        {
            var (first, last) = row.Normalized;
            return new CachedAgentName(row.Id, first, last);
        }
    }

    /// <summary>How many names are known, and when that of one resident came from the grid.</summary>
    public sealed record NameCacheState(int Agents, int Groups, int DisplayNames, DateTimeOffset? HeardAt);

    /// <summary>A group name resolved through the legacy name cache (UUIDGroupNameReply).</summary>
    public sealed record CachedGroupName(Guid GroupId, string Name);

    /// <summary>Published when one UUIDNameReply resolves agent names.</summary>
    public sealed record AgentNamesResolvedEvent(IReadOnlyList<CachedAgentName> Names) : ClientEvent;

    /// <summary>Published when one UUIDGroupNameReply resolves group names.</summary>
    public sealed record GroupNamesResolvedEvent(IReadOnlyList<CachedGroupName> Names) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private readonly NameCache _nameCache;
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource<bool>> _pendingAgentNames = new();
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource<bool>> _pendingGroupNames = new();

        internal NameCacheState DescribeNameCache(Guid agentId) =>
            new(_nameCache.AgentCount, _nameCache.GroupCount, _nameCache.DisplayNameCount, _nameCache.HeardAt(agentId));

        internal CachedAgentName? FindAgentName(Guid agentId)
        {
            return _nameCache.FindAgent(agentId);
        }

        internal CachedGroupName? FindGroupName(Guid groupId)
        {
            return _nameCache.FindGroup(groupId);
        }

        /// <summary>
        /// Resolves agent names through UUIDNameRequest, which the viewer's <c>LLCacheName</c> uses for every name it does
        /// not already have. Cached ids are answered without touching the wire; the rest are requested in viewer-sized batches.
        /// Ids that get no answer are left out; it fails when none gets one.
        /// </summary>
        internal async Task<IReadOnlyList<CachedAgentName>> ResolveAgentNamesAsync(IReadOnlyList<Guid> agentIds, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(agentIds);
            var unique = Distinct(agentIds);
            var missing = unique.Where(id => _nameCache.FindAgent(id) is null).ToArray();
            if (missing.Length > 0)
            {
                await RequestNamesAsync(MessageId.UUIDNameRequest, missing, _pendingAgentNames, token).ConfigureAwait(false);
            }

            return Found(unique, _nameCache.FindAgent);
        }

        /// <summary>Resolves group names through UUIDGroupNameRequest.</summary>
        internal async Task<IReadOnlyList<CachedGroupName>> ResolveGroupNamesAsync(IReadOnlyList<Guid> groupIds, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(groupIds);
            var unique = Distinct(groupIds);
            var missing = unique.Where(id => _nameCache.FindGroup(id) is null).ToArray();
            if (missing.Length > 0)
            {
                await RequestNamesAsync(MessageId.UUIDGroupNameRequest, missing, _pendingGroupNames, token).ConfigureAwait(false);
            }

            return Found(unique, _nameCache.FindGroup);
        }

        private static T[] Found<T>(Guid[] ids, Func<Guid, T?> find)
            where T : class
        {
            var found = ids.Select(find).OfType<T>().ToArray();
            return found.Length > 0 ? found : throw new RegionException("NameResolutionTimeout");
        }

        private static Guid[] Distinct(IReadOnlyList<Guid> ids)
        {
            if (ids.Count == 0)
            {
                throw new ArgumentException("At least one id is required.", nameof(ids));
            }

            var unique = new List<Guid>(ids.Count);
            var seen = new HashSet<Guid>();
            foreach (var id in ids)
            {
                if (id == Guid.Empty)
                {
                    throw new ArgumentException("Empty ids cannot be resolved.", nameof(ids));
                }

                if (seen.Add(id) == true)
                {
                    unique.Add(id);
                }
            }

            return unique.ToArray();
        }

        private async Task RequestNamesAsync(MessageId kind, Guid[] ids, ConcurrentDictionary<Guid, TaskCompletionSource<bool>> pending, CancellationToken token)
        {
            var waiting = new List<Task>(ids.Length);
            foreach (var id in ids)
            {
                var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (pending.TryAdd(id, completion) == true)
                {
                    waiting.Add(completion.Task);
                }
                else
                {
                    waiting.Add(pending[id].Task);
                }
            }

            try
            {
                var context = GetRegionContext();
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
                for (var offset = 0; offset < ids.Length; offset += SimMessages.MaximumNameBlockIds)
                {
                    var batch = ids.AsSpan(offset, Math.Min(SimMessages.MaximumNameBlockIds, ids.Length - offset)).ToArray();
                    var body = kind == MessageId.UUIDNameRequest
                        ? SimMessages.UUIDNameRequest(batch)
                        : SimMessages.UUIDGroupNameRequest(batch);
                    await SendRawAsync(kind, body, true, false, linked.Token).ConfigureAwait(false);
                }

                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(linked.Token, deadline.Token);
                try
                {
                    await Task.WhenAll(waiting).WaitAsync(stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && linked.IsCancellationRequested == false)
                {
                    // The caller takes what there is
                }
            }
            finally
            {
                foreach (var id in ids)
                {
                    pending.TryRemove(id, out _);
                }
            }
        }

        private void ObserveAgentNames(Packet packet)
        {
            if (SimMessages.TryReadUUIDNameReply(packet.Body, out var names) == false)
            {
                return;
            }

            var resolved = new List<CachedAgentName>(names.Count);
            foreach (var row in names)
            {
                var name = CachedAgentName.FromReply(row);
                _nameCache.Add(name);
                resolved.Add(name);
                if (_pendingAgentNames.TryRemove(row.Id, out var waiting) == true)
                {
                    waiting.TrySetResult(true);
                }
            }

            if (resolved.Count > 0)
            {
                _events.TryWrite(new AgentNamesResolvedEvent(resolved.ToArray()));
            }
        }

        private void ObserveGroupNames(Packet packet)
        {
            if (SimMessages.TryReadUUIDGroupNameReply(packet.Body, out var names) == false)
            {
                return;
            }

            var resolved = new List<CachedGroupName>(names.Count);
            foreach (var row in names)
            {
                var name = new CachedGroupName(row.Id, row.Name);
                _nameCache.Add(name);
                resolved.Add(name);
                if (_pendingGroupNames.TryRemove(row.Id, out var waiting) == true)
                {
                    waiting.TrySetResult(true);
                }
            }

            if (resolved.Count > 0)
            {
                _events.TryWrite(new GroupNamesResolvedEvent(resolved.ToArray()));
            }
        }
    }
}
