using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record ObjectScriptResetRequestedEvent(Guid ObjectId, Guid ItemId) : ClientEvent;

    internal sealed partial class ClientSession
    {
        public Task<ObjectScriptState> SetObjectScriptRunningAsync(Guid objectId, Guid itemId, bool running, CancellationToken token)
        {
            return Objects.RunInventoryMutationAsync(objectId, "SetScriptRunning", ct => SetObjectScriptRunningCoreAsync(objectId, itemId, running, ct), token);
        }

        public Task RequestObjectScriptResetAsync(Guid objectId, Guid itemId, CancellationToken token)
        {
            return Objects.RunInventoryMutationAsync(objectId, "ResetScript", async ct =>
            {
                await EnsureObjectScriptEditableAsync(objectId, itemId, ct).ConfigureAwait(false);
                var login = _login!;
                await QueueObjectPacketToRegionAsync(objectId, MessageId.ScriptReset, SimMessages.ScriptReset(login.Agent, login.Session, objectId, itemId), ct).ConfigureAwait(false);
                _events.TryWrite(new ObjectScriptResetRequestedEvent(objectId, itemId));
                return true;
            }, token);
        }

        private async Task<ObjectScriptState> SetObjectScriptRunningCoreAsync(Guid objectId, Guid itemId, bool running, CancellationToken token)
        {
            if (GetRegionContext().Grants.Contains("EventQueueGet") == false)
            {
                throw new GridException(GridErrorCode.CapabilityNotGranted);
            }

            await EnsureObjectScriptEditableAsync(objectId, itemId, token).ConfigureAwait(false);
            var login = _login!;
            await QueueObjectPacketToRegionAsync(objectId, MessageId.SetScriptRunning, SimMessages.SetScriptRunning(login.Agent, login.Session, objectId, itemId, running), token).ConfigureAwait(false);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (true)
                {
                    var state = await GetObjectScriptStateAsync(objectId, itemId, stop.Token).ConfigureAwait(false);
                    if (state.Running == running)
                    {
                        return state;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(200), _services.Time, stop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new ObjectException("ObjectScriptRunningReadbackTimeout", objectId);
            }
        }

        private async Task<ObjectInventoryItem> EnsureObjectScriptEditableAsync(Guid objectId, Guid itemId, CancellationToken token, bool sourceOnly = false)
        {
            // LLLiveLSLEditor::loadAsset gates on the item's effective copy/modify permissions, not on ownership;
            // the item is reachable only through the object's task inventory, so its contents must be readable.
            await Objects.EnsureCanReadInventoryAsync(objectId, token).ConfigureAwait(false);
            var inventory = await ReadObjectInventoryAsync(objectId, token).ConfigureAwait(false);
            var item = inventory.Items.SingleOrDefault(entry => entry.Details.Item.Id == itemId);
            if (item is null || item.Details.Item.AssetType is not (10 or 11) || (sourceOnly == true && item.Details.Item.AssetType != 10))
            {
                throw new ObjectException("ObjectScriptNotEditable", objectId);
            }
            if (AllowsTaskItemPermission(item.Details, ObjectPermissionBits.Modify) == false)
            {
                throw new ObjectException("ObjectScriptNotModifiable", objectId);
            }

            return item;
        }
    }
}
