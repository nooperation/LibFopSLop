using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        public async Task<ObjectInventorySnapshot> GetObjectInventoryAsync(Guid objectId, CancellationToken token)
        {
            await Objects.EnsureCanReadInventoryAsync(objectId, token).ConfigureAwait(false);
            return await ReadObjectInventoryAsync(objectId, token).ConfigureAwait(false);
        }

        private async Task<ObjectInventorySnapshot> ReadObjectInventoryAsync(Guid objectId, CancellationToken token)
        {
            var reply = await SendCapabilityAsync("RequestTaskInventory", HttpMethod.Get, token, null, null, $"?task_id={objectId:D}").ConfigureAwait(false);
            return ObjectInventory.Read(reply.ReadLlsdXml(), objectId);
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
                    throw new ObjectException("ObjectScriptCreationRejected", objectId);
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
