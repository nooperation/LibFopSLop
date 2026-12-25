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
        private readonly Dictionary<Guid, TaskCompletionSource<ObjectInventorySnapshot>> _legacyTaskInventoryRequests = [];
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

        internal Task<ObjectInventorySnapshot> ReadObjectInventoryAsync(Guid objectId, CancellationToken token)
        {
            return ReadObjectInventoryAsync(objectId, token, 0);
        }

        private async Task<ObjectInventorySnapshot> ReadObjectInventoryAsync(Guid objectId, CancellationToken token, int staleRetries)
        {
            // The viewer reads a task's inventory through the owning region's RequestTaskInventory
            // (obj->mRegionp->getCapability("RequestTaskInventory"), llviewerobject.cpp:3071,3135). A
            // neighbour object whose region has no grants yet falls back to the UDP request on that
            // region's own circuit, exactly like the viewer's empty-capability path.
            if (TryGetObjectRegionCapabilities(objectId, out var inventoryGrants) == false
                || inventoryGrants.Contains("RequestTaskInventory") == false)
            {
                return await ReadLegacyObjectInventoryAsync(objectId, token).ConfigureAwait(false);
            }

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

            var reply = await SendObjectCapabilityAsync(objectId, "RequestTaskInventory", HttpMethod.Get, token, null, null, resource, throwOnHttpFailure: false).ConfigureAwait(false);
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
        /// Legacy task-inventory read when RequestTaskInventory is not granted: send RequestTaskInventory and wait
        /// for the ReplyTaskInventory announcement plus the xfer file (llviewerobject.cpp:3061-3089,3357-3468).
        /// </summary>
        private async Task<ObjectInventorySnapshot> ReadLegacyObjectInventoryAsync(Guid objectId, CancellationToken token)
        {
            var state = Objects.GetStateSnapshot(objectId);
            var completion = new TaskCompletionSource<ObjectInventorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_taskInventoryGate)
            {
                if (_legacyTaskInventoryRequests.ContainsKey(objectId) == true)
                {
                    throw new InvalidOperationException("A legacy task-inventory read is already pending for this object.");
                }

                _legacyTaskInventoryRequests[objectId] = completion;
            }

            try
            {
                await SendLegacyTaskInventoryRequestAsync(objectId, state.LocalId, token).ConfigureAwait(false);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
                try
                {
                    return await completion.Task.WaitAsync(stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
                {
                    throw new ObjectException("TaskInventoryReadTimeout", objectId);
                }
            }
            finally
            {
                lock (_taskInventoryGate)
                {
                    if (_legacyTaskInventoryRequests.TryGetValue(objectId, out var current) == true && ReferenceEquals(current, completion) == true)
                    {
                        _legacyTaskInventoryRequests.Remove(objectId);
                    }
                }
            }
        }

        private Task SendLegacyTaskInventoryRequestAsync(Guid objectId, uint localId, CancellationToken token)
        {
            var login = _login ?? throw new InvalidOperationException("Task-inventory reads require a ready session.");
            return QueueObjectPacketToRegionAsync(objectId, MessageId.RequestTaskInventory, SimMessages.RequestTaskInventory(login.Agent, login.Session, localId), token);
        }

        /// <summary>
        /// ReplyTaskInventory carries only a serial when the capability is available; the viewer ignores the legacy
        /// xfer payload and refetches the inventory over HTTP (llviewerobject.cpp:3363-3389). Without the capability,
        /// the legacy serial checks run and the filename is downloaded by xfer (llviewerobject.cpp:3389-3468).
        /// </summary>
        private void ObserveReplyTaskInventory(Packet packet)
        {
            if (SimMessages.TryReadReplyTaskInventory(packet.Body, out var reply) == false
                || Objects.TryGetObserved(reply.TaskId, out _) == false)
            {
                return;
            }

            if (GetRegionContext().Grants.Contains("RequestTaskInventory") == false)
            {
                _ = Task.Run(() => HandleLegacyTaskInventoryReplyAsync(reply));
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

        private async Task HandleLegacyTaskInventoryReplyAsync(SimReplyTaskInventory reply)
        {
            TaskCompletionSource<ObjectInventorySnapshot>? pending;
            try
            {
                ObjectInventorySnapshot? cached;
                short expected;
                lock (_taskInventoryGate)
                {
                    _taskInventoryCache.TryGetValue(reply.TaskId, out cached);
                    expected = _taskInventoryExpectedSerials.GetValueOrDefault(reply.TaskId);
                    _legacyTaskInventoryRequests.TryGetValue(reply.TaskId, out pending);
                }

                var cachedSerial = cached?.Serial ?? 0;
                if (reply.Serial == cachedSerial && reply.Serial < expected)
                {
                    // Loop protection: the same serial arrived twice; resend after five seconds using the
                    // server's value as expected (llviewerobject.cpp:3389-3400).
                    lock (_taskInventoryGate)
                    {
                        _taskInventoryExpectedSerials[reply.TaskId] = reply.Serial;
                    }

                    await ReRequestLegacyTaskInventoryAsync(reply.TaskId, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                    return;
                }

                if (reply.Serial < expected)
                {
                    // Out-of-date announcement: record the server serial and retry after one second.
                    lock (_taskInventoryGate)
                    {
                        _taskInventoryExpectedSerials[reply.TaskId] = reply.Serial;
                    }

                    await ReRequestLegacyTaskInventoryAsync(reply.TaskId, TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                    return;
                }

                ObjectInventorySnapshot snapshot;
                var fileName = ScrubXferFileName(reply.Filename);
                if (string.IsNullOrEmpty(fileName) == true)
                {
                    snapshot = new ObjectInventorySnapshot(reply.TaskId, reply.Serial, Array.Empty<ObjectInventoryItem>());
                }
                else
                {
                    var bytes = await RequestFileAsync(fileName, XferPath.Cache, _stopToken, deleteOnCompletion: true, Objects.GetStateSnapshot(reply.TaskId).RegionHandle).ConfigureAwait(false);
                    snapshot = LegacyTaskInventory.Parse(Encoding.UTF8.GetString(bytes), reply.TaskId, reply.Serial);
                }

                lock (_taskInventoryGate)
                {
                    if (_taskInventoryCache.TryGetValue(reply.TaskId, out var current) == true && reply.Serial < current.Serial)
                    {
                        return;
                    }

                    _taskInventoryCache[reply.TaskId] = snapshot;
                    _taskInventoryExpectedSerials[reply.TaskId] = reply.Serial;
                    _legacyTaskInventoryRequests.Remove(reply.TaskId, out pending);
                }

                pending?.TrySetResult(snapshot);
                if (pending is null)
                {
                    _events.TryWrite(new ObjectInventoryChangedEvent(reply.TaskId, snapshot, "ReplyTaskInventory"));
                }
            }
            catch (Exception error) when (error is XferException or FormatException or ObjectException
                or InvalidOperationException or OperationCanceledException)
            {
                lock (_taskInventoryGate)
                {
                    _legacyTaskInventoryRequests.Remove(reply.TaskId, out pending);
                }

                pending?.TrySetException(error);
            }
        }

        private async Task ReRequestLegacyTaskInventoryAsync(Guid objectId, TimeSpan delay)
        {
            try
            {
                await Task.Delay(delay, _services.Time, _stopToken).ConfigureAwait(false);
                if (Objects.TryGetObserved(objectId, out _) == false)
                {
                    return;
                }

                var state = Objects.GetStateSnapshot(objectId);
                await SendLegacyTaskInventoryRequestAsync(objectId, state.LocalId, _stopToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is ObjectException or InvalidOperationException or OperationCanceledException)
            {
            }
        }

        public Task<ObjectInventoryItem> CreateObjectScriptAsync(Guid objectId, string name, string description, bool enabled, CancellationToken token)
        {
            return CreateObjectScriptAsync(objectId, name, description, enabled, ScriptLanguage.Lsl, null, token);
        }

        public Task<ObjectInventoryItem> CreateObjectScriptAsync(Guid objectId, string name, string description, bool enabled, ScriptLanguage language, Guid? templateItemId, CancellationToken token)
        {
            return Objects.RunInventoryMutationAsync(objectId, "CreateScript", ct => CreateObjectScriptCoreAsync(objectId, name, description, enabled, language, templateItemId, ct), token);
        }

        /// <summary>
        /// Reads a CreateTaskInventoryItem reply the way createInventoryItemCoro does (llviewerobject.cpp:2928-2933):
        /// success is <c>result["success"].asBoolean()</c>, so a missing, empty or unparsable reply is a rejection.
        /// The rejection carries the server message, or the status and start of the raw body when there is none.
        /// </summary>
        internal static Guid? ReadTaskInventoryCreation(CapabilityResponse reply, Guid objectId, string rejectedCode)
        {
            LlsdXml.Map? response = null;
            try
            {
                response = reply.ReadLlsdXml() as LlsdXml.Map;
            }
            catch (GridException)
            {
            }

            if (LlsdAsBoolean(response is null ? null : InventoryAis.Field(response, "success")) == false)
            {
                var message = response is null ? null : InventoryAis.Field(response, "message") as LlsdXml.Scalar<string>;
                var text = reply.ReadText();
                throw new ObjectException(rejectedCode, objectId)
                {
                    Detail = string.IsNullOrEmpty(message?.Data)
                        ? $"HTTP {reply.Status}: {(text.Length > 300 ? text[..300] : text)}"
                        : message.Data,
                };
            }

            // createInventoryItemCoro never reads item_id; it re-requests the task inventory. Simulators answer with
            // a null item_id, so an empty or missing id leaves the caller to find the new row by diffing.
            return InventoryAis.TryId(InventoryAis.Field(response!, "item_id"), out var itemId) && itemId != Guid.Empty
                ? itemId
                : null;
        }

        /// <summary>
        /// Whether a new task-inventory row is the item a create call asked for. The simulator makes names unique within
        /// the task by appending " N" ("New Script 1") and may store an empty description, so neither is matched exactly;
        /// the official viewer never matches at all and simply re-reads the inventory (llviewerobject.cpp:2935-2944).
        /// </summary>
        internal static bool IsCreatedTaskItem(InventoryItem item, string name, string description)
        {
            var named = item.Name == name
                || (item.Name.Length > name.Length + 1
                    && item.Name.StartsWith(name, StringComparison.Ordinal)
                    && item.Name[name.Length] == ' '
                    && item.Name.AsSpan(name.Length + 1).IndexOfAnyExceptInRange('0', '9') < 0);
            return named && (item.Description == description || item.Description.Length == 0);
        }

        /// <summary>LLSD asBoolean (llsd.cpp:249-315): integers and reals are true when non-zero, strings when non-empty.</summary>
        internal static bool LlsdAsBoolean(LlsdXml.Value? value) => value switch
        {
            LlsdXml.Scalar<bool> boolean => boolean.Data,
            LlsdXml.Scalar<int> integer => integer.Data != 0,
            LlsdXml.Scalar<double> real => double.IsNaN(real.Data) == false && real.Data != 0,
            LlsdXml.Scalar<string> text => text.Data.Length > 0,
            _ => false,
        };

        private async Task<ObjectInventoryItem> CreateObjectScriptCoreAsync(
            Guid objectId,
            string name,
            string description,
            bool enabled,
            ScriptLanguage language,
            Guid? templateItemId,
            CancellationToken token)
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
            // The viewer resolves CreateTaskInventoryItem from the object's own region (llviewerobject.cpp's
            // getRegion()->getCapability), so a neighbour object uses that child seed; when the region has no
            // grants yet the legacy RezScript path below already targets the object's circuit.
            if (TryGetObjectRegionCapabilities(objectId, out var objectGrants) == true
                && objectGrants.Contains("CreateTaskInventoryItem") == true)
            {
                var body = Encoding.UTF8.GetBytes(LlsdXml.Write(request));
                var reply = await SendObjectCapabilityAsync(
                    objectId,
                    "CreateTaskInventoryItem",
                    HttpMethod.Post,
                    token,
                    body,
                    LlsdXml.MediaType,
                    null,
                    regionUnavailable: () => new ObjectException("ObjectScriptCreationRegionCapabilitiesUnavailable", objectId)).ConfigureAwait(false);
                expectedId = ReadTaskInventoryCreation(reply, objectId, "ObjectScriptCreationRejected");
            }
            else
            {
                var state = await Objects.GetStateAsync(objectId, token).ConfigureAwait(false);
                var creationDate = checked((int)_services.Time.GetUtcNow().ToUnixTimeSeconds());
                var body = SimMessages.RezScript(
                    _login!.Agent,
                    _login.Session,
                    objectId,
                    _activeGroup?.GroupId ?? Guid.Empty,
                    state.LocalId,
                    name,
                    description,
                    enabled,
                    creationDate,
                    subtype,
                    templateItemId ?? Guid.Empty);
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
                        && IsCreatedTaskItem(item.Details.Item, name, description)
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
