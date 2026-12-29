using System.Numerics;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>What an inventory drag over the world resolved to: the target kind, the avatar for Self/Avatar, the object for Object.</summary>
    public readonly record struct WorldDropTarget(WorldDropTargetKind Kind, Guid AvatarId, WorldDropObject? Object)
    {
        public static readonly WorldDropTarget None = new(WorldDropTargetKind.None, Guid.Empty, null);
    }

    /// <summary>IN5: performing inventory drops onto the world view (LLToolDragAndDrop's dad3d* drop branches).</summary>
    public sealed partial class InventoryViewModel
    {
        /// <summary>The rows of the inventory drag in progress, so the world view can judge a drop without parsing the payload.</summary>
        public IReadOnlyList<InventoryTreeNodeViewModel>? ActiveDragRows { get; internal set; }

        /// <summary>
        /// LLToolDragAndDrop::dragOrDrop3D target choice (lltooldraganddrop.cpp:828-877): attachments count as their
        /// wearer (HUD attachments stay objects), avatars are Self or Avatar, a land hit is Land.
        /// </summary>
        public WorldDropTarget ResolveWorldDropTarget(Guid pickedId, int face, bool isHud, bool isLand)
        {
            if (isLand)
            {
                return new WorldDropTarget(WorldDropTargetKind.Land, Guid.Empty, null);
            }

            var scene = _owner.RenderScene;
            if (pickedId == Guid.Empty || scene.TryGetObject(pickedId, out var picked) == false || picked is null)
            {
                return WorldDropTarget.None;
            }

            if (picked.Avatar is not null)
            {
                return AvatarTarget(picked.Id);
            }

            var root = picked;
            WorldSceneObject? wearer = null;
            while (root.ParentLocalId != 0)
            {
                if (scene.TryGetObjectByLocalId(root.ParentLocalId, out var parent) == false || parent is null)
                {
                    // An attachment whose avatar is not in view: findAvatarFromAttachment fails, ACCEPT_NO.
                    return WorldDropTarget.None;
                }

                if (parent.Avatar is not null)
                {
                    wearer = parent;
                    break;
                }

                root = parent;
            }

            var hud = isHud || root.AttachmentPoint is >= 31 and <= 38;
            if (wearer is not null && hud == false)
            {
                return AvatarTarget(wearer.Id);
            }

            var isVolume = _owner.Client?.Objects.TryGetObservedById(root.Id, out var snapshot) != true || snapshot.Pcode is null or 9;
            return new WorldDropTarget(WorldDropTargetKind.Object, Guid.Empty, new WorldDropObject(
                picked.Id,
                root.Id,
                face,
                isVolume,
                (root.Flags & ObjectFlags.CanModify) != 0,
                (root.Flags & ObjectFlags.AllowInventoryDrop) != 0,
                (root.Flags & ObjectFlags.OwnedByYou) != 0,
                IsAttachment: wearer is not null));
        }

        private WorldDropTarget AvatarTarget(Guid avatarId)
        {
            return new WorldDropTarget(avatarId == _owner.SelfId ? WorldDropTargetKind.Self : WorldDropTargetKind.Avatar, avatarId, null);
        }

        /// <summary>Plans a drop of these rows on the target with the current modifier keys.</summary>
        public WorldDropPlan PlanWorldDrop(IReadOnlyList<InventoryTreeNodeViewModel> rows, WorldDropTarget target, WorldDropModifiers modifiers)
        {
            return InventoryWorldDrop.Plan(rows, target.Kind, target.Object, modifiers, step => RlvAllowsWorldDrop(step, target, modifiers));
        }

        /// <summary>
        /// The RLV checks the reference makes while the row is still being dragged, so the cursor says no: rezzing,
        /// giving, wearing, and putting things into the held seat or a locked attachment. Under <c>@interact</c> objects
        /// go into the contents of HUDs only (dad3dRezObjectOnObject). The client refuses the same things when asked.
        /// </summary>
        private bool RlvAllowsWorldDrop(WorldDropStep step, WorldDropTarget target, WorldDropModifiers modifiers)
        {
            if (_owner.ActiveRlv is not { } rlv)
            {
                return true;
            }

            var worldObject = target.Object.GetValueOrDefault();
            return step.Action switch
            {
                WorldDropAction.RezOnLand or WorldDropAction.RezOnObject => rlv.Permissions.CanRez(),
                WorldDropAction.Give or WorldDropAction.GiveFolder => rlv.CanShare(target.AvatarId),
                WorldDropAction.Wear => RlvAllowsWearing(step.Row, replace: modifiers.Control == false),
                WorldDropAction.Attach => RlvAllowsWearing(step.Row, replace: false),
                WorldDropAction.ApplyTexture or WorldDropAction.ApplyMaterial => rlv.CanEdit(worldObject.HitId),
                WorldDropAction.AddToContents or WorldDropAction.AddScript or WorldDropAction.AddFolderToContents =>
                    rlv.IsHeldSeat(worldObject.RootId) == false
                    && (worldObject.IsAttachment == false || _owner.RlvAllowsDetaching(worldObject.RootId))
                    && (step.Row.IsObject == false || worldObject.IsAttachment || rlv.Permissions.CanInteract()),
                _ => true,
            };
        }

        /// <summary>Performs a planned drop. Scene positions are converted to the hit region for rez placement.</summary>
        public async Task<WorldDropPlan> DropOnWorldAsync(
            IReadOnlyList<InventoryTreeNodeViewModel> rows,
            WorldDropTarget target,
            Vector3 sceneHit,
            Vector3 sceneCamera,
            WorldDropModifiers modifiers)
        {
            var plan = PlanWorldDrop(rows, target, modifiers);
            if (plan.HeldByRlv)
            {
                Status = "An RLV restriction does not allow that drop.";
                _owner.Announcer.Announce(Status, Services.AnnouncementPriority.Assertive);
                return plan;
            }

            if (_owner.Client is not { } client || plan.CanDrop == false)
            {
                Status = plan.Acceptance == WorldDropAcceptance.NoLocked
                    ? "You do not have permission to drop that there."
                    : "That cannot be dropped there.";
                return plan;
            }

            try
            {
                var wear = plan.Steps.Where(step => step.Action == WorldDropAction.Wear).Select(step => step.Row).ToArray();
                if (wear.Length > 1)
                {
                    await WearTargetsAsync(wear, replace: modifiers.Control == false).ConfigureAwait(true);
                }
                else if (wear.Length == 1)
                {
                    await WearNodeAsync(wear[0], replace: modifiers.Control == false).ConfigureAwait(true);
                }

                foreach (var step in plan.Steps)
                {
                    await PerformWorldDropStepAsync(client, step, target, sceneHit, sceneCamera, modifiers).ConfigureAwait(true);
                }
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }

            return plan;
        }

        private async Task PerformWorldDropStepAsync(
            SecondLifeClient client,
            WorldDropStep step,
            WorldDropTarget target,
            Vector3 sceneHit,
            Vector3 sceneCamera,
            WorldDropModifiers modifiers)
        {
            var row = step.Row;
            var token = _owner.SessionToken;
            var dropObject = target.Object.GetValueOrDefault();
            switch (step.Action)
            {
                case WorldDropAction.Wear:
                    return;
                case WorldDropAction.Attach:
                case WorldDropAction.ActivateGesture:
                    // rez_attachment(item, 0, false) adds; gestures activate (Library rows copy first).
                    await WearNodeAsync(row, replace: false).ConfigureAwait(true);
                    return;
                case WorldDropAction.WearFolder:
                    await WearFolderNodeAsync(row, row.Source == InventorySource.Library || modifiers.Shift == false
                        ? OutfitFolderMode.Replace
                        : OutfitFolderMode.Add).ConfigureAwait(true);
                    return;
                case WorldDropAction.RezOnLand:
                case WorldDropAction.RezOnObject:
                    await RezDroppedObjectAsync(client, row, step.Action == WorldDropAction.RezOnLand ? Guid.Empty : dropObject.HitId, sceneHit, sceneCamera).ConfigureAwait(true);
                    return;
                case WorldDropAction.Give:
                case WorldDropAction.GiveFolder:
                    await GiveDroppedAsync(client, row, target.AvatarId).ConfigureAwait(true);
                    return;
                case WorldDropAction.AddToContents:
                    await client.Objects.InsertInventoryItemAsync(dropObject.RootId, row.TargetId, token).ConfigureAwait(true);
                    Status = $"Added {row.Name} to the object's contents.";
                    break;
                case WorldDropAction.AddScript:
                    // Active by default, inactive with Ctrl (lltooldraganddrop.cpp:2551-2553).
                    await client.Objects.InsertScriptAsync(dropObject.RootId, row.TargetId, running: modifiers.Control == false, token).ConfigureAwait(true);
                    Status = $"Added script {row.Name}{(modifiers.Control ? " (not running)" : string.Empty)}.";
                    break;
                case WorldDropAction.AddFolderToContents:
                    await AddFolderToObjectAsync(client, row, dropObject).ConfigureAwait(true);
                    return;
                case WorldDropAction.ApplyTexture:
                case WorldDropAction.ApplyMaterial:
                    await ApplyDroppedSurfaceAsync(client, row, step.Action, dropObject, modifiers).ConfigureAwait(true);
                    break;
                default:
                    return;
            }

            _owner.BroadcastSpiralEffect(SimMessages.ViewerEffectBeam, _owner.SelfId, dropObject.HitId, null, 1f, "drop-inventory");
            _owner.Announcer.Announce(Status, Services.AnnouncementPriority.Polite);
        }

        private async Task RezDroppedObjectAsync(SecondLifeClient client, InventoryTreeNodeViewModel row, Guid rayTargetId, Vector3 sceneHit, Vector3 sceneCamera)
        {
            if (client.Avatar.Location is not { } location
                || WorldTerrainCoordinates.TrySceneToRegion(_owner.RenderFrameRegion(location.RegionHandle), sceneHit, out var regionHandle, out var localHit) == false)
            {
                Status = "The drop point is not in a known region.";
                return;
            }

            var itemId = row.TargetId;
            if (row.Source == InventorySource.Library)
            {
                // Library objects are copied into Objects first (the copy is what rezzes).
                if (FindDestinationFolder(6) is not { } objects)
                {
                    Status = "An Objects folder is required to rez a Library item.";
                    return;
                }

                itemId = (await client.Inventory.CopyItemAsync(row.TargetId, objects.Id, InventorySource.Library, _owner.SessionToken).ConfigureAwait(true)).Id;
            }

            // dropObject (lltooldraganddrop.cpp:1846-1960): the ray runs from the camera to the hit; land drops bypass the
            // simulator raycast, object drops limit it to the hit object and double the ray (the library does that).
            var placement = new InventoryObjectPlacement(localHit)
            {
                RayStart = localHit + (sceneCamera - sceneHit),
                RegionHandle = regionHandle,
                Placement = rayTargetId == Guid.Empty ? ObjectPlacement.SurfacePoint : ObjectPlacement.Raycast,
                RayTargetId = rayTargetId,
            };
            await client.Objects.RezInventoryAsync(itemId, placement, _owner.SessionToken).ConfigureAwait(true);
            Status = $"Rezzed {row.Name}.";
            _owner.Announcer.Announce(Status, Services.AnnouncementPriority.Polite);
        }

        private async Task ApplyDroppedSurfaceAsync(SecondLifeClient client, InventoryTreeNodeViewModel row, WorldDropAction action, WorldDropObject target, WorldDropModifiers modifiers)
        {
            if (row.Item is not { AssetId: { } assetId } item || assetId == Guid.Empty)
            {
                throw new InvalidOperationException($"The asset behind {row.Name} is not known to this viewer.");
            }

            // A no-transfer copy goes into the object's contents so the simulator lets it be applied (1032-1058).
            if (row.Source == InventorySource.Personal && item.OwnerMask is { } mask && (mask & 0x2000) == 0)
            {
                await client.Objects.InsertInventoryItemAsync(target.RootId, row.TargetId, _owner.SessionToken).ConfigureAwait(true);
            }

            var allFaces = modifiers.Shift || target.Face < 0;
            if (action == WorldDropAction.ApplyTexture)
            {
                await client.Objects.SetSurfaceTextureAsync(target.HitId, allFaces ? -1 : target.Face, assetId, _owner.SessionToken).ConfigureAwait(true);
                Status = $"Applied {row.Name} to {(allFaces ? "every face" : $"face {target.Face}")}.";
                return;
            }

            var faceCount = _owner.RenderScene.TryGetObject(target.HitId, out var picked) && picked is not null ? picked.FaceMaterials.Count : 0;
            if (allFaces && faceCount > 0)
            {
                await client.Objects.ApplyMaterialAssetsAsync(
                    Enumerable.Range(0, Math.Min(faceCount, 255)).Select(face => new ObjectMaterialAssetUpdate(target.HitId, face, assetId)).ToArray(),
                    _owner.SessionToken).ConfigureAwait(true);
            }
            else
            {
                await client.Objects.ApplyMaterialAssetAsync(target.HitId, Math.Max(target.Face, 0), assetId, cancellationToken: _owner.SessionToken).ConfigureAwait(true);
            }

            Status = $"Applied material {row.Name}.";
        }

        /// <summary>dad3dUpdateInventoryCategory (2983-3097): every descendant must be accepted before any is dropped.</summary>
        private async Task AddFolderToObjectAsync(SecondLifeClient client, InventoryTreeNodeViewModel folder, WorldDropObject target)
        {
            var contents = await client.Inventory.FetchFolderAsync(folder.Id, InventorySource.Personal, 50, _owner.SessionToken).ConfigureAwait(true);
            var worn = WornItemIds();
            var droppable = contents.Items
                .Where(item => target.YouOwn || item.OwnerMask is not { } mask || (mask & 0x2000) != 0)
                .Where(item => worn.Contains(item.Id) == false || item.AssetType is not (5 or 6 or 13))
                .ToArray();
            if (droppable.Length == 0)
            {
                Status = $"{folder.Name} has nothing that can go into the object.";
                return;
            }

            if (droppable.FirstOrDefault(item => InventoryWorldDrop.ObjectAccepts(target, item, worn: false) < WorldDropAcceptance.YesCopySingle) is { } refused)
            {
                Status = $"The object will not accept {refused.Name}.";
                return;
            }

            foreach (var item in droppable)
            {
                await client.Objects.InsertInventoryItemAsync(target.RootId, item.Id, _owner.SessionToken).ConfigureAwait(true);
            }

            Status = $"Added {droppable.Length} items from {folder.Name} to the object's contents.";
            _owner.BroadcastSpiralEffect(SimMessages.ViewerEffectBeam, _owner.SelfId, target.HitId, null, 1f, "drop-inventory");
            _owner.Announcer.Announce(Status, Services.AnnouncementPriority.Polite);
        }

        private HashSet<Guid> WornItemIds() => CurrentOutfit.Select(entry => entry.ItemId).ToHashSet();
    }
}
