using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record ObjectScriptState(Guid ObjectId, Guid ItemId, bool Running, bool? Mono, bool? Luau, bool? LuauLanguage);
    public sealed record ObjectScriptStateEvent(ObjectScriptState State) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private readonly Lock _scriptStateGate = new();
        private readonly Dictionary<(Guid Object, Guid Item), TaskCompletionSource<ObjectScriptState>> _scriptStateRequests = [];

        public async Task<ObjectScriptState> GetObjectScriptStateAsync(Guid objectId, Guid itemId, CancellationToken token)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _stopToken);
            if (GetRegionContext().Grants.Contains("EventQueueGet") == false)
            {
                throw new GridException(GridErrorCode.CapabilityNotGranted);
            }

            // The viewer validates the object inventory item it already holds; only read the capability when this
            // client has not cached the task inventory yet.
            var inventory = TryGetCachedTaskInventory(objectId, out var cached) == true
                ? cached
                : await GetObjectInventoryAsync(objectId, linked.Token).ConfigureAwait(false);
            var script = inventory.Items.SingleOrDefault(item => item.Details.Item.Id == itemId);
            if (script is null || script.Details.Item.AssetType is not (10 or 11))
            {
                throw new ObjectException("ObjectScriptNotFound", objectId);
            }

            const uint CopyAndModify = (uint)(ObjectPermissionBits.Copy | ObjectPermissionBits.Modify);
            if ((script.Details.OwnerMask & CopyAndModify) != CopyAndModify)
            {
                throw new ObjectException("ObjectScriptNotCopyModify", objectId);
            }

            var pending = new TaskCompletionSource<ObjectScriptState>(TaskCreationOptions.RunContinuationsAsynchronously);
            var key = (objectId, itemId);
            lock (_scriptStateGate)
            {
                if (_scriptStateRequests.TryAdd(key, pending) == false)
                {
                    throw new ObjectException("ObjectScriptStateRequestPending", objectId);
                }
            }

            try
            {
                await QueueObjectPacketToRegionAsync(objectId, MessageId.GetScriptRunning, SimMessages.GetScriptRunning(objectId, itemId), linked.Token).ConfigureAwait(false);
                return await pending.Task.WaitAsync(TimeSpan.FromSeconds(20), _services.Time, linked.Token).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                throw new ObjectException("ObjectScriptStateTimeout", objectId);
            }
            finally
            {
                lock (_scriptStateGate)
                {
                    _scriptStateRequests.Remove(key);
                }
            }
        }

        private void ObserveObjectScriptState(SimulatorQueueMessage message)
        {
            if (message.Name != "ScriptRunningReply")
            {
                return;
            }

            ObjectScriptState state;
            try
            {
                var body = InventoryAis.Map(message.Body);
                if (InventoryAis.Field(body, "Script") is not LlsdXml.Array { Items.Count: 1 } blocks)
                {
                    throw InventoryAis.Invalid();
                }

                var block = InventoryAis.Map(blocks.Items[0]);
                var running = ScriptStateBoolean(block, "Running") ?? throw InventoryAis.Invalid();
                state = new ObjectScriptState(
                    InventoryAis.Id(block, "ObjectID"),
                    InventoryAis.Id(block, "ItemID"),
                    running,
                    ScriptStateBoolean(block, "Mono"),
                    ScriptStateBoolean(block, "Luau"),
                    ScriptStateBoolean(block, "LuauLanguage"));
            }
            catch (GridException)
            {
                _events.TryWrite(new EventQueueDiagnosticEvent("MalformedScriptRunningReply"));
                return;
            }

            lock (_scriptStateGate)
            {
                if (_scriptStateRequests.TryGetValue((state.ObjectId, state.ItemId), out var pending) == true)
                {
                    pending.TrySetResult(state);
                }
            }

            _events.TryWrite(new ObjectScriptStateEvent(state));
        }

        private static bool? ScriptStateBoolean(LlsdXml.Map map, string key) => InventoryAis.Field(map, key) switch
        {
            null or LlsdXml.Undefined => null,
            LlsdXml.Scalar<bool> boolean => boolean.Data,
            _ => throw InventoryAis.Invalid(),
        };
    }
}
