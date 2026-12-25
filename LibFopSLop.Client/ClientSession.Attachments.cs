using System.Numerics;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>Viewer attachment points from avatar_lad.xml; HUD points 31-38 and the body points share the numbering.</summary>
    public enum AttachmentPoint : byte
    {
        Default = 0,
        Chest = 1,
        Skull = 2,
        LeftShoulder = 3,
        RightShoulder = 4,
        LeftHand = 5,
        RightHand = 6,
        LeftFoot = 7,
        RightFoot = 8,
        Spine = 9,
        Pelvis = 10,
        Mouth = 11,
        Chin = 12,
        LeftEar = 13,
        RightEar = 14,
        LeftEyeball = 15,
        RightEyeball = 16,
        Nose = 17,
        RightUpperArm = 18,
        RightForearm = 19,
        LeftUpperArm = 20,
        LeftForearm = 21,
        RightHip = 22,
        RightUpperLeg = 23,
        RightLowerLeg = 24,
        LeftHip = 25,
        LeftUpperLeg = 26,
        LeftLowerLeg = 27,
        Stomach = 28,
        LeftPec = 29,
        RightPec = 30,
        HudCenter2 = 31,
        HudTopRight = 32,
        HudTop = 33,
        HudTopLeft = 34,
        HudCenter = 35,
        HudBottomLeft = 36,
        HudBottom = 37,
        HudBottomRight = 38,
        Neck = 39,
        AvatarCenter = 40,
        LeftHandRing1 = 41,
        RightHandRing1 = 42,
        TailBase = 43,
        TailTip = 44,
        LeftWing = 45,
        RightWing = 46,
        FaceJaw = 47,
        FaceLeftEar = 48,
        FaceRightEar = 49,
        FaceLeftEye = 50,
        FaceRightEye = 51,
        Tongue = 52,
        Groin = 53,
        LeftHindFoot = 54,
        RightHindFoot = 55,
    }

    /// <summary>
    /// Decodes the ObjectUpdate State byte, which stores the attachment point with its nibbles
    /// swapped for compatibility with older objects (indra_constants.h:361-366).
    /// </summary>
    public static class AttachmentStateCodec
    {
        public static bool IsAttachment(byte state) => state != 0;

        public static byte DecodePoint(byte state)
        {
            return (byte)(((state & 0xF0) >> 4) | ((state & 0x0F) << 4));
        }

        public static AttachmentPoint Decode(byte state) => (AttachmentPoint)DecodePoint(state);
    }

    internal sealed partial class ClientSession
    {
        private const byte AttachmentAddFlag = 0x80;

        public Task<WorldObjectSnapshot> AttachObjectAsync(Guid objectId, AttachmentPoint point, Quaternion? rotation, bool addToExisting, CancellationToken token)
        {
            if (Enum.IsDefined(point) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(point), point, "Unknown attachment point.");
            }

            return Objects.RunMutationAsync(objectId, "Attach", async ct =>
            {
                var context = GetRegionContext();
                using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(ct, context.Token);
                var observed = Objects.GetStateSnapshot(objectId);
                if (observed.ParentLocalId != 0)
                {
                    throw new ObjectException("ObjectAttachRequiresWorldRoot", objectId);
                }

                await Objects.EnsureOwnedAsync(objectId, regionStop.Token).ConfigureAwait(false);

                var direction = rotation ?? observed.Rotation ?? Quaternion.Identity;
                if (float.IsFinite(direction.X) == false || float.IsFinite(direction.Y) == false
                    || float.IsFinite(direction.Z) == false || float.IsFinite(direction.W) == false)
                {
                    throw new ArgumentOutOfRangeException(nameof(rotation), rotation, "The attachment rotation must be finite.");
                }

                var attachmentPoint = (byte)((byte)point | (addToExisting == true ? AttachmentAddFlag : 0));
                var login = _login!;
                await QueueObjectPacketToRegionAsync(
                    objectId,
                    MessageId.ObjectAttach,
                    SimMessages.ObjectAttach(login.Agent, login.Session, attachmentPoint, observed.LocalId, direction),
                    regionStop.Token)
                    .ConfigureAwait(false);
                var attached = await Objects.ConfirmObservedStateAsync(objectId, "Attach", snapshot => snapshot.ParentLocalId != 0, regionStop.Token).ConfigureAwait(false);
                // The simulator stops property updates for attached objects, so the viewer deselects them.
                Objects.Deselect(objectId);
                return attached;
            }, token);
        }

        /// <summary>
        /// Attaches several selected world roots in one ObjectAttach per region, as LLSelectMgr::sendAttach does with
        /// SEND_ONLY_ROOTS. Each root keeps its current rotation; addToExisting maps to ATTACHMENT_ADD.
        /// </summary>
        public Task<IReadOnlyList<WorldObjectSnapshot>> AttachObjectsAsync(IReadOnlyList<Guid> objectIds, AttachmentPoint point, bool addToExisting, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            if (objectIds.Count is 0 or > byte.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(objectIds), "Supply 1-255 objects.");
            }

            if (Enum.IsDefined(point) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(point), point, "Unknown attachment point.");
            }

            return Objects.RunMutationAsync(null, "Attach", async ct =>
            {
                var context = GetRegionContext();
                using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(ct, context.Token);
                var roots = new Dictionary<Guid, (WorldObjectSnapshot State, Quaternion Rotation)>();
                foreach (var objectId in objectIds.Distinct())
                {
                    var observed = Objects.GetStateSnapshot(objectId);
                    if (observed.ParentLocalId != 0)
                    {
                        throw new ObjectException("ObjectAttachRequiresWorldRoot", objectId);
                    }

                    await Objects.EnsureOwnedAsync(objectId, regionStop.Token).ConfigureAwait(false);
                    var rotation = observed.Rotation ?? Quaternion.Identity;
                    if (float.IsFinite(rotation.X) == false || float.IsFinite(rotation.Y) == false
                        || float.IsFinite(rotation.Z) == false || float.IsFinite(rotation.W) == false)
                    {
                        throw new ArgumentOutOfRangeException(nameof(objectIds), objectId, "The attachment rotation must be finite.");
                    }

                    roots[objectId] = (observed, rotation);
                }

                var attachmentPoint = (byte)((byte)point | (addToExisting == true ? AttachmentAddFlag : 0));
                var login = _login!;
                foreach (var region in roots.Values.GroupBy(entry => entry.State.RegionHandle))
                {
                    await QueueObjectPacketToRegionAsync(region.First().State.Id, MessageId.ObjectAttach,
                        SimMessages.ObjectAttach(login.Agent, login.Session, attachmentPoint, region.Select(entry => (entry.State.LocalId, entry.Rotation)).ToArray()), regionStop.Token)
                        .ConfigureAwait(false);
                }

                var attached = new List<WorldObjectSnapshot>(roots.Count);
                foreach (var objectId in roots.Keys)
                {
                    attached.Add(await Objects.ConfirmObservedStateAsync(objectId, "Attach", snapshot => snapshot.ParentLocalId != 0, regionStop.Token).ConfigureAwait(false));
                    Objects.Deselect(objectId);
                }

                return (IReadOnlyList<WorldObjectSnapshot>)Array.AsReadOnly(attached.ToArray());
            }, token);
        }

        public Task<WorldObjectSnapshot> DropAttachmentAsync(Guid objectId, CancellationToken token)
        {
            return Objects.RunMutationAsync(objectId, "DropAttachment", async ct =>
            {
                var context = GetRegionContext();
                using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(ct, context.Token);
                var observed = Objects.GetStateSnapshot(objectId);
                // The viewer only drops attachment selections and sends their linkset roots.
                if ((observed.AttachmentState ?? 0) == 0)
                {
                    throw new ObjectException("ObjectDropRequiresAttachment", objectId);
                }

                var target = observed.ParentLocalId != 0 && Objects.TryGetRoot(objectId, out var attachmentRoot) == true
                    ? attachmentRoot
                    : observed;
                var login = _login!;
                await QueueObjectPacketToRegionAsync(target.Id, MessageId.ObjectDrop, SimMessages.ObjectDrop(login.Agent, login.Session, target.LocalId), regionStop.Token).ConfigureAwait(false);
                return await Objects.ConfirmObservedStateAsync(target.Id, "DropAttachment", snapshot => snapshot.ParentLocalId == 0, regionStop.Token).ConfigureAwait(false);
            }, token);
        }

        /// <summary>
        /// Drops one or more attachment roots, packing every root into one ObjectDrop per region, as
        /// LLSelectMgr::sendDropAttachment does with SEND_ONLY_ROOTS. World objects are rejected.
        /// </summary>
        public Task<bool> DropAttachmentsAsync(IReadOnlyList<Guid> objectIds, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            if (objectIds.Count is 0 or > byte.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(objectIds), "Supply 1-255 objects.");
            }

            return Objects.RunMutationAsync(null, "DropAttachments", async ct =>
            {
                var context = GetRegionContext();
                using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(ct, context.Token);
                var roots = new Dictionary<Guid, (uint LocalId, ulong RegionHandle)>();
                foreach (var objectId in objectIds.Distinct())
                {
                    var observed = Objects.GetStateSnapshot(objectId);
                    if ((observed.AttachmentState ?? 0) == 0
                        || Objects.TryGetRoot(objectId, out var root) == false
                        || root.ParentLocalId == 0)
                    {
                        throw new ObjectException("ObjectDropRequiresAttachment", objectId);
                    }

                    roots[root.Id] = (root.LocalId, root.RegionHandle);
                }

                var login = _login!;
                foreach (var group in roots.GroupBy(entry => entry.Value.RegionHandle))
                {
                    var localIds = group.Select(entry => entry.Value.LocalId).ToArray();
                    await QueueObjectPacketToRegionAsync(group.First().Key, MessageId.ObjectDrop, SimMessages.ObjectDrop(login.Agent, login.Session, localIds), regionStop.Token).ConfigureAwait(false);
                }

                return true;
            }, token);
        }

        public Task DetachAttachmentAsync(Guid objectId, CancellationToken token)
        {
            return DetachAttachmentsAsync([objectId], token);
        }

        /// <summary>
        /// Detaches one or more attachments by their linkset roots, packing every root into one ObjectDetach per
        /// region. The viewer only detaches attachment selections, never world objects (llselectmgr.cpp:5150-5153).
        /// </summary>
        public Task DetachAttachmentsAsync(IReadOnlyList<Guid> objectIds, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            if (objectIds.Count is 0 or > byte.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(objectIds), "Supply 1-255 objects.");
            }

            return Objects.RunMutationAsync(null, "DetachAttachment", async ct =>
            {
                var context = GetRegionContext();
                using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(ct, context.Token);
                var roots = new Dictionary<Guid, (uint LocalId, ulong RegionHandle)>();
                var unlink = new HashSet<Guid>();
                foreach (var objectId in objectIds.Distinct())
                {
                    var observed = Objects.GetStateSnapshot(objectId);
                    if (observed.ParentLocalId == 0)
                    {
                        throw new ObjectException("ObjectDetachRequiresAttachment", objectId);
                    }

                    if (Objects.TryGetRoot(objectId, out var root) == false || root.ParentLocalId == 0)
                    {
                        throw new ObjectException("ObjectDetachRequiresAttachment", objectId);
                    }

                    roots[root.Id] = (root.LocalId, root.RegionHandle);
                    if (root.AttachmentItemId != Guid.Empty)
                    {
                        unlink.Add(root.AttachmentItemId);
                    }
                }

                if (roots.Count == 0)
                {
                    throw new ObjectException("ObjectDetachRequiresAttachment", objectIds[0]);
                }

                var login = _login!;
                foreach (var group in roots.GroupBy(entry => entry.Value.RegionHandle))
                {
                    var localIds = group.Select(entry => entry.Value.LocalId).ToArray();
                    await QueueObjectPacketToRegionAsync(
                        group.First().Key,
                        MessageId.ObjectDetach,
                        SimMessages.DetachObject(login.Agent, login.Session, localIds),
                        regionStop.Token).ConfigureAwait(false);
                }

                // The viewer drops a detached object's outfit link (LLAppearanceMgr::unregisterAttachment)
                foreach (var itemId in unlink)
                {
                    UnlinkAttachmentWhenDetached(itemId);
                }

                return true;
            }, token);
        }

        /// <summary>
        /// Detaches a worn attachment into inventory with DetachAttachmentIntoInv, keyed by the
        /// attachment's inventory item id. The simulator removes the object and keeps the item in the
        /// agent's inventory; the viewer uses this exact message when removing an outfit item
        /// (LLVOAvatarSelf::detachAttachmentIntoInventory, llvoavatarself.cpp:1305-1340). Unlike
        /// <see cref="DetachAttachmentAsync"/> this is never translated to ObjectDetach, so the
        /// official detach-into-inventory path can be exercised directly. There is no reply.
        /// </summary>
        public async Task DetachAttachmentIntoInventoryAsync(Guid itemId, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            var login = _login ?? throw new InvalidOperationException("Detaching requires a ready session.");
            if (FindAttachedLocalId(itemId) is null)
            {
                NoteAttachmentUnwanted(itemId);
            }

            await SendRawAsync(
                MessageId.DetachAttachmentIntoInv,
                SimMessages.DetachInventoryAttachment(login.Agent, itemId),
                true,
                false,
                token).ConfigureAwait(false);
            UnlinkAttachmentWhenDetached(itemId);
        }
    }
}
