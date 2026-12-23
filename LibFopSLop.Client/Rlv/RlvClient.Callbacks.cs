using System.Numerics;
using LibFopSLop.Rlv;

namespace LibFopSLop.Client
{
    public sealed partial class RlvClient
    {
        private static readonly long SharedTreeLifetimeMilliseconds = 15_000;
        private static readonly long OutfitLifetimeMilliseconds = 2_000;
        private static readonly long SharedFolderScanIntervalMilliseconds = 60_000;

        private InventoryContents? _sharedTree;
        private long _sharedTreeAt;
        private InventoryContents? _outfit;
        private long _outfitAt;
        private long _sharedFolderScanAt;
        private Guid _sharedFolderId;
        private Dictionary<Guid, InventoryItem> _knownItems = [];

        private void InvalidateOutfit()
        {
            lock (_gate)
            {
                _outfitAt = 0;
            }
        }

        private async Task<Guid> FindSharedFolderAsync(ClientSession session, CancellationToken token)
        {
            var skeleton = session.GetInventorySkeleton(InventorySource.Personal);
            if (skeleton is null)
            {
                return Guid.Empty;
            }

            foreach (var folder in skeleton.Folders)
            {
                if (folder.ParentId == skeleton.RootId && string.Equals(folder.Name, RlvInventoryMapBuilder.SharedFolderName, StringComparison.Ordinal))
                {
                    return folder.Id;
                }
            }

            long scannedAt;
            Guid known;
            lock (_gate)
            {
                scannedAt = _sharedFolderScanAt;
                known = _sharedFolderId;
            }

            // The login skeleton does not learn of a folder made during the session, so look at the root now and then
            var now = Environment.TickCount64;
            if (scannedAt != 0 && now - scannedAt < SharedFolderScanIntervalMilliseconds)
            {
                return known;
            }

            var found = Guid.Empty;
            var root = await session.FetchInventoryFolderAsync(skeleton.RootId, InventorySource.Personal, token).ConfigureAwait(false);
            foreach (var folder in root.Folders)
            {
                if (folder.ParentId == skeleton.RootId && string.Equals(folder.Name, RlvInventoryMapBuilder.SharedFolderName, StringComparison.Ordinal))
                {
                    found = folder.Id;
                    break;
                }
            }

            lock (_gate)
            {
                _sharedFolderScanAt = now == 0 ? 1 : now;
                _sharedFolderId = found;
            }

            return found;
        }

        private async Task<InventoryContents?> GetSharedTreeAsync(ClientSession session, CancellationToken token)
        {
            var now = Environment.TickCount64;
            lock (_gate)
            {
                if (_sharedTreeAt != 0 && now - _sharedTreeAt < SharedTreeLifetimeMilliseconds)
                {
                    return _sharedTree;
                }
            }

            var id = await FindSharedFolderAsync(session, token).ConfigureAwait(false);
            var tree = id == Guid.Empty
                ? null
                : await session.FetchInventoryFolderAsync(id, InventorySource.Personal, 50, token).ConfigureAwait(false);

            var items = new Dictionary<Guid, InventoryItem>();
            if (tree is not null)
            {
                foreach (var item in tree.Items)
                {
                    items[item.Id] = item;
                }

                foreach (var link in tree.Links)
                {
                    if (link.Item is { } target)
                    {
                        items[target.Id] = target;
                    }
                }
            }

            lock (_gate)
            {
                _sharedTree = tree;
                _sharedTreeAt = now == 0 ? 1 : now;
                _knownItems = items;
            }

            return tree;
        }

        private async Task<InventoryContents?> GetOutfitAsync(ClientSession session, CancellationToken token)
        {
            var now = Environment.TickCount64;
            lock (_gate)
            {
                if (_outfitAt != 0 && now - _outfitAt < OutfitLifetimeMilliseconds)
                {
                    return _outfit;
                }
            }

            var outfit = await session.FetchCurrentOutfitAsync(token).ConfigureAwait(false);
            lock (_gate)
            {
                _outfit = outfit;
                _outfitAt = now == 0 ? 1 : now;
            }

            return outfit;
        }

        private void RememberOutfit(OutfitChangeResult result)
        {
            lock (_gate)
            {
                _outfit = result.CurrentOutfit;
                _outfitAt = Environment.TickCount64;
            }

            Host?.OutfitChanged(result);
        }

        private bool TryGetKnownItem(Guid itemId, out InventoryItem item)
        {
            lock (_gate)
            {
                if (_knownItems.TryGetValue(itemId, out item!))
                {
                    return true;
                }

                if (_outfit is not null)
                {
                    foreach (var link in _outfit.Links)
                    {
                        if (link.TargetId == itemId && link.Item is { } target)
                        {
                            item = target;
                            return true;
                        }
                    }
                }
            }

            item = null!;
            return false;
        }

        /// <summary>The service's view of the world: answers its queries and carries out its force commands.</summary>
        private sealed class Callbacks(RlvClient owner) : IRlvQueryCallbacks, IRlvActionCallbacks
        {
            private SecondLifeClient Client => owner._client;

            private IRlvHost? Host => owner.Host;

            private async Task RunAsync(string action, Func<Task> work, CancellationToken token)
            {
                // One failed action (an item that will not attach, a region that does not exist) must not stop the
                // rest of the commands in the same message
                try
                {
                    await RunForcedAsync(work).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    owner.ActionFailed?.Invoke(action, exception);
                }
            }

            public Task<bool> ObjectExistsAsync(Guid objectId, CancellationToken cancellationToken)
            {
                return Task.FromResult(Client.Objects.TryGetObservedById(objectId, out _));
            }

            public Task<bool> IsSittingAsync(CancellationToken cancellationToken)
            {
                var session = Client.GetConnectedSessionOrNull();
                return Task.FromResult(session is not null && owner.IsSitting(session));
            }

            public Task<(bool Success, Guid SitId)> TryGetSitIdAsync(CancellationToken cancellationToken)
            {
                var session = Client.GetConnectedSessionOrNull();
                if (session is null || GetSeatId(session) is not { } seat)
                {
                    return Task.FromResult((false, Guid.Empty));
                }

                return Task.FromResult((true, seat));
            }

            public Task<(bool Success, string EnvironmentSettingValue)> TryGetEnvironmentSettingValueAsync(string settingName, CancellationToken cancellationToken)
            {
                if (Host is { } host && host.TryGetEnvironmentSetting(settingName, out var value) == true)
                {
                    return Task.FromResult((true, value));
                }

                return Task.FromResult((false, string.Empty));
            }

            public Task<(bool Success, string DebugSettingValue)> TryGetDebugSettingValueAsync(string settingName, CancellationToken cancellationToken)
            {
                if (Host is { } host && host.TryGetDebugSetting(settingName, out var value) == true)
                {
                    return Task.FromResult((true, value));
                }

                return Task.FromResult((false, string.Empty));
            }

            public Task<(bool Success, CameraSettings? CameraSettings)> TryGetCameraSettingsAsync(CancellationToken cancellationToken)
            {
                var settings = Host?.CameraSettings;
                return Task.FromResult((settings is not null, settings));
            }

            public Task<(bool Success, string ActiveGroupName)> TryGetActiveGroupNameAsync(CancellationToken cancellationToken)
            {
                var session = Client.GetConnectedSessionOrNull();
                if (session?.ActiveGroup is not { } active || active.GroupId == Guid.Empty)
                {
                    return Task.FromResult((false, string.Empty));
                }

                var name = active.GroupName;
                if (string.IsNullOrEmpty(name))
                {
                    name = session.GroupMemberships.FirstOrDefault(membership => membership.GroupId == active.GroupId)?.Name ?? string.Empty;
                }

                return Task.FromResult((name.Length != 0, name));
            }

            public async Task<(bool Success, InventoryMap? InventoryMap)> TryGetInventoryMapAsync(CancellationToken cancellationToken)
            {
                var session = Client.GetConnectedSessionOrNull();
                if (session is null)
                {
                    return (false, null);
                }

                InventoryContents? tree = null;
                InventoryContents? outfit = null;
                try
                {
                    tree = await owner.GetSharedTreeAsync(session, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    owner.ActionFailed?.Invoke("inventory", exception);
                }

                try
                {
                    outfit = await owner.GetOutfitAsync(session, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    owner.ActionFailed?.Invoke("outfit", exception);
                }

                return (true, RlvInventoryMapBuilder.Build(tree, outfit, owner.GetOwnAttachments(session)));
            }

            public Task SendReplyAsync(int channel, string message, CancellationToken cancellationToken)
            {
                if (channel == 0)
                {
                    return Task.CompletedTask;
                }

                return RunAsync("reply", () => Client.Chat.SendChannelReplyAsync(channel, message, cancellationToken), cancellationToken);
            }

            public Task SendInstantMessageAsync(Guid targetUser, string message, CancellationToken cancellationToken)
            {
                if (targetUser == Guid.Empty || string.IsNullOrWhiteSpace(message))
                {
                    return Task.CompletedTask;
                }

                return RunAsync(
                    "im",
                    () => Client.Chat.SendDirectAsync(targetUser, ChatClient.TruncateUtf8(message, 1023), cancellationToken),
                    cancellationToken);
            }

            public Task SetRotAsync(float angleInRadians, CancellationToken cancellationToken)
            {
                return RunAsync("setrot", async () =>
                {
                    if (Host is { } host && await host.SetRotationAsync(angleInRadians, cancellationToken).ConfigureAwait(false) == true)
                    {
                        return;
                    }

                    await Client.Movement.TurnTowardAsync(HeadingToDirection(angleInRadians), cancellationToken).ConfigureAwait(false);
                }, cancellationToken);
            }

            public Task AdjustHeightAsync(float distance, float factor, float delta, CancellationToken cancellationToken)
            {
                return RunAsync("adjustheight", async () =>
                {
                    if (Host is { } host)
                    {
                        await host.AdjustHeightAsync(distance, factor, delta, cancellationToken).ConfigureAwait(false);
                    }
                }, cancellationToken);
            }

            public Task SetCamFOVAsync(float fovInRadians, CancellationToken cancellationToken)
            {
                return RunAsync("setcam_fov", async () =>
                {
                    if (Host is { } host)
                    {
                        await host.SetCameraFieldOfViewAsync(fovInRadians, cancellationToken).ConfigureAwait(false);
                    }
                }, cancellationToken);
            }

            public Task TpToAsync(float x, float y, float z, string? regionName, float? lookat, CancellationToken cancellationToken)
            {
                return RunAsync("tpto", async () =>
                {
                    ulong handle;
                    Vector3 position;
                    if (regionName is null)
                    {
                        // Without a region the coordinates are global: metres from the grid origin
                        if (float.IsFinite(x) == false || float.IsFinite(y) == false || float.IsFinite(z) == false || x < 0 || y < 0)
                        {
                            return;
                        }

                        var regionX = (ulong)MathF.Floor(x / 256f) * 256UL;
                        var regionY = (ulong)MathF.Floor(y / 256f) * 256UL;
                        handle = (regionX << 32) | regionY;
                        position = new Vector3(x - regionX, y - regionY, z);
                    }
                    else
                    {
                        var region = await Client.Map.GetRegionAsync(regionName, cancellationToken).ConfigureAwait(false);
                        handle = region.RegionHandle;
                        position = new Vector3(x, y, z);
                    }

                    if (Host is { } host && await host.TeleportAsync(handle, position, lookat, cancellationToken).ConfigureAwait(false) == true)
                    {
                        return;
                    }

                    var lookAt = lookat is { } angle ? HeadingToDirection(angle) : Vector3.UnitY;
                    if (Client.Avatar.Location?.RegionHandle == handle)
                    {
                        position = Vector3.Clamp(position, Vector3.Zero, new Vector3(255.99f, 255.99f, 4096f));
                        await Client.Movement.TeleportWithinRegionAsync(position, lookAt, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await Client.Teleport.ToRegionAsync(handle, position, lookAt, cancellationToken).ConfigureAwait(false);
                    }
                }, cancellationToken);
            }

            public Task SitAsync(Guid target, CancellationToken cancellationToken)
            {
                return RunAsync("sit", async () =>
                {
                    if (Host is { } host && await host.SitAsync(target, cancellationToken).ConfigureAwait(false) == true)
                    {
                        return;
                    }

                    await Client.Movement.SitOnAsync(target, cancellationToken).ConfigureAwait(false);
                }, cancellationToken);
            }

            public Task UnsitAsync(CancellationToken cancellationToken)
            {
                return RunAsync("unsit", async () =>
                {
                    if (Host is { } host && await host.StandAsync(cancellationToken).ConfigureAwait(false) == true)
                    {
                        return;
                    }

                    await Client.Movement.StandAsync(cancellationToken).ConfigureAwait(false);
                }, cancellationToken);
            }

            public Task SitGroundAsync(CancellationToken cancellationToken)
            {
                return RunAsync("sitground", async () =>
                {
                    if (Host is { } host && await host.SitOnGroundAsync(cancellationToken).ConfigureAwait(false) == true)
                    {
                        return;
                    }

                    await Client.Movement.SitOnGroundAsync(cancellationToken).ConfigureAwait(false);
                }, cancellationToken);
            }

            public Task RemOutfitAsync(IReadOnlyList<Guid> itemIds, CancellationToken cancellationToken)
            {
                return RemoveAsync("remoutfit", itemIds, cancellationToken);
            }

            public Task DetachAsync(IReadOnlyList<Guid> itemIds, CancellationToken cancellationToken)
            {
                return RemoveAsync("detach", itemIds, cancellationToken);
            }

            private Task RemoveAsync(string action, IReadOnlyList<Guid> itemIds, CancellationToken cancellationToken)
            {
                var ids = itemIds.Where(id => id != Guid.Empty).Distinct().ToArray();
                if (ids.Length == 0)
                {
                    return Task.CompletedTask;
                }

                return RunAsync(action, async () =>
                {
                    var result = await Client.Appearance.RemoveItemsAsync(ids, cancellationToken).ConfigureAwait(false);
                    owner.RememberOutfit(result);
                }, cancellationToken);
            }

            public async Task AttachAsync(IReadOnlyList<AttachmentRequest> itemsToAttach, CancellationToken cancellationToken)
            {
                var replacing = new List<Guid>();
                var adding = new List<Guid>();
                var objects = new List<AttachmentRequest>();
                var seen = new HashSet<Guid>();
                foreach (var request in itemsToAttach)
                {
                    if (request.ItemId == Guid.Empty || seen.Add(request.ItemId) == false)
                    {
                        continue;
                    }

                    if (owner.TryGetKnownItem(request.ItemId, out var item) == true && RlvInventoryMapBuilder.IsAttachable(item) == false)
                    {
                        (request.ReplaceExistingAttachments ? replacing : adding).Add(request.ItemId);
                    }
                    else
                    {
                        objects.Add(request);
                    }
                }

                if (replacing.Count != 0)
                {
                    await RunAsync("attach", async () =>
                    {
                        owner.RememberOutfit(await Client.Appearance.AddItemsAsync(replacing, replace: true, cancellationToken).ConfigureAwait(false));
                    }, cancellationToken).ConfigureAwait(false);
                }

                if (adding.Count != 0)
                {
                    await RunAsync("attach", async () =>
                    {
                        owner.RememberOutfit(await Client.Appearance.AddItemsAsync(adding, replace: false, cancellationToken).ConfigureAwait(false));
                    }, cancellationToken).ConfigureAwait(false);
                }

                foreach (var request in objects)
                {
                    await RunAsync(
                        "attach",
                        () => Client.Appearance.AttachItemAsync(
                            request.ItemId,
                            RlvInventoryMapBuilder.ToClientPoint(request.AttachmentPoint),
                            add: request.ReplaceExistingAttachments == false,
                            cancellationToken),
                        cancellationToken).ConfigureAwait(false);
                }

                if (objects.Count != 0)
                {
                    owner.InvalidateOutfit();
                }
            }

            public Task SetGroupAsync(Guid groupId, string? roleName, CancellationToken cancellationToken)
            {
                return RunAsync("setgroup", async () =>
                {
                    var session = Client.GetConnectedSession();
                    if (groupId != Guid.Empty && session.GroupMemberships.Any(membership => membership.GroupId == groupId) == false)
                    {
                        return;
                    }

                    if (session.ActiveGroup?.GroupId != groupId)
                    {
                        await Client.Groups.ActivateAsync(groupId, cancellationToken).ConfigureAwait(false);
                    }

                    if (groupId == Guid.Empty || string.IsNullOrWhiteSpace(roleName))
                    {
                        return;
                    }

                    var roles = await Client.Groups.GetRolesAsync(groupId, cancellationToken).ConfigureAwait(false);
                    var role = roles.FirstOrDefault(candidate => string.Equals(candidate.Name, roleName, StringComparison.OrdinalIgnoreCase));
                    if (role is not null)
                    {
                        await Client.Groups.SelectTitleAsync(groupId, role.Id, cancellationToken).ConfigureAwait(false);
                    }
                }, cancellationToken);
            }

            public Task SetGroupAsync(string groupName, string? roleName, CancellationToken cancellationToken)
            {
                if (string.Equals(groupName, "none", StringComparison.OrdinalIgnoreCase))
                {
                    return SetGroupAsync(Guid.Empty, null, cancellationToken);
                }

                var session = Client.GetConnectedSessionOrNull();
                var membership = session?.GroupMemberships.FirstOrDefault(candidate => string.Equals(candidate.Name, groupName, StringComparison.OrdinalIgnoreCase));
                if (membership is null)
                {
                    return Task.CompletedTask;
                }

                return SetGroupAsync(membership.GroupId, roleName, cancellationToken);
            }

            public Task SetEnvAsync(string settingName, string settingValue, CancellationToken cancellationToken)
            {
                return RunAsync("setenv", async () =>
                {
                    if (Host is { } host)
                    {
                        await host.SetEnvironmentSettingAsync(settingName, settingValue, cancellationToken).ConfigureAwait(false);
                    }
                }, cancellationToken);
            }

            public Task SetDebugAsync(string settingName, string settingValue, CancellationToken cancellationToken)
            {
                return RunAsync("setdebug", async () =>
                {
                    if (Host is { } host)
                    {
                        await host.SetDebugSettingAsync(settingName, settingValue, cancellationToken).ConfigureAwait(false);
                    }
                }, cancellationToken);
            }
        }
    }
}
