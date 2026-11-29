using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>
    /// Reports a task inventory the simulator asked us to re-read with ReplyTaskInventory while the
    /// RequestTaskInventory capability is granted.
    /// </summary>
    public sealed record ObjectInventoryChangedEvent(Guid ObjectId, ObjectInventorySnapshot Inventory, string Reason) : ClientEvent;

    /// <summary>Reports one RequestTaskInventory read: whether it carried a serial and whether the server answered 304.</summary>
    public sealed record ObjectInventoryReadEvent(Guid ObjectId, short Serial, bool Conditional, bool NotModified) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private readonly Dictionary<Guid, ObjectInventorySnapshot> _taskInventoryCache = [];
        private readonly Dictionary<Guid, short> _taskInventoryExpectedSerials = [];
        private readonly object _taskInventoryGate = new();

        /// <summary>Uses the last task-inventory read when one is cached, as the viewer's object inventory cache does.</summary>
        internal bool TryGetCachedTaskInventory(Guid objectId, out ObjectInventorySnapshot snapshot)
        {
            lock (_taskInventoryGate)
            {
                return _taskInventoryCache.TryGetValue(objectId, out snapshot!);
            }
        }

        public async Task<ObjectInventorySnapshot> GetObjectInventoryAsync(Guid objectId, CancellationToken token)
        {
            await Objects.EnsureCanReadInventoryAsync(objectId, token).ConfigureAwait(false);
            return await ReadObjectInventoryAsync(objectId, token).ConfigureAwait(false);
        }

        private Task<ObjectInventorySnapshot> ReadObjectInventoryAsync(Guid objectId, CancellationToken token)
        {
            return ReadObjectInventoryAsync(objectId, token, 0);
        }

        private async Task<ObjectInventorySnapshot> ReadObjectInventoryAsync(Guid objectId, CancellationToken token, int staleRetries)
        {
            ObjectInventorySnapshot? cached;
            short expected;
            lock (_taskInventoryGate)
            {
                _taskInventoryCache.TryGetValue(objectId, out cached);
                expected = _taskInventoryExpectedSerials.GetValueOrDefault(objectId);
            }

            // The viewer sends the serial it already holds so the server can answer 304 (llviewerobject.cpp:3135-3176).
            var resource = $"?task_id={objectId:D}";
            if (cached is not null)
            {
                resource += "&inventory_serial=" + cached.Serial;
            }

            var reply = await SendCapabilityAsync("RequestTaskInventory", HttpMethod.Get, token, null, null, resource,
                throwOnHttpFailure: false).ConfigureAwait(false);
            if (reply.Status == 304)
            {
                if (cached is null)
                {
                    throw new GridException(GridErrorCode.InvalidCapabilityResponse, reply.Status);
                }

                bool refetch;
                lock (_taskInventoryGate)
                {
                    refetch = cached.Serial < expected;
                    _taskInventoryExpectedSerials[objectId] = cached.Serial;
                }

                if (refetch == true && staleRetries < 2)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), _services.Time, token).ConfigureAwait(false);
                    return await ReadObjectInventoryAsync(objectId, token, staleRetries + 1).ConfigureAwait(false);
                }

                _events.TryWrite(new ObjectInventoryReadEvent(objectId, cached.Serial, Conditional: true, NotModified: true));
                return cached;
            }

            if (reply.Status is < 200 or > 299)
            {
                throw new GridException(GridErrorCode.HttpFailure, reply.Status);
            }

            var snapshot = ObjectInventory.Read(reply.ReadLlsdXml(), objectId);
            bool stale;
            lock (_taskInventoryGate)
            {
                stale = snapshot.Serial < expected;
                _taskInventoryExpectedSerials[objectId] = snapshot.Serial;
                _taskInventoryCache[objectId] = snapshot;
            }

            if (stale == true && staleRetries < 2)
            {
                // A response behind the expected serial may not include a mutation we issued; refetch once after
                // the viewer's five-second desync delay (llviewerobject.cpp:147,3157-3182).
                await Task.Delay(TimeSpan.FromSeconds(5), _services.Time, token).ConfigureAwait(false);
                return await ReadObjectInventoryAsync(objectId, token, staleRetries + 1).ConfigureAwait(false);
            }

            _events.TryWrite(new ObjectInventoryReadEvent(objectId, snapshot.Serial, Conditional: cached is not null, NotModified: false));
            return snapshot;
        }

        /// <summary>
        /// ReplyTaskInventory carries only a serial when the capability is available; the viewer ignores the legacy
        /// xfer payload and refetches the inventory over HTTP (llviewerobject.cpp:3363-3389).
        /// </summary>
        private void ObserveReplyTaskInventory(Packet packet)
        {
            if (SimMessages.TryReadReplyTaskInventory(packet.Body, out var reply) == false)
            {
                return;
            }

            if (Objects.TryGetObserved(reply.TaskId, out _) == false
                || GetRegionContext().Grants.Contains("RequestTaskInventory") == false)
            {
                return;
            }

            lock (_taskInventoryGate)
            {
                _taskInventoryExpectedSerials[reply.TaskId] = reply.Serial;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    var inventory = await ReadObjectInventoryAsync(reply.TaskId, _stopToken).ConfigureAwait(false);
                    _events.TryWrite(new ObjectInventoryChangedEvent(reply.TaskId, inventory, "ReplyTaskInventory"));
                }
                catch (OperationCanceledException)
                {
                }
                catch (GridException)
                {
                    // The object can be removed or the region can change while the refetch is in flight.
                }
            });
        }

        public Task<ObjectInventoryItem> CreateObjectScriptAsync(Guid objectId, string name, string description, bool enabled, CancellationToken token)
        {
            return CreateObjectScriptAsync(objectId, name, description, enabled, ScriptLanguage.Lsl, null, token);
        }

        public Task<ObjectInventoryItem> CreateObjectScriptAsync(Guid objectId, string name, string description, bool enabled,
            ScriptLanguage language, Guid? templateItemId, CancellationToken token)
        {
            return Objects.RunInventoryMutationAsync(objectId, "CreateScript",
                ct => CreateObjectScriptCoreAsync(objectId, name, description, enabled, language, templateItemId, ct), token);
        }

        private async Task<ObjectInventoryItem> CreateObjectScriptCoreAsync(Guid objectId, string name, string description, bool enabled,
            ScriptLanguage language, Guid? templateItemId, CancellationToken token)
        {
            var world = await Objects.EnsureCanModifyAsync(objectId, token).ConfigureAwait(false);
            var baseline = await ReadObjectInventoryAsync(objectId, token).ConfigureAwait(false);
            var existingIds = baseline.Items.Select(item => item.Details.Item.Id).ToHashSet();
            const int AllPermissions = 0x7fffffff;
            const int LslTextAssetType = 10;
            const int ScriptInventoryType = 10;
            var subtype = (int)language;
            var nextOwnerPermissions = ObjectPermissionBits.Move | ObjectPermissionBits.Modify | ObjectPermissionBits.Copy | ObjectPermissionBits.Transfer;
            var permissions = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["base"] = new LlsdXml.Scalar<int>(AllPermissions),
                ["owner"] = new LlsdXml.Scalar<int>(AllPermissions),
                ["everyone"] = new LlsdXml.Scalar<int>(0),
                ["group"] = new LlsdXml.Scalar<int>(0),
                ["next_owner"] = new LlsdXml.Scalar<int>((int)nextOwnerPermissions),
            });
            var parameters = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["enabled"] = new LlsdXml.Scalar<bool>(enabled),
                ["vm"] = new LlsdXml.Scalar<string>(language == ScriptLanguage.Lua ? "luau" : "mono"),
            });
            var request = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["object_id"] = new LlsdXml.Scalar<Guid>(objectId),
                ["inventory_type"] = new LlsdXml.Scalar<int>(ScriptInventoryType),
                ["asset_type"] = new LlsdXml.Scalar<int>(LslTextAssetType),
                ["sub_type"] = new LlsdXml.Scalar<int>(subtype),
                ["name"] = new LlsdXml.Scalar<string>(name),
                ["description"] = new LlsdXml.Scalar<string>(description),
                ["permissions"] = permissions,
                ["params"] = parameters,
            });
            Guid? expectedId = null;
            if (GetRegionContext().Grants.Contains("CreateTaskInventoryItem") == true)
            {
                var body = Encoding.UTF8.GetBytes(LlsdXml.Write(request));
                var reply = await SendCapabilityAsync("CreateTaskInventoryItem", HttpMethod.Post, token, body, LlsdXml.MediaType, null).ConfigureAwait(false);
                var response = InventoryAis.Map(reply.ReadLlsdXml());
                if (InventoryAis.Field(response, "success") is not LlsdXml.Scalar<bool> success)
                {
                    throw InventoryAis.Invalid();
                }
                if (success.Data == false)
                {
                    throw new ObjectException("ObjectScriptCreationRejected", objectId)
                    {
                        Detail = InventoryAis.Field(response, "message") is LlsdXml.Scalar<string> message ? message.Data : null,
                    };
                }

                expectedId = InventoryAis.Field(response, "item_id") is null ? null : InventoryAis.Id(response, "item_id");
            }
            else
            {
                var state = await Objects.GetStateAsync(objectId, token).ConfigureAwait(false);
                var creationDate = checked((int)_services.Time.GetUtcNow().ToUnixTimeSeconds());
                var body = SimMessages.RezScript(_login!.Agent, _login.Session, objectId, _activeGroup?.GroupId ?? Guid.Empty,
                    state.LocalId, name, description, enabled, creationDate, subtype, templateItemId ?? Guid.Empty);
                await QueueObjectPacketToRegionAsync(objectId, MessageId.RezScript, body, token).ConfigureAwait(false);
            }
            if (expectedId is { } returnedId && existingIds.Contains(returnedId) == true)
            {
                throw new ObjectException("ObjectScriptCreationReturnedExistingItem", objectId);
            }

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (true)
                {
                    var inventory = await ReadObjectInventoryAsync(objectId, stop.Token).ConfigureAwait(false);
                    var matches = inventory.Items.Where(item =>
                        existingIds.Contains(item.Details.Item.Id) == false
                        && (expectedId is null || item.Details.Item.Id == expectedId)
                        && item.Details.Item.Name == name
                        && item.Details.Item.Description == description
                        && item.Details.Item.AssetType == LslTextAssetType
                        && item.Details.Item.InventoryType == ScriptInventoryType
                        && (item.Details.OwnerId == _login!.Agent
                            || (world.Flags & ObjectFlags.GroupOwned) != 0 && item.Details.OwnerId == (_activeGroup?.GroupId ?? Guid.Empty))).ToArray();
                    if (matches.Length > 1)
                    {
                        throw new ObjectException("ObjectScriptCreationAmbiguous", objectId);
                    }
                    if (matches.Length == 1)
                    {
                        return matches[0];
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(200), _services.Time, stop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new ObjectException("ObjectScriptCreationReadbackTimeout", objectId);
            }
        }
    }
}
