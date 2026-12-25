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
        private IReadOnlyDictionary<Guid, InventoryContents> _linkedFolders = new Dictionary<Guid, InventoryContents>();

        /// <summary>At most this many folders that <c>#RLV</c> folder links point to are read with the tree.</summary>
        private const int MaximumLinkedFolders = 32;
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

        private const long SharedTreeRecheckMilliseconds = 2_000;

        private bool IsSharedTreeOlderThan(long milliseconds)
        {
            lock (_gate)
            {
                return _sharedTreeAt == 0 || Environment.TickCount64 - _sharedTreeAt > milliseconds;
            }
        }

        private void InvalidateSharedTree()
        {
            lock (_gate)
            {
                _sharedTreeAt = 0;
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

        /// <summary>
        /// The direct contents of folders that folder links in the <c>#RLV</c> tree point to, outside the tree and not
        /// outfit folders (rlvhelper.cpp RlvWearableItemCollector::onCollectItem: no outfit folder, one level of
        /// indirection). A folder that cannot be read is left out.
        /// </summary>
        private static async Task<Dictionary<Guid, InventoryContents>> FetchLinkedFoldersAsync(ClientSession session, InventoryContents tree, CancellationToken token)
        {
            var inTree = tree.Folders.Select(folder => folder.Id).Append(tree.Folder.Id).ToHashSet();
            var linked = new Dictionary<Guid, InventoryContents>();
            foreach (var link in tree.Links)
            {
                if (link.IsFolderLink == false || link.TargetId == Guid.Empty || inTree.Contains(link.TargetId) == true
                    || linked.ContainsKey(link.TargetId) == true || linked.Count >= MaximumLinkedFolders)
                {
                    continue;
                }

                try
                {
                    var contents = await session.FetchInventoryFolderAsync(link.TargetId, InventorySource.Personal, 0, token).ConfigureAwait(false);
                    if (contents.Folder.PreferredType != OutfitFolderType)
                    {
                        linked[link.TargetId] = contents;
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                }
            }

            return linked;
        }

        /// <summary>Folder names and parents for the target <c>nostrip</c> check: the login skeleton, then what was read since.</summary>
        private static Dictionary<Guid, InventoryFolder> GetFolderNames(ClientSession session, InventoryContents? tree, IReadOnlyDictionary<Guid, InventoryContents> linked)
        {
            var folders = new Dictionary<Guid, InventoryFolder>();
            foreach (var folder in session.GetInventorySkeleton(InventorySource.Personal)?.Folders ?? [])
            {
                folders[folder.Id] = folder;
            }

            foreach (var contents in linked.Values.Prepend(tree))
            {
                if (contents is null)
                {
                    continue;
                }

                folders[contents.Folder.Id] = contents.Folder;
                foreach (var folder in contents.Folders)
                {
                    folders[folder.Id] = folder;
                }
            }

            return folders;
        }

        /// <summary>FT_OUTFIT: a saved outfit folder, never folded.</summary>
        private const int OutfitFolderType = 47;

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

            var linked = tree is null
                ? new Dictionary<Guid, InventoryContents>()
                : await FetchLinkedFoldersAsync(session, tree, token).ConfigureAwait(false);
            var items = new Dictionary<Guid, InventoryItem>();
            foreach (var contents in linked.Values.Prepend(tree))
            {
                if (contents is null)
                {
                    continue;
                }

                foreach (var item in contents.Items)
                {
                    items[item.Id] = item;
                }

                foreach (var link in contents.Links)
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
                _linkedFolders = linked;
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

        private const int GestureAssetType = 21;

        /// <summary>Whether the item is a gesture in the <c>#RLV</c> tree or the outfit, as last read.</summary>
        private bool IsKnownGesture(Guid itemId)
        {
            return TryGetKnownItem(itemId, out var item) == true && item.AssetType == GestureAssetType;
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

            public Task<(bool Success, double X, double Y, double Z)> TryGetGlobalPositionAsync(CancellationToken cancellationToken)
            {
                if (Client.GetConnectedSessionOrNull()?.CurrentLocation is not { } location)
                {
                    return Task.FromResult((false, 0.0, 0.0, 0.0));
                }

                return Task.FromResult((true, location.GlobalX, location.GlobalY, location.GlobalZ));
            }

            /// <summary>MIN_HOVER_Z and MAX_HOVER_Z (llvoavatar.cpp:128-129).</summary>
            private const float MinimumHoverHeight = -3f;
            private const float MaximumHoverHeight = 3f;

            public async Task<(bool Success, double X, double Y)> TryGetRegionOriginAsync(string regionName, CancellationToken cancellationToken)
            {
                try
                {
                    var region = await Client.Map.GetRegionAsync(regionName, cancellationToken).ConfigureAwait(false);
                    return (true, region.RegionHandle >> 32, region.RegionHandle & 0xFFFFFFFFUL);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    return (false, 0.0, 0.0);
                }
            }

            public Task<(bool Success, double Offset)> TryGetHeightOffsetAsync(CancellationToken cancellationToken)
            {
                if (Client.GetConnectedSessionOrNull() is not { } session)
                {
                    return Task.FromResult((false, 0.0));
                }

                return Task.FromResult((true, (double)session.HoverHeight));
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

                IReadOnlyDictionary<Guid, InventoryContents> linked;
                lock (owner._gate)
                {
                    linked = owner._linkedFolders;
                }

                return (true, RlvInventoryMapBuilder.Build(tree, outfit, owner.GetOwnAttachments(session), linked, GetFolderNames(session, tree, linked)));
            }

            public Task SendReplyAsync(int channel, string message, CancellationToken cancellationToken)
            {
                if (channel == 0)
                {
                    return Task.CompletedTask;
                }

                owner.RaiseReplySent(channel, message);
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
                    if (Host is { } host && await host.AdjustHeightAsync(distance, factor, delta, cancellationToken).ConfigureAwait(false) == true)
                    {
                        return;
                    }

                    // The avatar's pelvis to foot distance needs its skeleton, which only a viewer has; a plain offset
                    // does not
                    if (factor != 0 || float.IsFinite(delta) == false
                        || Client.Avatar.Location is not { } location
                        || Client.Regions.GetSimulatorFeatures(location.RegionHandle)?.AvatarHoverHeightEnabled != true)
                    {
                        return;
                    }

                    await Client.Agent.SetHoverHeightAsync(Math.Clamp(delta, MinimumHoverHeight, MaximumHoverHeight), cancellationToken).ConfigureAwait(false);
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

            public Task CameraOffsetsChangedAsync(CancellationToken cancellationToken)
            {
                Host?.CameraOffsetsChanged();
                return Task.CompletedTask;
            }

            public async Task<bool> SetCamFocusAsync(
                Guid? target,
                Vector3? position,
                float? distance,
                Vector3? direction,
                CancellationToken cancellationToken)
            {
                var focused = false;
                await RunAsync("setcam_focus", async () =>
                {
                    if (Host is { } host)
                    {
                        focused = await host.SetCameraFocusAsync(target, position, distance, direction, cancellationToken).ConfigureAwait(false);
                    }
                }, cancellationToken).ConfigureAwait(false);
                return focused;
            }

            public Task SetCamModeAsync(RlvCameraMode mode, CancellationToken cancellationToken)
            {
                return RunAsync("setcam_mode", async () =>
                {
                    if (Host is { } host)
                    {
                        await host.SetCameraModeAsync(mode, cancellationToken).ConfigureAwait(false);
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

            public Task SetFlyingAsync(bool flying, CancellationToken cancellationToken)
            {
                return RunAsync("fly", async () =>
                {
                    if (Host is { } host && await host.SetFlyingAsync(flying, cancellationToken).ConfigureAwait(false) == true)
                    {
                        return;
                    }

                    await Client.Movement.SetFlyingAsync(flying, cancellationToken).ConfigureAwait(false);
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

                    // Seated on an object: stand up first and sit on the ground once the seat has let go, as the
                    // reference does
                    if (Client.GetConnectedSessionOrNull() is { } session && GetSeatId(session) is not null)
                    {
                        await Client.Movement.StandAsync(cancellationToken).ConfigureAwait(false);
                        for (var attempt = 0; attempt < 50 && GetSeatId(session) is not null; attempt++)
                        {
                            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
                        }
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
                    // Worn objects are detached into inventory (LLVOAvatarSelf::detachAttachmentIntoInventory): one worn
                    // before its outfit link existed would not leave through an outfit edit. The rest is an outfit edit.
                    var session = Client.GetConnectedSession();
                    var worn = ids.Where(session.IsOwnAttachmentWorn).ToArray();
                    foreach (var itemId in worn)
                    {
                        await Client.Objects.DetachAttachmentIntoInventoryAsync(itemId, cancellationToken).ConfigureAwait(false);
                    }

                    // Gestures are deactivated, including ones the login listed rather than an outfit link
                    var gestures = ids.Except(worn).Where(owner.IsKnownGesture).ToArray();
                    foreach (var itemId in gestures)
                    {
                        await Client.Appearance.SetGestureActiveAsync(itemId, false, cancellationToken).ConfigureAwait(false);
                        Client.Gestures.ForgetActive(itemId);
                    }

                    var rest = ids.Except(worn).Except(gestures).ToArray();
                    if (rest.Length != 0)
                    {
                        owner.RememberOutfit(await Client.Appearance.RemoveItemsAsync(rest, cancellationToken).ConfigureAwait(false));
                    }
                    else
                    {
                        owner.InvalidateOutfit();
                    }
                }, cancellationToken);
            }

            public async Task AttachAsync(IReadOnlyList<AttachmentRequest> itemsToAttach, CancellationToken cancellationToken)
            {
                var replacing = new List<Guid>();
                var adding = new List<Guid>();
                var gestures = new List<Guid>();
                var objects = new List<AttachmentRequest>();
                var seen = new HashSet<Guid>();
                foreach (var request in itemsToAttach)
                {
                    if (request.ItemId == Guid.Empty || seen.Add(request.ItemId) == false)
                    {
                        continue;
                    }

                    if (owner.IsKnownGesture(request.ItemId) == true)
                    {
                        gestures.Add(request.ItemId);
                    }
                    else if (owner.TryGetKnownItem(request.ItemId, out var item) == true && RlvInventoryMapBuilder.IsAttachable(item) == false)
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

                foreach (var itemId in gestures)
                {
                    // Activated in the outfit, then loaded so its trigger and key work at once
                    await RunAsync("attach", async () =>
                    {
                        owner.RememberOutfit(await Client.Appearance.SetGestureActiveAsync(itemId, true, cancellationToken).ConfigureAwait(false));
                        await Client.Gestures.LoadActivatedAsync(itemId, cancellationToken).ConfigureAwait(false);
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
                var issuer = owner.Service.CurrentCommandSender;
                return RunAsync("setgroup", async () =>
                {
                    var session = Client.GetConnectedSession();
                    if (groupId != Guid.Empty && session.GroupMemberships.Any(membership => membership.GroupId == groupId) == false)
                    {
                        return;
                    }

                    if (issuer is { } sender && owner.TryTakeGroupChange(sender) == false)
                    {
                        owner.ActionFailed?.Invoke("setgroup", new RlvRestrictedException("setgroup", "The active group was changed by a script less than a minute ago."));
                        return;
                    }

                    // Remembered before the change so the @setgroup watch does not take it for an outside change
                    owner.RememberActiveGroup(groupId);
                    if (session.ActiveGroup?.GroupId != groupId)
                    {
                        await Client.Groups.ActivateAsync(groupId, cancellationToken).ConfigureAwait(false);
                    }

                    if (groupId == Guid.Empty || string.IsNullOrWhiteSpace(roleName))
                    {
                        return;
                    }

                    var roles = await Client.Groups.GetRolesAsync(groupId, cancellationToken).ConfigureAwait(false);
                    var role = MatchByPrefix(roles, candidate => candidate.Name, roleName);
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
                var membership = session is null ? null : MatchByPrefix(session.GroupMemberships, candidate => candidate.Name, groupName);
                if (membership is null)
                {
                    return Task.CompletedTask;
                }

                return SetGroupAsync(membership.GroupId, roleName, cancellationToken);
            }

            public async Task<bool> SetEnvAsync(string settingName, string settingValue, CancellationToken cancellationToken)
            {
                var applied = false;
                await RunAsync("setenv", async () =>
                {
                    if (Host is { } host)
                    {
                        applied = await host.SetEnvironmentSettingAsync(settingName, settingValue, cancellationToken).ConfigureAwait(false);
                    }
                }, cancellationToken).ConfigureAwait(false);
                return applied;
            }

            public async Task<bool> SetDebugAsync(string settingName, string settingValue, CancellationToken cancellationToken)
            {
                var applied = false;
                await RunAsync("setdebug", async () =>
                {
                    if (Host is { } host)
                    {
                        applied = await host.SetDebugSettingAsync(settingName, settingValue, cancellationToken).ConfigureAwait(false);
                    }
                }, cancellationToken).ConfigureAwait(false);
                return applied;
            }
        }
    }
}
