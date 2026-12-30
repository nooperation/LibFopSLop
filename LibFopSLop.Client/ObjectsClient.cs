using System.Buffers.Binary;
using System.Numerics;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public enum PrimitiveKind
    {
        Cube,
        Cylinder,
        Sphere,
        Torus,
        /// <summary>The viewer's create-tool wedge: square profile, line path, top scale zero and shear -0.5.</summary>
        Prism,
        Pyramid,
        Tetrahedron,
        CylinderHemi,
        Cone,
        ConeHemi,
        SphereHemi,
        /// <summary>Square-profile torus, the viewer's Tube base type.</summary>
        Tube,
        /// <summary>Equal-triangle-profile torus, the viewer's Ring base type.</summary>
        Ring,
    }

    public enum ObjectMaterial : byte
    {
        Stone,
        Metal,
        Glass,
        Wood,
        Flesh,
        Plastic,
        Rubber,
        Light,
    }

    public enum ObjectPlacement
    {
        SurfacePoint,
        Raycast,
    }

    [Flags]
    public enum ObjectFlags : uint
    {
        None = 0,
        Physics = 1,
        CreateSelected = 1 << 1,
        CanModify = 1 << 2,
        CanCopy = 1 << 3,
        HasOwner = 1 << 4,
        OwnedByYou = 1 << 5,
        Scripted = 1 << 6,
        HandlesTouch = 1 << 7,
        CanMove = 1 << 8,
        TakesMoney = 1 << 9,
        Phantom = 1 << 10,
        InventoryEmpty = 1 << 11,
        AffectsNavigation = 1 << 12,
        Character = 1 << 13,
        VolumeDetect = 1 << 14,
        IncludeInSearch = 1 << 15,
        AllowInventoryDrop = 1 << 16,
        CanTransfer = 1 << 17,
        GroupOwned = 1 << 18,
        OwnerModify = 1u << 28,
        Temporary = 1u << 29,
    }

    /// <summary>Position is a known surface hit for SurfacePoint placement, or the end of the simulator ray for Raycast placement. Creation returns the actual simulator transform.</summary>
    public sealed record ObjectCreation(Vector3 Position)
    {
        public PrimitiveKind Kind { get; init; } = PrimitiveKind.Cube;
        public Vector3 Scale { get; init; } = new(0.5f);
        /// <summary>Create rotation; null applies the viewer preset (90 degrees about Y for sphere/torus/tube/ring).</summary>
        public Quaternion? Rotation { get; init; }
        public ObjectMaterial Material { get; init; } = ObjectMaterial.Wood;
        public Guid GroupId { get; init; }
        public ObjectPlacement Placement { get; init; } = ObjectPlacement.SurfacePoint;
        public Vector3? RayStart { get; init; }
        /// <summary>Region that should receive ObjectAdd; zero means the active region.</summary>
        public ulong RegionHandle { get; init; }
        /// <summary>Object under the create ray, matching RayTargetID; empty lets the simulator raycast freely.</summary>
        public Guid RayTargetId { get; init; }
    }

    /// <summary>Published when the explicit multi-object selection changes, matching the viewer's selection set.</summary>
    public sealed record ObjectSelectionChangedEvent(IReadOnlyList<Guid> SelectedIds) : ClientEvent;

    /// <summary>One root in a batched MultipleObjectUpdate; the viewer packs up to 254 roots per region message.</summary>
    public sealed record ObjectBatchTransform(Guid ObjectId, ObjectTransform Transform);

    public sealed record ObjectTransform(Vector3? Position = null, Quaternion? Rotation = null, Vector3? Scale = null)
    {
        public bool ApplyToLinkedSet { get; init; } = true;
        public bool UniformScale { get; init; }
    }

    /// <summary>Parent-relative transform for one linked child part; roots use <see cref="ObjectTransform"/>.</summary>
    public sealed record ObjectPartTransform(Vector3? Position = null, Quaternion? Rotation = null, Vector3? Scale = null)
    {
        public bool UniformScale { get; init; }
    }

    /// <summary>Position is the requested surface/raycast endpoint, not a forced stored-object center or transform.</summary>
    public sealed record InventoryObjectPlacement(Vector3 Position)
    {
        public Guid GroupId { get; init; }
        public ObjectPlacement Placement { get; init; } = ObjectPlacement.SurfacePoint;
        public Vector3? RayStart { get; init; }
        /// <summary>Region that should receive RezObject; zero means the active region.</summary>
        public ulong RegionHandle { get; init; }
        /// <summary>Object under the drop ray, matching RayTargetID; empty lets the simulator raycast freely.</summary>
        public Guid RayTargetId { get; init; }
        /// <summary>
        /// The viewer's RezSelected flag, true only in build/edit mode. It also decides whether the rezzed object is
        /// identified by the simulator's CreateSelected flag or by the new root's position on the requested ray.
        /// </summary>
        public bool SelectOnRez { get; init; }
    }

    public sealed record InventoryObjectRezzedEvent(Guid ItemId, Guid ObjectId, bool InventoryReferenceMatched) : ClientEvent
    {
        /// <summary>True when the source item was non-copyable or in Trash and RezObject asked the simulator to remove it.</summary>
        public bool RemovedFromInventory { get; init; }
    }

    /// <summary>Script subtype flags carried by the inventory item; LSL is 0 and Lua is 1 in the viewer.</summary>
    public enum ScriptLanguage : byte
    {
        Lsl = 0,
        Lua = 1,
    }

    public sealed record ObjectBehavior(bool? Physics = null, bool? Temporary = null, bool? Phantom = null);
    public sealed record ObjectLinksetSnapshot(WorldObjectSnapshot Root, IReadOnlyList<WorldObjectSnapshot> RequestedParts);

    /// <summary>TransactionId is the local request ID; TransactionMatched states whether the simulator echoed it. AssetId is null when unavailable.</summary>
    public sealed record ObjectInventoryCopyCreatedEvent(Guid ObjectId, Guid TransactionId, Guid ItemId, Guid FolderId, Guid? AssetId, bool TransactionMatched = false) : ClientEvent;

    public sealed record ObjectInventoryCopyReplyObservedEvent(bool Decoded, bool TransactionMatched, int ItemCount, int FolderMatches = 0, int ZeroCallbacks = 0) : ClientEvent;

    public sealed record ObjectInventoryCopyReadbackObservedEvent(int CandidateCount, int MatchingCount, bool ObservedItemMatched) : ClientEvent;

    public sealed record ObjectInventoryCopyItemObservedEvent(
        bool OwnerMatched,
        bool CreatorMatched,
        bool ParentMatched,
        bool NameMatched,
        bool TypeMatched,
        bool AssetAssigned,
        bool WireAssetAssigned = false,
        bool AssetFieldPresent = false,
        bool ShadowFieldPresent = false) : ClientEvent;

    public enum ObjectPermissionField : byte
    {
        /// <summary>The god-only base permissions mask; the viewer sends it with Override=true.</summary>
        Base = 1,
        /// <summary>The god-only owner permissions mask; the viewer sends it with Override=true.</summary>
        Owner = 2,
        Group = 4,
        Everyone = 8,
        NextOwner = 16,
    }

    [Flags]
    public enum ObjectPermissionBits : uint
    {
        None = 0,
        Transfer = 1u << 13,
        Modify = 1u << 14,
        Copy = 1u << 15,
        Move = 1u << 19,
    }

    public sealed record ObjectPermissionChange(ObjectPermissionField Field, ObjectPermissionBits Mask, bool Enabled)
    {
        /// <summary>HeaderData.Override, which the viewer only sets for a god.</summary>
        public bool Override { get; init; }

        /// <summary>
        /// True when only a god may make this change. An owner may take the right to move and modify from themselves and give
        /// it back: that is the Locked box (LLPanelObject::onCommitLock, llpanelobject.cpp:1937-1947).
        /// </summary>
        internal bool RequiresOverride => Field switch
        {
            ObjectPermissionField.Base => true,
            ObjectPermissionField.Owner => (Mask & ~(ObjectPermissionBits.Move | ObjectPermissionBits.Modify)) != ObjectPermissionBits.None,
            _ => false,
        };

        /// <summary>The bits of the mask that this object can be given: what its owner has, or for the owner what its base has.</summary>
        internal uint Grantable(ObjectProperties properties)
        {
            return (uint)Mask & (Field == ObjectPermissionField.Owner ? properties.BaseMask : properties.OwnerMask);
        }
    }

    public sealed record ObjectProperties(
        Guid Id, Guid CreatorId, Guid OwnerId, Guid GroupId, ulong CreationDate,
        uint BaseMask, uint OwnerMask, uint GroupMask, uint EveryoneMask, uint NextOwnerMask,
        byte SaleType, int SalePrice, uint Category, short InventorySerial,
        Guid ItemId, Guid FolderId, Guid FromTaskId, Guid LastOwnerId,
        string Name, string Description, string TouchName, string SitName)
    {
        public int OwnershipCost { get; init; }
        public byte AggregatePermissions { get; init; }
        public byte AggregateTexturePermissions { get; init; }
        public byte AggregateOwnerTexturePermissions { get; init; }
        public IReadOnlyList<Guid> TextureIds { get; init; } = Array.Empty<Guid>();
    }

    public enum ObjectClickAction : byte
    {
        Touch = 0,
        Sit = 1,
        Buy = 2,
        Pay = 3,
        Open = 4,
        Play = 5,
        OpenMedia = 6,
        Zoom = 7,
        Disabled = 8,
        Ignore = 9,
    }

    public enum ObjectSaleType : byte
    {
        NotForSale = 0,
        Original = 1,
        Copy = 2,
        Contents = 3,
    }

    /// <summary>Viewer volume parameters in wire quanta. Prefer PrimitiveKind presets for the four basic shapes.</summary>
    public sealed record ObjectShapeParameters
    {
        public byte PathCurve { get; init; } = 0x10;
        public byte ProfileCurve { get; init; } = 1;
        public ushort PathBegin { get; init; }
        public ushort PathEnd { get; init; }
        public byte PathScaleX { get; init; } = 100;
        public byte PathScaleY { get; init; } = 100;
        public byte PathShearX { get; init; }
        public byte PathShearY { get; init; }
        public sbyte PathTwist { get; init; }
        public sbyte PathTwistBegin { get; init; }
        public sbyte PathRadiusOffset { get; init; }
        public sbyte PathTaperX { get; init; }
        public sbyte PathTaperY { get; init; }
        public byte PathRevolutions { get; init; }
        public sbyte PathSkew { get; init; }
        public ushort ProfileBegin { get; init; }
        public ushort ProfileEnd { get; init; }
        public ushort ProfileHollow { get; init; }
    }

    /// <summary>Sale type and non-negative price; NotForSale sends the supplied price unchanged.</summary>
    public sealed record ObjectSale(ObjectSaleType Type, int Price);

    public sealed record ObjectSaleUpdatedEvent(Guid ObjectId, ObjectSale Sale) : ClientEvent;

    public sealed record WorldObjectSnapshot(
        Guid Id, ulong RegionHandle, uint LocalId, uint ParentLocalId, Vector3? Position,
        Quaternion? Rotation, Vector3? Scale, ObjectFlags Flags, ObjectProperties? Properties)
    {
        public ObjectMaterial? Material { get; init; }
        public byte? MaterialFlags { get; init; }

        /// <summary>Hover text from the ObjectUpdate Text field (llSetText), null when the object shows none.</summary>
        public string? Text { get; init; }

        /// <summary>The object's MediaURL from the last update that carried one; null after a media clear.</summary>
        public string? MediaUrl { get; init; }

        /// <summary>The attached looped sound currently assigned by AttachedSound; empty after a null-sound stop.</summary>
        public Guid AttachedSoundId { get; init; }
        public Guid AttachedSoundOwnerId { get; init; }
        public float AttachedSoundGain { get; init; }
        public byte AttachedSoundFlags { get; init; }

        /// <summary>Cutoff radius from the object update's attached-sound block.</summary>
        public float AttachedSoundRadius { get; init; }

        /// <summary>The update's PCode: 9 primitive, 47 avatar, 95 grass, 111/255 trees, other legacy types.</summary>
        public byte? Pcode { get; init; }

        /// <summary>Raw generic Data field from the last update; empty when the row carried none.</summary>
        public ReadOnlyMemory<byte> GenericData { get; init; }

        /// <summary>Linkset prim count from GenericData[0] for a non-tree, non-avatar object; null when unavailable.</summary>
        public int? LinksetPrimCount { get; init; }

        /// <summary>Hover-text colour as LLColor4U with the wire alpha un-flipped, as LLViewerObject stores it.</summary>
        public byte[]? TextColor { get; init; }

        /// <summary>Linear velocity from the last terse update, null before one arrives.</summary>
        public Vector3? Velocity { get; init; }

        /// <summary>Linear acceleration from the last terse update, null before one arrives.</summary>
        public Vector3? Acceleration { get; init; }

        /// <summary>Angular velocity in radians per second from the last terse update.</summary>
        public Vector3? AngularVelocity { get; init; }
        public ObjectClickAction? ClickAction { get; init; }
        public PrimitiveKind? Kind { get; init; }

        /// <summary>The ObjectUpdate State byte the viewer stores as the attachment state.</summary>
        public byte? AttachmentState { get; init; }

        /// <summary>The owner id carried by the last object update; useful before ObjectProperties is fetched.</summary>
        public Guid OwnerId { get; init; }

        /// <summary>The attachment's inventory item id from the AttachItemID name-value pair, or empty for non-attachments.</summary>
        public Guid AttachmentItemId { get; init; }

        /// <summary>Script-visible name-value pairs last delivered by an object update.</summary>
        public IReadOnlyDictionary<string, string>? NameValues { get; init; }

        /// <summary>Names in <see cref="NameValues"/> that are read-only and cannot be replaced by NameValuePair.</summary>
        public IReadOnlyCollection<string>? ReadOnlyNameValues { get; init; }

        /// <summary>The raw legacy texture-entry blob from the last update that carried one, decoded by SimTextureEntries.</summary>
        public byte[]? TextureEntry { get; init; }

        /// <summary>The 16-byte TextureAnim block from the last full update, or null when the object animates none.</summary>
        public byte[]? TextureAnimation { get; init; }
        public ObjectShapeParameters? Shape { get; init; }
        public SimExtraParams? ExtraParams { get; init; }

        /// <summary>The object's particle source from the last update that carried one; null when it has none.</summary>
        public SimParticleSystem? ParticleSystem { get; init; }
    }

    public sealed record ObjectChangedEvent(SceneChange Change, WorldObjectSnapshot Object) : ClientEvent;

    /// <summary>Published after Undo/Redo requests are queued for every object region.</summary>
    public sealed record ObjectHistoryRequestedEvent(bool Redo, IReadOnlyList<Guid> ObjectIds) : ClientEvent;

    /// <summary>The viewer EDeRezDestination values used by DeRezObject.</summary>
    public enum ObjectDeRezDestination : byte
    {
        SaveIntoAgentInventory = 0,
        AcquireToAgentInventory = 1,
        SaveIntoTaskInventory = 2,
        Attachment = 3,
        TakeIntoAgentInventory = 4,
        ForceToGodInventory = 5,
        Trash = 6,
        AttachmentToInventory = 7,
        AttachmentExists = 8,
        ReturnToOwner = 9,
        ReturnToLastOwner = 10,
    }

    /// <summary>Published after one or more DeRezObject packets are queued for the object region.</summary>
    public sealed record ObjectDeRezRequestedEvent(Guid TransactionId, ObjectDeRezDestination Destination, IReadOnlyList<Guid> ObjectIds) : ClientEvent;

    /// <summary>
    /// Published when the simulator acknowledges a DeRezObject transaction. The official viewer only clears its busy
    /// cursor on this message (llviewermessage.cpp:531-533); Success is surfaced so callers can tell a rejected
    /// take/return apart from a pending one instead of waiting for inventory readback that will never arrive.
    /// </summary>
    public sealed record ObjectDeRezAcknowledgedEvent(Guid TransactionId, bool Success) : ClientEvent;
    public sealed record ObjectOperationUnconfirmedEvent(string Operation, Guid? ObjectId, string Code) : ClientEvent;
    public sealed record ObjectDraggedEvent(Guid ObjectId, Vector3 RequestedDestination, WorldObjectSnapshot Result) : ClientEvent;

    /// <summary>
    /// An in-progress viewer grab (LLToolGrab): the picked part and its linkset root, the root-frame offset the
    /// simulator expects, and the pick surface forwarded with every update. Created by
    /// <see cref="ObjectsClient.BeginGrabAsync"/>; stream movement with <see cref="ObjectsClient.UpdateGrabAsync"/>
    /// and always close it with <see cref="ObjectsClient.EndGrabAsync"/> (that release is also the touch that
    /// scripted objects receive for a plain click).
    /// </summary>
    public sealed class ObjectGrabSession
    {
        internal ObjectGrabSession(Guid objectId, uint localId, Guid rootId, Vector3 grabOffset, TouchSurfaceInfo? surface, long startedTimestamp)
        {
            ObjectId = objectId;
            LocalId = localId;
            RootId = rootId;
            GrabOffset = grabOffset;
            Surface = surface;
            LastUpdateTimestamp = startedTimestamp;
        }

        /// <summary>The clicked child prim; ObjectGrab/Update/DeGrab are sent for this id (lltoolgrab.cpp:388-423).</summary>
        public Guid ObjectId { get; }

        public uint LocalId { get; }

        /// <summary>The linkset root the simulator drags; equals <see cref="ObjectId"/> for an unlinked prim.</summary>
        public Guid RootId { get; }

        /// <summary>Offset from the picked part to the root center in the root's local frame (GrabOffsetInitial).</summary>
        public Vector3 GrabOffset { get; }

        internal TouchSurfaceInfo? Surface { get; }

        internal long LastUpdateTimestamp { get; set; }
    }

    /// <summary>Confirmed texture UUID on one face of a legacy texture-entry block.</summary>
    public sealed record ObjectSurface(Guid ObjectId, int Face, Guid TextureId, int FaceCount);

    /// <summary>
    /// One full legacy texture-entry face. BumpShinyFullbright packs S=2 bits, F=1 bit, B=5 bits; MediaFlags keeps
    /// the media bit and tex-gen bits, mirroring LLTextureEntry (lltextureentry.h:49-65).
    /// </summary>
    public sealed record ObjectSurfaceFace(
        Guid TextureId,
        byte Red,
        byte Green,
        byte Blue,
        byte Alpha,
        float ScaleS,
        float ScaleT,
        short OffsetS,
        short OffsetT,
        short Rotation,
        byte BumpShinyFullbright,
        byte MediaFlags,
        byte Glow,
        Guid MaterialId)
    {
        public byte Bumpmap => (byte)(BumpShinyFullbright & 0x1F);
        public bool Fullbright => ((BumpShinyFullbright >> 5) & 1) != 0;
        public byte Shiny => (byte)((BumpShinyFullbright >> 6) & 3);
        public bool Media => (MediaFlags & 0x01) != 0;
        public byte TexGen => (byte)((MediaFlags & 0x06) >> 1);
    }

    /// <summary>One face's base PBR render-material asset id from the object update's RenderMaterial extra param.</summary>
    public sealed record ObjectPbrMaterialFace(int Face, Guid MaterialId);

    public sealed record ObjectSurfaceFaceUpdatedEvent(Guid ObjectId, int Face, ObjectSurfaceFace FaceState) : ClientEvent;

    public sealed record ObjectSurfaceUpdatedEvent(ObjectSurface Surface) : ClientEvent;

    /// <summary>LLTextureAnim's 16-byte block: mode, face (-1 for all), tile size and timing.</summary>
    public sealed record ObjectTextureAnimation(
        byte Mode,
        sbyte Face,
        byte SizeX,
        byte SizeY,
        float Start,
        float Length,
        float Rate)
    {
        public const byte On = 0x01;
        public const byte Loop = 0x02;
        public const byte Reverse = 0x04;
        public const byte PingPong = 0x08;
        public const byte Smooth = 0x10;
        public const byte Rotate = 0x20;
        public const byte Scale = 0x40;

        public bool AppliesTo(int face)
        {
            return Face < 0 || Face == face;
        }
    }

    public static class ObjectSurfaceCodec
    {
        public const int MaximumFaceCount = 45;

        /// <summary>Decodes the viewer's 16-byte TextureAnim block (lltextureanim.cpp).</summary>
        public static ObjectTextureAnimation? DecodeTextureAnimation(ReadOnlySpan<byte> data)
        {
            if (data.Length != 16)
            {
                return null;
            }

            return new ObjectTextureAnimation(
                data[0],
                unchecked((sbyte)data[1]),
                data[2],
                data[3],
                BinaryPrimitives.ReadSingleLittleEndian(data[4..]),
                BinaryPrimitives.ReadSingleLittleEndian(data[8..]),
                BinaryPrimitives.ReadSingleLittleEndian(data[12..]));
        }

        public static IReadOnlyList<ObjectSurfaceFace> DecodeTextureEntry(ReadOnlySpan<byte> textureEntry, int faceCount)
        {
            try
            {
                return Array.AsReadOnly(SimTextureEntries
                    .Decode(textureEntry, faceCount)
                    .Select(face => new ObjectSurfaceFace(
                        face.TextureId,
                        face.Red,
                        face.Green,
                        face.Blue,
                        face.Alpha,
                        face.ScaleS,
                        face.ScaleT,
                        face.OffsetS,
                        face.OffsetT,
                        face.Rotation,
                        face.BumpShinyFullbright,
                        face.MediaFlags,
                        face.Glow,
                        face.MaterialId))
                    .ToArray());
            }
            catch (SimTextureEntryException error)
            {
                throw new ObjectException(error.Code);
            }
        }
    }

    public sealed class ObjectException(string code, Guid? objectId = null) : Exception(code)
    {
        public string Code { get; } = code;
        public Guid? ObjectId { get; } = objectId;

        /// <summary>Server-provided rejection text when the viewer reports one; never a capability URL.</summary>
        public string? Detail { get; init; }
    }

    /// <summary>
    /// Object-property messages the simulator streamed but this client does not apply yet, so missing-feature causes
    /// are visible from /status without a packet trace. Classic <c>ObjectMaterial</c> is the legacy
    /// wood/metal/glass material override (PBR overrides arrive as GenericStreamingMessage and are applied);
    /// <c>ObjectShape</c> would change prim shape parameters in place. Standalone <c>ObjectExtraParams</c> rows are
    /// applied and are not counted here.
    /// </summary>
    public sealed record UnhandledObjectMessages(long ObjectMaterial, long ObjectShape);

    public sealed class ObjectsClient
    {
        private readonly SecondLifeClient _client;

        internal ObjectsClient(SecondLifeClient client)
        {
            _client = client;
        }

        public IReadOnlyList<WorldObjectSnapshot> GetObserved()
        {
            return _client.GetStartedSession().Objects.GetObserved();
        }

        /// <summary>The observed object with this id, or null; an O(1) lookup that does not copy the object table.</summary>
        public WorldObjectSnapshot? FindObserved(Guid objectId)
        {
            return TryGetObservedById(objectId, out var snapshot) ? snapshot : null;
        }

        /// <summary>
        /// Puts the children of a linkset root, given by rising local id, in link order. Local ids are that order for objects
        /// the simulator created linked; for the ones this session linked it is remembered. What others linked since the
        /// object was rezzed cannot be known.
        /// </summary>
        public IReadOnlyList<Guid> SortByLink(Guid rootId, IReadOnlyList<Guid> children)
        {
            ArgumentNullException.ThrowIfNull(children);
            return _client.GetConnectedSessionOrNull() is { } session ? session.Objects.SortByLink(rootId, children) : children;
        }

        /// <summary>Looks up one observed object by id without copying the object table.</summary>
        public bool TryGetObservedById(Guid objectId, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out WorldObjectSnapshot? snapshot)
        {
            snapshot = null;
            if (_client.GetConnectedSessionOrNull() is not { } session
                || session.Objects.TryGetObserved(objectId, out var found) == false)
            {
                return false;
            }

            snapshot = found;
            return true;
        }

        /// <summary>
        /// Looks up one observed object by its region-local id without copying the object table. Local ids are
        /// only unique within one simulator, so the region handle is part of the key.
        /// </summary>
        public bool TryGetObservedByLocalId(ulong regionHandle, uint localId, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out WorldObjectSnapshot? snapshot)
        {
            snapshot = null;
            if (localId == 0 || _client.GetConnectedSessionOrNull() is not { } session
                || session.Objects.TryGetObjectByLocalId(regionHandle, localId, out var found) == false)
            {
                return false;
            }

            snapshot = found;
            return true;
        }

        /// <summary>Tries to resolve an observed object's position in region coordinates, including its linkset parents.</summary>
        public bool TryGetObservedPosition(Guid objectId, out Vector3 position)
        {
            position = default;
            return _client.GetConnectedSessionOrNull() is { } session
                && session.Objects.TryGetWorldTransform(objectId, out position, out _, requireCompleteHierarchy: true);
        }

        /// <summary>Where the glTF overrides of this session came from.</summary>
        public MaterialOverrideStatistics MaterialOverrideStatistics => _client.GetConnectedSession().MaterialOverrideStatistics;

        /// <summary>ObjectUpdateCached probes restored from the persistent object cache.</summary>
        public long ObjectCacheHits => _client.GetConnectedSession().ObjectCacheHits;

        /// <summary>Regions of the object cache that are in memory now, and their rows.</summary>
        public (int Regions, int Rows) ObjectCacheInMemory => _client.GetConnectedSession().ObjectCacheInMemory;

        /// <summary>Of those rows, the ones that hold their object and not only its local id and CRC.</summary>
        public int ObjectCacheRowsWithObjects => _client.GetConnectedSession().ObjectCacheRowsWithObjects;

        /// <summary>How often a region's file was read again for such rows, and how many rows it no longer had.</summary>
        public (long Fills, long LostRows) ObjectCacheRefilled => _client.GetConnectedSession().ObjectCacheRefilled;

        /// <summary>ObjectUpdateCached probes that required a simulator request.</summary>
        public long ObjectCacheMisses => _client.GetConnectedSession().ObjectCacheMisses;

        /// <summary>ObjectUpdateCached rows probed by the simulator this session.</summary>
        public long CachedRowsReceived => _client.GetConnectedSession().CachedRowsReceived;

        /// <summary>Inbound object-property messages the client does not apply yet.</summary>
        public UnhandledObjectMessages UnhandledMessages => _client.GetConnectedSession().UnhandledMessages;

        /// <summary>
        /// Returns the glTF material override the simulator last streamed for an observed object, or null when every face
        /// was cleared. The viewer caches overrides per region and local id; this resolves the object's region first.
        /// </summary>
        public ObjectMaterialOverrideEvent? GetMaterialOverride(Guid objectId)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            var session = _client.GetConnectedSession();
            return session.Objects.TryGetObserved(objectId, out var observed) == false
                ? null
                : session.GetMaterialOverride(observed.RegionHandle, observed.LocalId);
        }

        /// <summary>Returns the cached override for a region-local object id, as stored after the latest stream update.</summary>
        public ObjectMaterialOverrideEvent? GetMaterialOverride(ulong regionHandle, uint localId)
        {
            ArgumentOutOfRangeException.ThrowIfZero(localId);
            return _client.GetConnectedSession().GetMaterialOverride(regionHandle, localId);
        }

        /// <summary>
        /// Faces whose base PBR render material is set, from the object's RenderMaterial extra
        /// parameter. Overrides can only be applied to these faces, matching the viewer's
        /// getRenderMaterialID(side).notNull() precondition. Empty when the object has no PBR faces.
        /// </summary>
        public IReadOnlyList<ObjectPbrMaterialFace> GetPbrMaterialFaces(Guid objectId)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            var session = _client.GetConnectedSession();
            if (session.Objects.TryGetObserved(objectId, out var observed) == false
                || observed.ExtraParams?.RenderMaterial is not { } renderMaterial)
            {
                return [];
            }

            return renderMaterial.Entries
                .Select(entry => new ObjectPbrMaterialFace(entry.Face, entry.MaterialId))
                .ToArray();
        }

        /// <summary>Waits for a newly created, selected object and confirms its ownership with simulator properties.</summary>
        public Task<WorldObjectSnapshot> CreateAsync(ObjectCreation creation, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(creation);
            ValidatePosition(creation.Position);
            ValidateScale(creation.Scale);
            if (creation.Rotation is { } requestedRotation)
            {
                ValidateRotation(requestedRotation);
            }
            if (creation.RayStart is { } rayStart)
            {
                ValidatePosition(rayStart);
            }
            if (Enum.IsDefined(creation.Kind) == false || Enum.IsDefined(creation.Material) == false || Enum.IsDefined(creation.Placement) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(creation));
            }
            if (creation.Placement == ObjectPlacement.Raycast && creation.RayStart is null)
            {
                throw new ArgumentException("Raycast placement requires an explicit ray start.", nameof(creation));
            }

            _client.Rlv.DemandRez();
            return _client.GetConnectedSession().Objects.CreateAsync(creation, cancellationToken);
        }

        /// <summary>
        /// Rezzes a personal inventory object and verifies its world properties. Copyable items are retained;
        /// non-copyable and Trash items set RezObject's RemoveItem like the viewer. Never automatically retries. Of an item that
        /// holds several objects this returns the first; <see cref="RezInventoryObjectsAsync"/> returns them all.
        /// </summary>
        public async Task<WorldObjectSnapshot> RezInventoryAsync(Guid itemId, InventoryObjectPlacement placement, CancellationToken cancellationToken = default)
        {
            return (await RezInventoryObjectsAsync(itemId, placement, cancellationToken).ConfigureAwait(false))[0];
        }

        /// <summary>Rezzes an item and returns every object it held (more than one after "Take as combined item").</summary>
        public Task<IReadOnlyList<WorldObjectSnapshot>> RezInventoryObjectsAsync(Guid itemId, InventoryObjectPlacement placement, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(placement);
            ValidatePosition(placement.Position);
            if (Enum.IsDefined(placement.Placement) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(placement));
            }
            if (placement.Placement == ObjectPlacement.Raycast && placement.RayStart is null)
            {
                throw new ArgumentException("Raycast placement requires a ray start.", nameof(placement));
            }
            if (placement.RayStart is { } start)
            {
                ValidatePosition(start);
            }
            _client.Rlv.DemandRez();
            return _client.GetConnectedSession().RezInventoryObjectsAsync(itemId, placement, cancellationToken);
        }

        /// <summary>
        /// Rezzes an object embedded in a notecard (RezObjectFromNotecard). The embedded item's permission masks come
        /// from the notecard asset, so the caller supplies them.
        /// </summary>
        public Task<WorldObjectSnapshot> RezFromNotecardAsync(
            Guid notecardItemId,
            Guid objectId,
            Guid itemId,
            uint itemFlags,
            uint groupMask,
            uint everyoneMask,
            uint nextOwnerMask,
            InventoryObjectPlacement placement,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(notecardItemId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(placement);
            ValidatePosition(placement.Position);
            if (placement.Placement == ObjectPlacement.Raycast && placement.RayStart is null)
            {
                throw new ArgumentException("Raycast placement requires a ray start.", nameof(placement));
            }

            _client.Rlv.DemandRez();
            return _client.GetConnectedSession().RezFromNotecardAsync(notecardItemId, objectId, itemId, itemFlags, groupMask, everyoneMask, nextOwnerMask, placement, cancellationToken);
        }

        /// <summary>
        /// Rezzes a copyable, transferable item from an object's task inventory, sending the source object id in
        /// FromTaskID so the simulator saves the copy back into that object.
        /// </summary>
        public Task<WorldObjectSnapshot> RezTaskInventoryAsync(Guid objectId, Guid itemId, InventoryObjectPlacement placement, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(placement);
            ValidatePosition(placement.Position);
            if (placement.Placement == ObjectPlacement.Raycast && placement.RayStart is null)
            {
                throw new ArgumentException("Raycast placement requires a ray start.", nameof(placement));
            }
            _client.Rlv.DemandRez();
            return _client.GetConnectedSession().RezTaskInventoryObjectAsync(objectId, itemId, placement, cancellationToken);
        }

        public Task<WorldObjectSnapshot> GetStateAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().Objects.GetStateAsync(objectId, cancellationToken);
        }

        /// <summary>
        /// Sends Undo for the selected objects, grouped by region like LLSelectMgr::undo. By default only root objects
        /// are sent; pass <paramref name="editLinkedParts"/> to send children first and then roots.
        /// </summary>
        public Task UndoAsync(IReadOnlyList<Guid> objectIds, bool editLinkedParts = false, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().UndoObjectsAsync(objectIds, redo: false, editLinkedParts, cancellationToken);
        }

        /// <summary>
        /// DeRez root objects to the viewer destination, using one transaction id and packets of up to 250 roots. The
        /// objects must be owned by this resident and in one region, as LLSelectMgr::confirmDelete requires. Without a
        /// <paramref name="destinationId"/>, what is taken goes back to the folder it was rezzed from, or to Objects; copies
        /// go to Objects and deleted objects to Trash.
        /// </summary>
        public Task<Guid> DeRezAsync(IReadOnlyList<Guid> objectIds, ObjectDeRezDestination destination, Guid destinationId = default, CancellationToken cancellationToken = default)
        {
            // RLV: take, delete and return follow rlvCanDeleteOrReturn; a copy is only kept off the seat under @unsit
            switch (destination)
            {
                case ObjectDeRezDestination.TakeIntoAgentInventory or ObjectDeRezDestination.Trash
                    or ObjectDeRezDestination.ReturnToOwner or ObjectDeRezDestination.ReturnToLastOwner:
                    _client.Rlv.DemandDeleteOrReturn(objectIds);
                    break;
                case ObjectDeRezDestination.AcquireToAgentInventory:
                    foreach (var objectId in objectIds)
                    {
                        _client.Rlv.DemandTakeCopy(objectId);
                    }

                    break;
            }

            return _client.GetConnectedSession().DeRezObjectsAsync(objectIds, destination, destinationId, cancellationToken);
        }

        /// <summary>Sends Redo with the same region grouping and root/child ordering rules as Undo.</summary>
        public Task RedoAsync(IReadOnlyList<Guid> objectIds, bool editLinkedParts = false, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().UndoObjectsAsync(objectIds, redo: true, editLinkedParts, cancellationToken);
        }

        public Task<ObjectProperties> SetPermissionsAsync(Guid objectId, ObjectPermissionChange change, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(change);
            var allowed = change.Field switch
            {
                ObjectPermissionField.Base => ObjectPermissionBits.Modify | ObjectPermissionBits.Copy | ObjectPermissionBits.Transfer | ObjectPermissionBits.Move,
                ObjectPermissionField.Owner => ObjectPermissionBits.Modify | ObjectPermissionBits.Copy | ObjectPermissionBits.Transfer | ObjectPermissionBits.Move,
                ObjectPermissionField.Group => ObjectPermissionBits.Modify | ObjectPermissionBits.Copy | ObjectPermissionBits.Move,
                ObjectPermissionField.Everyone => ObjectPermissionBits.Copy | ObjectPermissionBits.Move,
                ObjectPermissionField.NextOwner => ObjectPermissionBits.Modify | ObjectPermissionBits.Copy | ObjectPermissionBits.Transfer,
                _ => throw new ArgumentOutOfRangeException(nameof(change)),
            };
            if (change.Mask == ObjectPermissionBits.None || (change.Mask & ~allowed) != ObjectPermissionBits.None)
            {
                throw new ArgumentException("The permission mask is empty or unsupported for this field.", nameof(change));
            }
            if (change.RequiresOverride && change.Override == false)
            {
                throw new ArgumentException("This change of the Base or Owner permission row requires Override.", nameof(change));
            }

            return _client.GetConnectedSession().Objects.SetPermissionsAsync(objectId, change, cancellationToken);
        }

        /// <summary>Applies one permission change to several roots in one ObjectPermissions message per region.</summary>
        public Task<IReadOnlyList<ObjectProperties>> SetPermissionsAsync(IReadOnlyList<Guid> objectIds, ObjectPermissionChange change, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            ArgumentNullException.ThrowIfNull(change);
            ValidateObjectIdBatch(objectIds);
            if (change.Mask == ObjectPermissionBits.None)
            {
                throw new ArgumentException("The permission mask is empty.", nameof(change));
            }

            return _client.GetConnectedSession().Objects.SetPermissionsBatchAsync(objectIds, change, cancellationToken);
        }

        public Task<ObjectLinksetSnapshot> LinkAsync(Guid rootId, IReadOnlyList<Guid> childRootIds, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(rootId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(childRootIds);
            Guid[] ids = [rootId, .. childRootIds];
            ValidatePartIds(ids, minimum: 2, maximum: 256);
            return _client.GetConnectedSession().Objects.LinkAsync(ids, cancellationToken);
        }

        /// <summary>Saves an owned copyable world root into ordinary personal inventory while retaining the world object.</summary>
        /// <remarks>Requires a new uniquely matching owned item and world retention, not an ACK. Asset identity can remain unavailable.
        /// Avoid concurrent same-name/creator inventory creation or source edits: simulators need not echo the request ID.
        /// After an ambiguous failure, inspect the destination before retrying.</remarks>
        public Task<InventoryItem> TakeCopyAsync(Guid objectId, Guid destinationFolderId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(destinationFolderId, Guid.Empty);
            _client.Rlv.DemandTakeCopy(objectId);
            return _client.GetConnectedSession().TakeObjectCopyAsync(objectId, destinationFolderId, cancellationToken);
        }

        /// <summary>Takes a whole linkset apart: every part becomes an object of its own.</summary>
        /// <returns>The former root first, then the other parts in link order.</returns>
        public Task<IReadOnlyList<WorldObjectSnapshot>> UnlinkLinksetAsync(Guid rootId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(rootId, Guid.Empty);
            return _client.GetConnectedSession().Objects.UnlinkLinksetAsync(rootId, cancellationToken);
        }

        /// <summary>Separates these parts from their object. Only the named ones: a root named alone leaves the others linked to each other.</summary>
        public Task<IReadOnlyList<WorldObjectSnapshot>> UnlinkAsync(IReadOnlyList<Guid> objectIds, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            var ids = objectIds.ToArray();
            ValidatePartIds(ids, minimum: 1, maximum: 256);
            return _client.GetConnectedSession().Objects.UnlinkAsync(ids, cancellationToken);
        }

        private static void ValidatePartIds(IReadOnlyList<Guid> ids, int minimum, int maximum = 254)
        {
            if (ids.Count < minimum || ids.Count > maximum || ids.Contains(Guid.Empty) == true || ids.Distinct().Count() != ids.Count)
            {
                throw new ArgumentException($"Supply {minimum} to {maximum} distinct nonempty object IDs.", nameof(ids));
            }
        }

        private static void ValidateObjectIdBatch(IReadOnlyList<Guid> ids)
        {
            if (ids.Count is 0 or > 254 || ids.Contains(Guid.Empty) == true)
            {
                throw new ArgumentException("Supply 1-254 nonempty object IDs.", nameof(ids));
            }
        }

        /// <summary>
        /// Sets a preset building-block shape. Custom (non-preset) volumes are refused so their parameters are not lost.
        /// A sculpted prim drops its sculpt entry first, as LLPanelObject's base-type commit does for any type other than
        /// Sculpted (llpanelobject.cpp:1252-1257), then takes the preset volume as full shape parameters.
        /// </summary>
        public async Task<WorldObjectSnapshot> SetPrimitiveKindAsync(Guid objectId, PrimitiveKind kind, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            if (Enum.IsDefined(kind) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(kind));
            }

            var session = _client.GetConnectedSession();
            if (session.Objects.GetStateSnapshot(objectId)?.ExtraParams?.Sculpt is not null)
            {
                await session.ClearObjectSculptAsync(objectId, cancellationToken).ConfigureAwait(false);
                return await session.Objects.SetShapeParametersAsync(objectId, ObjectController.PresetShapeParameters(kind), cancellationToken).ConfigureAwait(false);
            }

            return await session.Objects.SetPrimitiveKindAsync(objectId, kind, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>SCULPT_DEFAULT_TEXTURE (llprimitive.cpp:121), the map a new sculpt starts with.</summary>
        public static readonly Guid DefaultSculptTexture = new("be293869-d0d9-0a69-5989-ad27f1946fd4");

        /// <summary>LL_SCULPT_TYPE_SPHERE, the stitching a new sculpt starts with (LLSculptParams::LLSculptParams).</summary>
        public const byte DefaultSculptType = 1;

        /// <summary>
        /// The volume a Sculpted base type sends: circle profile and path with every other parameter reset and a
        /// (1, 0.5) path scale (LLPanelObject::getVolumeParams MI_SCULPT, llpanelobject.cpp:1316-1319, 1543-1557).
        /// </summary>
        public static ObjectShapeParameters SculptBaseShape { get; } = new() { PathCurve = 0x20, ProfileCurve = 0, PathScaleY = 150 };

        /// <summary>
        /// Turns a prim into a sculpt, as choosing Sculpted in the Object tab does: the sculpt volume parameters, then the
        /// sculpt entry (<paramref name="sculpt"/>, or the default map with sphere stitching). Both are confirmed by readback.
        /// </summary>
        public async Task<WorldObjectSnapshot> MakeSculptedAsync(Guid objectId, ObjectSculpt? sculpt = null, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            var session = _client.GetConnectedSession();
            await session.Objects.SetShapeParametersAsync(objectId, SculptBaseShape, cancellationToken).ConfigureAwait(false);
            return await session.SetObjectSculptAsync(objectId, sculpt ?? new ObjectSculpt(DefaultSculptTexture, DefaultSculptType), cancellationToken).ConfigureAwait(false);
        }

        public Task<WorldObjectSnapshot> SetMaterialAsync(Guid objectId, ObjectMaterial material, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            if (Enum.IsDefined(material) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(material));
            }

            return _client.GetConnectedSession().Objects.SetMaterialAsync(objectId, material, cancellationToken);
        }

        /// <summary>
        /// Puts a personal script into a modifiable world root. A script one may copy and change is confirmed by its source, its run state
        /// and the kept original; any other by the object's contents only, with no <see cref="ObjectScriptInsertionResult.State"/>.
        /// A no-copy script leaves the inventory.
        /// </summary>

        public Task<ObjectScriptInsertionResult> InsertScriptAsync(Guid objectId, Guid inventoryItemId, bool running = false, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(inventoryItemId, Guid.Empty);
            var session = _client.GetConnectedSession();
            return RlvClient.Then(_client.Rlv.DemandInventoryDropAsync(objectId, cancellationToken), () => session.InsertPersonalScriptAsync(objectId, inventoryItemId, running, cancellationToken));
        }

        /// <summary>Creates a gesture item inside an owned modifiable world root through CreateTaskInventoryItem.</summary>
        public Task<ObjectInventoryItem> CreateGestureAsync(Guid objectId, string name, string description = "", CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            name = InventoryNames.Usable(name);
            description = InventoryNames.UsableDescription(description);
            return _client.GetConnectedSession().CreateObjectGestureAsync(objectId, name, description, cancellationToken);
        }

        /// <summary>Creates an empty notecard item inside an owned modifiable world root through CreateTaskInventoryItem.</summary>
        public Task<ObjectInventoryItem> CreateNotecardAsync(Guid objectId, string name, string description = "", CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            name = InventoryNames.Usable(name);
            description = InventoryNames.UsableDescription(description);
            return _client.GetConnectedSession().CreateObjectNotecardAsync(objectId, name, description, cancellationToken);
        }

        /// <summary>Creates a material item inside an owned modifiable world root through CreateTaskInventoryItem.</summary>
        public Task<ObjectInventoryItem> CreateMaterialAsync(Guid objectId, string name, string description = "", CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            name = InventoryNames.Usable(name);
            description = InventoryNames.UsableDescription(description);
            return _client.GetConnectedSession().CreateObjectMaterialAsync(objectId, name, description, cancellationToken);
        }

        /// <summary>Creates a settings item inside an owned modifiable world root through CreateTaskInventoryItem.</summary>
        public Task<ObjectInventoryItem> CreateSettingsAsync(Guid objectId, string name, string description = "", CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            name = InventoryNames.Usable(name);
            description = InventoryNames.UsableDescription(description);
            return _client.GetConnectedSession().CreateObjectSettingsAsync(objectId, name, description, cancellationToken);
        }

        /// <summary>Copies an owned copyable personal gesture into an owned modifiable world root as a new task item.</summary>
        public Task<ObjectInventoryItem> InsertGestureAsync(Guid objectId, Guid inventoryItemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(inventoryItemId, Guid.Empty);
            var session = _client.GetConnectedSession();
            return RlvClient.Then(_client.Rlv.DemandInventoryDropAsync(objectId, cancellationToken), () => session.InsertPersonalGestureAsync(objectId, inventoryItemId, cancellationToken));
        }

        /// <summary>Copies an owned copyable personal material into an owned modifiable world root as a new task item.</summary>
        public Task<ObjectInventoryItem> InsertMaterialAsync(Guid objectId, Guid inventoryItemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(inventoryItemId, Guid.Empty);
            var session = _client.GetConnectedSession();
            return RlvClient.Then(_client.Rlv.DemandInventoryDropAsync(objectId, cancellationToken), () => session.InsertPersonalMaterialAsync(objectId, inventoryItemId, cancellationToken));
        }

        /// <summary>Copies an owned copyable personal settings item into an owned modifiable world root as a new task item.</summary>
        public Task<ObjectInventoryItem> InsertSettingsAsync(Guid objectId, Guid inventoryItemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(inventoryItemId, Guid.Empty);
            var session = _client.GetConnectedSession();
            return RlvClient.Then(_client.Rlv.DemandInventoryDropAsync(objectId, cancellationToken), () => session.InsertPersonalSettingsAsync(objectId, inventoryItemId, cancellationToken));
        }
        /// <summary>Saves a world gesture item through UpdateGestureTaskInventory and confirms the new asset id.</summary>
        public Task<Guid> SaveGestureAsync(Guid objectId, Guid itemId, Protocol.GestureFile gesture, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return _client.GetConnectedSession().SaveObjectGestureAsync(objectId, itemId, gesture, cancellationToken);
        }

        /// <summary>Saves a world material item through UpdateMaterialTaskInventory and confirms the new asset id.</summary>
        public Task<Guid> SaveMaterialAsync(Guid objectId, Guid itemId, Protocol.MaterialAsset material, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return _client.GetConnectedSession().SaveObjectMaterialAsync(objectId, itemId, material, cancellationToken);
        }

        /// <summary>Saves a settings item inside an object through UpdateSettingsTaskInventory; read the item back to confirm the new asset id.</summary>
        public Task<Guid> SaveSettingsAsync(Guid objectId, Guid itemId, Protocol.LlsdXml.Value settings, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return _client.GetConnectedSession().SaveObjectSettingsAsync(objectId, itemId, settings, cancellationToken);
        }

        /// <summary>Reads a world gesture item's asset through an authorized transfer.</summary>
        public Task<ObjectGestureAsset> GetGestureAsync(Guid objectId, Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return _client.GetConnectedSession().GetObjectGestureAsync(objectId, itemId, cancellationToken);
        }

        /// <summary>Reads a world material item's asset through an authorized transfer.</summary>
        public Task<ObjectMaterialAsset> GetMaterialAsync(Guid objectId, Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return _client.GetConnectedSession().GetObjectMaterialAsync(objectId, itemId, cancellationToken);
        }

        /// <summary>Reads a world settings item's asset through an authorized transfer.</summary>
        public Task<ObjectSettingsAsset> GetSettingsAsync(Guid objectId, Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return _client.GetConnectedSession().GetObjectSettingsAsync(objectId, itemId, cancellationToken);
        }
        /// <summary>Copies an owned copyable plain personal notecard into an owned modifiable world root and confirms exact assets and original retention.</summary>
        public Task<ObjectInventoryItem> InsertNotecardAsync(Guid objectId, Guid inventoryItemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(inventoryItemId, Guid.Empty);
            var session = _client.GetConnectedSession();
            return RlvClient.Then(_client.Rlv.DemandInventoryDropAsync(objectId, cancellationToken), () => session.InsertPersonalNotecardAsync(objectId, inventoryItemId, cancellationToken));
        }

        /// <summary>Downloads an owned copyable task notecard as strict plain version-2 text, without embedded inventory.</summary>
        /// <summary>
        /// Replaces an owned task notecard's text through UpdateNotecardTaskInventory and confirms the new asset id by
        /// reading the task inventory again.
        /// </summary>
        public Task<ObjectNotecard> SaveNotecardAsync(Guid objectId, Guid itemId, string text, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(text);
            return _client.GetConnectedSession().SaveObjectNotecardAsync(objectId, itemId, text, cancellationToken);
        }
        public Task<ObjectNotecard> GetNotecardAsync(Guid objectId, Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return _client.GetConnectedSession().GetObjectNotecardAsync(objectId, itemId, cancellationToken);
        }

        public Task<InventoryItem> CopyInventoryItemAsync(Guid objectId, Guid itemId, Guid destinationFolderId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(destinationFolderId, Guid.Empty);
            return _client.GetConnectedSession().CopyObjectInventoryItemAsync(objectId, itemId, destinationFolderId, cancellationToken);
        }

        /// <summary>
        /// Moves a task-inventory item to a personal folder with the viewer's MoveTaskInventory request. Copyable items
        /// are copied and retained; non-copyable items are removed from the object and must disappear from task inventory.
        /// </summary>
        public Task<InventoryItem> MoveInventoryItemAsync(Guid objectId, Guid itemId, Guid destinationFolderId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(destinationFolderId, Guid.Empty);
            return _client.GetConnectedSession().MoveObjectInventoryItemAsync(objectId, itemId, destinationFolderId, cancellationToken);
        }

        public Task<WorldObjectSnapshot> SetClickActionAsync(Guid objectId, ObjectClickAction action, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            if (Enum.IsDefined(action) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(action));
            }
            return _client.GetConnectedSession().Objects.SetClickActionAsync(objectId, action, cancellationToken);
        }

        /// <summary>Sets the same click action on every prim of the linkset in one ObjectClickAction per region.</summary>
        public Task<IReadOnlyList<WorldObjectSnapshot>> SetLinksetClickActionAsync(Guid objectId, ObjectClickAction action, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            if (Enum.IsDefined(action) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(action));
            }

            return _client.GetConnectedSession().Objects.SetLinksetClickActionAsync(objectId, action, cancellationToken);
        }

        /// <summary>Sets the same click action on several nodes, including linked children, in one ObjectClickAction per region.</summary>
        public Task<IReadOnlyList<WorldObjectSnapshot>> SetClickActionsAsync(IReadOnlyList<Guid> objectIds, ObjectClickAction action, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            ValidateObjectIdBatch(objectIds);
            if (Enum.IsDefined(action) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(action));
            }

            return _client.GetConnectedSession().Objects.SetClickActionsAsync(objectIds, action, cancellationToken);
        }

        /// <summary>Sets an owned modifiable root's for-sale state and confirms the properties readback.</summary>
        /// <summary>
        /// Buys an object for sale with the viewer's ObjectBuy message and returns the buyer's MoneyBalanceReply. Re-read
        /// <see cref="GetPropertiesAsync"/> afterwards: the ownership change is the completion evidence, not the reply alone.
        /// When <paramref name="salePrice"/> is null the price the owner published is used.
        /// </summary>
        public async Task<MoneyBalance> BuyAsync(
            Guid objectId,
            ObjectSaleType? saleType = null,
            int? salePrice = null,
            Guid categoryId = default,
            bool wearNewClothing = false,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            _client.Rlv.DemandBuy();
            var type = saleType;
            var price = salePrice;
            if (type is null || price is null)
            {
                var properties = await GetPropertiesAsync(objectId, cancellationToken).ConfigureAwait(false);
                type ??= Enum.IsDefined(typeof(ObjectSaleType), properties.SaleType)
                    ? (ObjectSaleType)properties.SaleType
                    : throw new ObjectException("ObjectSaleTypeUnavailable", objectId);
                price ??= properties.SalePrice;
            }

            var session = _client.GetConnectedSession();
            if (wearNewClothing == true)
            {
                if (type != ObjectSaleType.Contents)
                {
                    throw new ArgumentException("Wear-new-clothing applies only to a contents purchase.", nameof(wearNewClothing));
                }

                session.RequestWearNewClothingOnNextInventoryUpdate();
            }

            var snapshot = GetObserved().FirstOrDefault(item => item.Id == objectId)
                ?? throw new ObjectException("ObjectNotObserved", objectId);

            // The viewer packs the selection root (pushroots, llselectmgr.cpp:4826-4848).
            if (snapshot.ParentLocalId != 0)
            {
                if (session.Objects.TryGetRoot(objectId, out var root) == false)
                {
                    throw new ObjectException("ObjectBuyRootNotObserved", objectId);
                }

                snapshot = root;
            }

            if (categoryId == Guid.Empty && session.CurrentLogin?.Inventory is { } inventory)
            {
                // LLFloaterBuy uses the Objects folder; LLFloaterBuyContents uses the inventory root.
                categoryId = type.Value == ObjectSaleType.Contents
                    ? inventory.RootId
                    : inventory.Folders.FirstOrDefault(folder => folder.PreferredType == 6)?.Id ?? Guid.Empty;
            }

            return await session.BuyObjectAsync(snapshot.RegionHandle, snapshot.LocalId, type.Value, price.Value, categoryId, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Arms the viewer's wear-new-clothing state used by the contents-buy checkbox: the next inventory update's
        /// wearable rows are added to the outfit (llinventorymodel.cpp:297-308,4545-4561).
        /// </summary>
        public void RequestWearNewClothingOnNextInventoryUpdate()
        {
            _client.GetConnectedSession().RequestWearNewClothingOnNextInventoryUpdate();
        }
        public Task<ObjectProperties> SetSaleInfoAsync(Guid objectId, ObjectSale sale, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(sale);
            if (Enum.IsDefined(sale.Type) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(sale), "Use a defined sale type.");
            }
            if (sale.Price < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(sale), "Use a non-negative sale price.");
            }

            return _client.GetConnectedSession().Objects.SetSaleInfoAsync(objectId, sale, cancellationToken);
        }

        /// <summary>Sets the same for-sale state on several roots in one ObjectSaleInfo per region.</summary>
        public Task<IReadOnlyList<ObjectProperties>> SetSaleInfosAsync(IReadOnlyList<Guid> objectIds, ObjectSale sale, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            ArgumentNullException.ThrowIfNull(sale);
            ValidateObjectIdBatch(objectIds);
            if (Enum.IsDefined(sale.Type) == false || sale.Price < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(sale));
            }

            return _client.GetConnectedSession().Objects.SetSaleInfosAsync(objectIds, sale, cancellationToken);
        }

        /// <summary>Drags an owned modifiable object or linked child part toward a region position and requires observed movement.</summary>
        public Task<WorldObjectSnapshot> DragAsync(Guid objectId, Vector3 destination, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ValidatePosition(destination);
            return _client.GetConnectedSession().Objects.DragAsync(objectId, destination, cancellationToken);
        }

        /// <summary>Drags with the caller's pick SurfaceInfo on the grab, updates and release, as the viewer's grab tool sends.</summary>
        public Task<WorldObjectSnapshot> DragAsync(Guid objectId, Vector3 destination, TouchSurfaceInfo surface, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ValidatePosition(destination);
            _client.Rlv.DemandTouch(objectId);
            return _client.GetConnectedSession().Objects.DragAsync(objectId, destination, cancellationToken, surface);
        }

        /// <summary>
        /// Starts a viewer grab on a clicked part and sends ObjectGrab. Movement follows through
        /// <see cref="UpdateGrabAsync"/>; the release (<see cref="EndGrabAsync"/>) is also the touch that a
        /// scripted object receives for a click. Unlike <see cref="DragAsync"/> this does not wait for a
        /// readback: the caller streams the pointer like LLToolGrab.
        /// </summary>
        public Task<ObjectGrabSession> BeginGrabAsync(Guid objectId, TouchSurfaceInfo? surface = null, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            _client.Rlv.DemandTouch(objectId);
            return _client.GetConnectedSession().Objects.BeginGrabAsync(objectId, surface, cancellationToken);
        }

        /// <summary>
        /// Sends one ObjectGrabUpdate toward a region-space grab point: the point the root center is dragged
        /// toward, with the milliseconds since the previous update as the viewer sends them
        /// (lltoolgrab.cpp:617-700).
        /// </summary>
        public Task UpdateGrabAsync(ObjectGrabSession session, Vector3 grabPosition, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(session);
            ValidatePosition(grabPosition);
            return _client.GetConnectedSession().Objects.UpdateGrabAsync(session, grabPosition, cancellationToken);
        }

        /// <summary>Ends a grab with ObjectDeGrab. Safe to call once per session; always close a began grab.</summary>
        public Task EndGrabAsync(ObjectGrabSession session, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(session);
            cancellationToken.ThrowIfCancellationRequested();
            return _client.GetConnectedSession().Objects.EndGrabAsync(session);
        }

        /// <summary>
        /// Sets one face texture (or every face with <paramref name="face"/> -1) on a modifiable object while preserving the
        /// other texture-entry fields.
        /// </summary>
        public Task<ObjectSurface> SetSurfaceTextureAsync(Guid objectId, int face, Guid textureId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfLessThan(face, -1);
            ArgumentOutOfRangeException.ThrowIfEqual(textureId, Guid.Empty);
            return _client.GetConnectedSession().Objects.SetSurfaceTextureAsync(objectId, face, textureId, cancellationToken);
        }

        /// <summary>
        /// Replaces one texture id with another on every face of an owned modifiable object in one update (local texture
        /// refresh/removal). Returns the number of faces changed; 0 sends nothing.
        /// </summary>
        public Task<int> ReplaceSurfaceTextureAsync(Guid objectId, Guid oldTextureId, Guid newTextureId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(oldTextureId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(newTextureId, Guid.Empty);
            return _client.GetConnectedSession().Objects.ReplaceSurfaceTextureAsync(objectId, oldTextureId, newTextureId, cancellationToken);
        }

        /// <summary>Reads one face's full texture-entry fields from the observed object (selecting it for the face count).</summary>
        public Task<ObjectSurfaceFace> GetSurfaceFaceAsync(Guid objectId, int face, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfNegative(face);
            return _client.GetConnectedSession().Objects.GetSurfaceFaceAsync(objectId, face, cancellationToken);
        }

        /// <summary>Reads the texture-entry fields of every face, in face order.</summary>
        public Task<IReadOnlyList<ObjectSurfaceFace>> GetSurfaceFacesAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().Objects.GetSurfaceFacesAsync(objectId, cancellationToken);
        }

        /// <summary>
        /// Replaces every texture-entry field on one face and requires matching TE readback, like the viewer's
        /// sendTEUpdate after llpanelface edits (llviewerobject.cpp:5311-5337).
        /// </summary>
        public Task<ObjectSurfaceFace> SetSurfaceFaceAsync(Guid objectId, int face, ObjectSurfaceFace value, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfNegative(face);
            ArgumentNullException.ThrowIfNull(value);
            return _client.GetConnectedSession().Objects.SetSurfaceFaceAsync(objectId, face, value, cancellationToken);
        }

        /// <summary>
        /// Replaces the whole texture entry: one value for each face the prim has, in order. Requires matching readback.
        /// </summary>
        public Task SetSurfaceFacesAsync(Guid objectId, IReadOnlyList<ObjectSurfaceFace> faces, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(faces);
            ArgumentOutOfRangeException.ThrowIfZero(faces.Count);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(faces.Count, ObjectSurfaceCodec.MaximumFaceCount);
            return _client.GetConnectedSession().Objects.SetSurfaceFacesAsync(objectId, faces, cancellationToken);
        }

        /// <summary>Edits an owned modifiable root's packed viewer volume parameters and requires matching full-state readback.</summary>
        public Task<WorldObjectSnapshot> SetShapeParametersAsync(Guid objectId, ObjectShapeParameters shape, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(shape);
            return _client.GetConnectedSession().Objects.SetShapeParametersAsync(objectId, shape, cancellationToken);
        }

        /// <summary>
        /// Sends the viewer's raw ObjectOwner header: a null owner with a group deeds to that group, a null owner and group
        /// releases ownership, and a non-null owner claims it. Requires object-deed group power for deeding.
        /// </summary>
        public Task<ObjectProperties> SetOwnerAsync(Guid objectId, Guid ownerId, Guid groupId, CancellationToken cancellationToken = default, bool bypassPermissions = false)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            if (ownerId != Guid.Empty && groupId != Guid.Empty && ownerId != groupId)
            {
                throw new ArgumentException("An agent owner cannot be combined with an unrelated group; clear the group or deed the object to it.", nameof(groupId));
            }

            return _client.GetConnectedSession().Objects.SetOwnerAsync(objectId, ownerId, groupId, bypassPermissions, cancellationToken);
        }

        /// <summary>Claims, deeds or releases several roots with one ObjectOwner header per region.</summary>
        public Task<IReadOnlyList<ObjectProperties>> SetOwnersAsync(IReadOnlyList<Guid> objectIds, Guid ownerId, Guid groupId,
            CancellationToken cancellationToken = default, bool bypassPermissions = false)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            ValidateObjectIdBatch(objectIds);
            if (ownerId != Guid.Empty && groupId != Guid.Empty && ownerId != groupId)
            {
                throw new ArgumentException("An agent owner cannot be combined with an unrelated group.", nameof(groupId));
            }

            return _client.GetConnectedSession().Objects.SetOwnerBatchAsync(objectIds, ownerId, groupId, bypassPermissions, cancellationToken);
        }

        /// <summary>Claims an owned root for the logged-in agent, optionally associating it with a group.</summary>
        public Task<ObjectProperties> ClaimAsync(Guid objectId, Guid? groupId = null, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return SetOwnerAsync(objectId, _client.GetConnectedSession().AgentId, groupId ?? Guid.Empty, cancellationToken);
        }

        /// <summary>Deeds an owned root to a group with the viewer's null-owner header; needs object-deed power in that group.</summary>
        public Task<ObjectProperties> DelegateToGroupAsync(Guid objectId, Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            return SetOwnerAsync(objectId, Guid.Empty, groupId, cancellationToken);
        }

        /// <summary>Releases ownership with the viewer's null owner and null group; estate or god powers normally apply.</summary>
        public Task<ObjectProperties> ReleaseOwnershipAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return SetOwnerAsync(objectId, Guid.Empty, Guid.Empty, cancellationToken);
        }

        /// <summary>Attaches an owned world root to an attachment point and confirms that it became an attachment.</summary>
        public Task<WorldObjectSnapshot> AttachAsync(Guid objectId, AttachmentPoint point, Quaternion? rotation = null, bool addToExisting = true, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            _client.Rlv.DemandAttachFromWorld(point);
            var session = _client.GetConnectedSession();
            var add = addToExisting || _client.Rlv.ReplacesOnlyUnlocked(session, objectId);
            return session.AttachObjectAsync(objectId, point, rotation, add, cancellationToken);
        }

        /// <summary>Attaches several world roots in one ObjectAttach per region, preserving each root's rotation.</summary>
        public Task<IReadOnlyList<WorldObjectSnapshot>> AttachAsync(IReadOnlyList<Guid> objectIds, AttachmentPoint point, bool addToExisting = true, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            _client.Rlv.DemandAttachFromWorld(point);
            var session = _client.GetConnectedSession();
            var add = addToExisting || objectIds.Count(id => _client.Rlv.ReplacesOnlyUnlocked(session, id)) != 0;
            return session.AttachObjectsAsync(objectIds, point, add, cancellationToken);
        }

        /// <summary>Drops an attachment as a world root at its current position and confirms the parent is cleared.</summary>
        public Task<WorldObjectSnapshot> DropAttachmentAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            var session = _client.GetConnectedSession();
            return RlvClient.Then(
                _client.Rlv.DemandDetachObjectsAsync([objectId], cancellationToken),
                () => session.DropAttachmentAsync(objectId, cancellationToken));
        }

        /// <summary>Drops several attachments in one ObjectDrop per region, using each linkset's root local id.</summary>
        public Task<bool> DropAttachmentsAsync(IReadOnlyList<Guid> objectIds, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            var session = _client.GetConnectedSession();
            return RlvClient.Then(
                _client.Rlv.DemandDetachObjectsAsync(objectIds, cancellationToken),
                () => session.DropAttachmentsAsync(objectIds, cancellationToken));
        }

        /// <summary>Detaches attachment linkset roots with ObjectDetach; the worn object is dropped and its inventory item is unchanged.</summary>
        public Task DetachAttachmentAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            var session = _client.GetConnectedSession();
            return RlvClient.Then(
                _client.Rlv.DemandDetachObjectsAsync([objectId], cancellationToken),
                () => session.DetachAttachmentAsync(objectId, cancellationToken));
        }

        /// <summary>
        /// Detaches a worn attachment into inventory by its inventory item id with DetachAttachmentIntoInv,
        /// the viewer's outfit-removal path (LLVOAvatarSelf::detachAttachmentIntoInventory). The simulator
        /// removes the object and keeps the item in inventory; no reply identifies the item.
        /// </summary>
        public Task DetachAttachmentIntoInventoryAsync(Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            var session = _client.GetConnectedSession();
            return RlvClient.Then(
                _client.Rlv.DemandRemoveAsync([itemId], cancellationToken),
                () => session.DetachAttachmentIntoInventoryAsync(itemId, cancellationToken));
        }

        /// <summary>Detaches several attachments in one ObjectDetach per region, using each linkset's root local id.</summary>
        public Task DetachAttachmentsAsync(IReadOnlyList<Guid> objectIds, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            var session = _client.GetConnectedSession();
            return RlvClient.Then(
                _client.Rlv.DemandDetachObjectsAsync(objectIds, cancellationToken),
                () => session.DetachAttachmentsAsync(objectIds, cancellationToken));
        }
        /// <summary>Requests the hover/pay identity document for one object and waits for its matching reply.</summary>
        public Task<ObjectPropertiesFamily> GetPropertiesFamilyAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().GetObjectPropertiesFamilyAsync(objectId, cancellationToken);
        }

        /// <summary>
        /// Requests family metadata with the viewer's RequestFlags; use Pay to mirror the pay-object flow and its owner
        /// auto-unmute, or ComplaintReport for the reporter pick.
        /// </summary>
        public Task<ObjectPropertiesFamily> GetPropertiesFamilyAsync(Guid objectId, uint requestFlags, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().GetObjectPropertiesFamilyAsync(objectId, requestFlags, cancellationToken);
        }

        /// <summary>Sets the object's group association, or clears it with an empty ID.</summary>
        public Task<ObjectProperties> SetGroupAsync(Guid objectId, Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().Objects.SetGroupAsync(objectId, groupId, cancellationToken);
        }

        /// <summary>Sets the same group association on several roots in one ObjectGroup per region.</summary>
        public Task<IReadOnlyList<ObjectProperties>> SetGroupsAsync(IReadOnlyList<Guid> objectIds, Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            ValidateObjectIdBatch(objectIds);
            return _client.GetConnectedSession().Objects.SetGroupsAsync(objectIds, groupId, cancellationToken);
        }


        /// <summary>Toggles the search-inclusion object flag and confirms it through full-update flags.</summary>
        /// <summary>Reads the object's pay price and quick-pay buttons; no money moves.</summary>
        public Task<ObjectPayPrice> GetPayPriceAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().GetPayPriceAsync(objectId, cancellationToken);
        }

        /// <summary>Starts the viewer's spin tool on an owned modifiable object.</summary>
        public Task StartSpinAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().StartSpinAsync(objectId, cancellationToken);
        }

        /// <summary>Applies one spin step; the simulator broadcasts the new rotation through object updates.</summary>
        /// <summary>
        /// Composes one spin-tool delta onto the rotation captured by StartSpinAsync: yaw around global up and pitch around
        /// the caller-supplied camera-left axis. Returns the absolute rotation sent to the simulator.
        /// </summary>
        public Task<System.Numerics.Quaternion> SpinByAsync(Guid objectId, float yawRadians, float pitchRadians, System.Numerics.Vector3 pitchAxis, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().SpinByAsync(objectId, yawRadians, pitchRadians, pitchAxis, cancellationToken);
        }

        public Task SpinToAsync(Guid objectId, System.Numerics.Quaternion rotation, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().SpinToAsync(objectId, rotation, cancellationToken);
        }

        /// <summary>Stops spinning the object; the last applied rotation stays.</summary>
        public Task StopSpinAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().StopSpinAsync(objectId, cancellationToken);
        }
        /// <summary>Sets one face's PBR material override JSON through the ModifyMaterialParams capability.</summary>
        public Task SetMaterialOverrideAsync(Guid objectId, int face, string gltfJson, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfNegative(face);
            ArgumentNullException.ThrowIfNull(gltfJson);
            return _client.GetConnectedSession().SetMaterialOverrideAsync(objectId, face, gltfJson, cancellationToken);
        }

        /// <summary>Clears one face's PBR material override.</summary>
        public Task ClearMaterialOverrideAsync(Guid objectId, int face, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfNegative(face);
            return _client.GetConnectedSession().ClearMaterialOverrideAsync(objectId, face, cancellationToken);
        }

        /// <summary>Applies glTF overrides to up to 255 faces in one ModifyMaterialParams request.</summary>
        public Task SetMaterialOverridesAsync(IReadOnlyList<ObjectMaterialFaceUpdate> updates, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(updates);
            return _client.GetConnectedSession().SetMaterialOverridesAsync(updates, cancellationToken);
        }

        /// <summary>Applies a stored material asset to a face, optionally with an override document.</summary>
        public Task ApplyMaterialAssetAsync(Guid objectId, int face, Guid assetId, string? gltfJson = null, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(assetId, Guid.Empty);
            return _client.GetConnectedSession().ApplyMaterialAssetAsync(objectId, face, assetId, gltfJson, cancellationToken);
        }

        /// <summary>Applies material assets to up to 255 faces in one ModifyMaterialParams request.</summary>
        public Task ApplyMaterialAssetsAsync(IReadOnlyList<ObjectMaterialAssetUpdate> updates, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(updates);
            return _client.GetConnectedSession().ApplyMaterialAssetsAsync(updates, cancellationToken);
        }
        /// <summary>Reads every face's media settings through the ObjectMedia capability.</summary>
        public Task<Protocol.Http.ObjectMedia> GetMediaAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().GetObjectMediaAsync(objectId, cancellationToken);
        }

        /// <summary>Replaces every face's media settings and confirms them through a fresh read.</summary>
        public Task<Protocol.Http.ObjectMedia> SetMediaAsync(Guid objectId, IReadOnlyList<Protocol.Http.ObjectMediaEntry> faces, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(faces);
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().SetObjectMediaAsync(objectId, faces, cancellationToken);
        }

        /// <summary>Asks the region to navigate one media face to a URL; the simulator broadcasts the new URL.</summary>
        public Task<Protocol.Http.ObjectMediaNavigateResult> NavigateMediaAsync(Guid objectId, int face, string url, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfNegative(face);
            ArgumentNullException.ThrowIfNull(url);
            return _client.GetConnectedSession().NavigateObjectMediaAsync(objectId, face, url, cancellationToken);
        }
        public Task<WorldObjectSnapshot> SetIncludeInSearchAsync(Guid objectId, bool includeInSearch, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().Objects.SetIncludeInSearchAsync(objectId, includeInSearch, cancellationToken);
        }

        /// <summary>
        /// Toggles search inclusion on several roots with the viewer's preceding ObjectFlagUpdate and one packed
        /// ObjectIncludeInSearch per region.
        /// </summary>
        public Task<IReadOnlyList<WorldObjectSnapshot>> SetIncludeInSearchAsync(IReadOnlyList<Guid> objectIds, bool includeInSearch, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            ValidateObjectIdBatch(objectIds);
            return _client.GetConnectedSession().Objects.SetIncludeInSearchBatchAsync(objectIds, includeInSearch, cancellationToken);
        }
        /// <summary>Duplicates an owned copyable root with a region-local offset and returns the new owned root.</summary>
        /// <summary>
        /// Duplicates several roots with one ObjectDuplicate per region (254 roots per packet) and waits for every new owned
        /// root. Offset duplicates are matched near each source plus the offset; ray duplicates are accepted as they arrive.
        /// </summary>
        public Task<IReadOnlyList<WorldObjectSnapshot>> DuplicateObjectsAsync(IReadOnlyList<Guid> objectIds, Vector3 offset, bool selectCopies = true, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            if (objectIds.Count == 0 || objectIds.Contains(Guid.Empty) == true || objectIds.Distinct().Count() != objectIds.Count)
            {
                throw new ArgumentException("Supply distinct nonempty object ids.", nameof(objectIds));
            }

            return _client.GetConnectedSession().DuplicateObjectsAsync(objectIds, offset, selectCopies, cancellationToken);
        }

        /// <summary>Duplicates several roots along the create-tool ray, one region packet at a time, and waits for every copy.</summary>
        public Task<IReadOnlyList<WorldObjectSnapshot>> DuplicateObjectsOnRayAsync(IReadOnlyList<Guid> objectIds,
            ObjectDuplicateRay ray, bool selectCopies = true, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            ArgumentNullException.ThrowIfNull(ray);
            if (objectIds.Count == 0 || objectIds.Contains(Guid.Empty) == true || objectIds.Distinct().Count() != objectIds.Count)
            {
                throw new ArgumentException("Supply distinct nonempty object ids.", nameof(objectIds));
            }

            return _client.GetConnectedSession().DuplicateObjectsOnRayAsync(objectIds, ray, selectCopies, cancellationToken);
        }

        public Task<WorldObjectSnapshot> DuplicateAsync(Guid objectId, Vector3 offset, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().DuplicateObjectAsync(objectId, offset, cancellationToken);
        }

        public Task<WorldObjectSnapshot> DuplicateAsync(Guid objectId, Vector3 offset, bool selectCopy, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().DuplicateObjectAsync(objectId, offset, selectCopy, cancellationToken);
        }

        /// <summary>Duplicates an owned copyable root along the create tool's ray; the server decides the final placement.</summary>
        public Task<WorldObjectSnapshot> DuplicateOnRayAsync(Guid objectId, ObjectDuplicateRay ray, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(ray);
            return _client.GetConnectedSession().DuplicateObjectOnRayAsync(objectId, ray, cancellationToken);
        }

        public Task<WorldObjectSnapshot> DuplicateOnRayAsync(Guid objectId, ObjectDuplicateRay ray, bool selectCopy, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(ray);
            return _client.GetConnectedSession().DuplicateObjectOnRayAsync(objectId, ray, selectCopy, cancellationToken);
        }
        /// <summary>Enables the object light extra parameter and confirms the packed values through full-update readback.</summary>
        public Task<WorldObjectSnapshot> SetLightAsync(Guid objectId, ObjectLight light, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(light);
            return _client.GetConnectedSession().SetObjectLightAsync(objectId, light, cancellationToken);
        }

        /// <summary>Turns the object light off using the parameter data the simulator last reported.</summary>
        public Task<WorldObjectSnapshot> ClearLightAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().ClearObjectLightAsync(objectId, cancellationToken);
        }

        /// <summary>Enables flexible-path parameters; the grid stores tension, drag, gravity and wind in tenths.</summary>
        public Task<WorldObjectSnapshot> SetFlexibleAsync(Guid objectId, ObjectFlexible flexible, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(flexible);
            return _client.GetConnectedSession().SetObjectFlexibleAsync(objectId, flexible, cancellationToken);
        }

        /// <summary>Turns flexible-path off using the parameter data the simulator last reported.</summary>
        public Task<WorldObjectSnapshot> ClearFlexibleAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().ClearObjectFlexibleAsync(objectId, cancellationToken);
        }

        /// <summary>The path curve of an ordinary box, cylinder or prism, and the one it has while flexible.</summary>
        public const byte LinePath = 0x10;
        public const byte FlexiblePath = 0x80;

        /// <summary>LLVOVolume::canBeFlexible (llvovolume.cpp:3723): only a prim with a straight path, and no sculpt or mesh.</summary>
        public static bool CanBeFlexible(WorldObjectSnapshot part)
        {
            ArgumentNullException.ThrowIfNull(part);
            return part.Shape?.PathCurve is LinePath or FlexiblePath && part.ExtraParams?.Sculpt is null;
        }

        /// <summary>
        /// Switches the flexible path as LLPanelVolume::sendIsFlexible does (llpanelvolume.cpp:884, llvovolume.cpp:3729): the
        /// parameters, the path curve, and phantom, which a flexible object always is. Null makes the prim stiff again.
        /// </summary>
        public async Task<WorldObjectSnapshot> SwitchFlexibleAsync(Guid objectId, ObjectFlexible? flexible, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            var part = FindObserved(objectId) ?? throw new ObjectException("ObjectNotObserved", objectId);
            if (flexible is null)
            {
                part = await ClearFlexibleAsync(objectId, cancellationToken).ConfigureAwait(false);
            }
            else if (CanBeFlexible(part))
            {
                if (part.ClickAction == ObjectClickAction.Sit)
                {
                    await SetClickActionAsync(objectId, ObjectClickAction.Touch, cancellationToken).ConfigureAwait(false);
                }

                part = await SetFlexibleAsync(objectId, flexible, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                throw new ObjectException("ObjectCannotBeFlexible", objectId);
            }

            var path = flexible is null ? LinePath : FlexiblePath;
            if (part.Shape is not { } shape || shape.PathCurve == path)
            {
                return part;
            }

            await _client.GetConnectedSession().Objects.SetShapeParametersAsync(objectId, shape with { PathCurve = path }, cancellationToken).ConfigureAwait(false);
            // The flags belong to the whole object
            return part.ParentLocalId == 0
                ? await SetBehaviorAsync(objectId, new ObjectBehavior(Physics: flexible is null ? null : false, Phantom: flexible is not null), cancellationToken).ConfigureAwait(false)
                : FindObserved(objectId) ?? part;
        }

        /// <summary>Assigns a sculpt map and sculpt type to a primitive and confirms both by readback.</summary>
        public Task<WorldObjectSnapshot> SetSculptAsync(Guid objectId, ObjectSculpt sculpt, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(sculpt);
            return _client.GetConnectedSession().SetObjectSculptAsync(objectId, sculpt, cancellationToken);
        }

        /// <summary>Removes the sculpt map and resends the volume shape as the viewer does.</summary>
        public Task<WorldObjectSnapshot> ClearSculptAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().ClearObjectSculptAsync(objectId, cancellationToken);
        }

        /// <summary>Assigns a projector light texture and its direction vector to a primitive.</summary>
        public Task<WorldObjectSnapshot> SetLightImageAsync(Guid objectId, ObjectLightImage lightImage, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(lightImage);
            return _client.GetConnectedSession().SetObjectLightImageAsync(objectId, lightImage, cancellationToken);
        }

        /// <summary>Removes the projector light image using the parameter data the simulator last reported.</summary>
        public Task<WorldObjectSnapshot> ClearLightImageAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().ClearObjectLightImageAsync(objectId, cancellationToken);
        }

        /// <summary>Sets or clears the ExtendedMesh animation flag on an owned modifiable primitive.</summary>
        public Task<WorldObjectSnapshot> SetExtendedMeshAsync(Guid objectId, ObjectExtendedMesh extendedMesh, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(extendedMesh);
            return _client.GetConnectedSession().SetObjectExtendedMeshAsync(objectId, extendedMesh, cancellationToken);
        }

        public Task<WorldObjectSnapshot> ClearExtendedMeshAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().ClearObjectExtendedMeshAsync(objectId, cancellationToken);
        }

        /// <summary>Sets or clears a reflection probe's ambiance, clip distance and capture flags.</summary>
        public Task<WorldObjectSnapshot> SetReflectionProbeAsync(Guid objectId, ObjectReflectionProbe probe, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(probe);
            return _client.GetConnectedSession().SetObjectReflectionProbeAsync(objectId, probe, cancellationToken);
        }

        public Task<WorldObjectSnapshot> ClearReflectionProbeAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().ClearObjectReflectionProbeAsync(objectId, cancellationToken);
        }

        public Task<WorldObjectSnapshot> SetBehaviorAsync(Guid objectId, ObjectBehavior behavior, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(behavior);
            if (behavior.Physics is null && behavior.Temporary is null && behavior.Phantom is null)
            {
                throw new ArgumentException("Supply at least one object behavior.", nameof(behavior));
            }

            return _client.GetConnectedSession().Objects.SetBehaviorAsync(objectId, behavior, cancellationToken);
        }

        /// <summary>Reads the server resource and physics weights (GetObjectCost capability) for owned or observed objects.</summary>
        public Task<IReadOnlyList<Protocol.Http.ServerObjectCost>> GetServerCostsAsync(IReadOnlyList<Guid> objectIds, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetObjectCostsAsync(objectIds, cancellationToken);
        }

        /// <summary>Reads per-object GetObjectCost outcomes, including application errors and ids missing from the answer.</summary>
        public Task<IReadOnlyList<Protocol.Http.ObjectCostFetch>> GetServerCostResultsAsync(IReadOnlyList<Guid> objectIds, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            return _client.GetConnectedSession().GetObjectCostResultsAsync(objectIds, cancellationToken);
        }


        /// <summary>Reads the server selection totals (ResourceCostSelected capability) for roots or individual prims.</summary>
        public Task<Protocol.Http.SelectionCost> GetSelectionCostAsync(IReadOnlyList<Guid> objectIds, bool roots = true, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetSelectionCostAsync(objectIds, roots, cancellationToken);
        }
        public Task<ObjectPhysicsSnapshot> GetPhysicsAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().GetObjectPhysicsAsync(objectId, cancellationToken);
        }

        /// <summary>Reads physics flags for several objects, batched at the viewer's 256-id request limit.</summary>
        public Task<IReadOnlyList<Protocol.Http.ObjectPhysicsFetch>> GetPhysicsResultsAsync(IReadOnlyList<Guid> objectIds, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            return _client.GetConnectedSession().GetObjectPhysicsResultsAsync(objectIds, cancellationToken);
        }

        /// <summary>Edits an owned modifiable world's root physics materials, preserving unspecified fields and existing physics/temporary/phantom flags.</summary>
        public Task<ObjectPhysicsSnapshot> SetPhysicsAsync(Guid objectId, ObjectPhysicsChange change, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(change);
            if (change.ShapeType is null && change.Density is null && change.Friction is null && change.Restitution is null && change.GravityMultiplier is null)
            {
                throw new ArgumentException("Supply at least one physics field.", nameof(change));
            }
            if (change.ShapeType is { } shape && Enum.IsDefined(shape) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(change));
            }
            ValidatePhysicsRange(change.Density, 1, 22587, nameof(change.Density));
            ValidatePhysicsRange(change.Friction, 0, 255, nameof(change.Friction));
            ValidatePhysicsRange(change.Restitution, 0, 1, nameof(change.Restitution));
            ValidatePhysicsRange(change.GravityMultiplier, -1, 28, nameof(change.GravityMultiplier));
            return _client.GetConnectedSession().SetObjectPhysicsAsync(objectId, change, cancellationToken);
        }

        private static void ValidatePhysicsRange(float? value, float minimum, float maximum, string field)
        {
            if (value is { } supplied && (float.IsFinite(supplied) == false || supplied < minimum || supplied > maximum))
            {
                throw new ArgumentOutOfRangeException(field);
            }
        }

        public Task<WorldObjectSnapshot> SetTransformAsync(Guid objectId, ObjectTransform transform, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(transform);
            if (transform.Position is null && transform.Rotation is null && transform.Scale is null)
            {
                throw new ArgumentException("Supply a position, rotation, or scale.", nameof(transform));
            }
            if (transform.UniformScale == true && transform.Scale is null)
            {
                throw new ArgumentException("Uniform scale requires a new scale.", nameof(transform));
            }
            if (transform.Position is { } position)
            {
                ValidatePosition(position);
            }
            if (transform.Rotation is { } rotation)
            {
                ValidateRotation(rotation);
            }
            if (transform.Scale is { } scale)
            {
                ValidateScale(scale);
            }

            _client.Rlv.DemandNotHeldSeat([objectId]);
            return _client.GetConnectedSession().Objects.SetTransformAsync(objectId, transform, cancellationToken);
        }

        /// <summary>Object ids explicitly selected through <see cref="SelectAsync"/> and not yet deselected or removed.</summary>
        public IReadOnlyList<Guid> SelectedIds => _client.GetConnectedSession().Objects.SelectedIds;

        /// <summary>
        /// Sends ObjectSelect for every id, batched by region at the viewer's 254 objects per packet, and resolves with
        /// each object's properties. The selection is retained until <see cref="DeselectAsync"/> or object removal.
        /// </summary>
        public Task<IReadOnlyList<ObjectProperties>> SelectAsync(IReadOnlyList<Guid> objectIds, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            if (objectIds.Count == 0)
            {
                throw new ArgumentException("At least one object is required.", nameof(objectIds));
            }
            if (objectIds.Distinct().Count() != objectIds.Count)
            {
                throw new ArgumentException("Duplicate object ids are not allowed.", nameof(objectIds));
            }
            foreach (var id in objectIds)
            {
                ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
            }

            return _client.GetConnectedSession().Objects.SelectAsync(objectIds, cancellationToken);
        }

        /// <summary>
        /// Asks for the properties of many objects at once, without waiting for them: they arrive in
        /// <see cref="WorldObjectSnapshot.Properties"/>. The simulator answers for what it is told is selected, so each object is
        /// selected and deselected again. Do not pass physical objects the user may move, because selecting one stops it.
        /// </summary>
        /// <returns>How many were asked for.</returns>
        public Task<int> RequestPropertiesAsync(IReadOnlyList<Guid> objectIds, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            return _client.GetConnectedSession().Objects.RequestPropertiesAsync(objectIds, cancellationToken);
        }

        /// <summary>Deselects the given objects, or the whole explicit selection when ids is null, per region at 254 per packet.</summary>
        public Task DeselectAsync(IReadOnlyList<Guid>? objectIds = null, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().Objects.DeselectAsync(objectIds, cancellationToken);
        }

        /// <summary>
        /// Applies root transforms in one MultipleObjectUpdate per region, chunked at the viewer's 254-row limit, then
        /// confirms every object's full state. Each root needs effective modify rights; linked-set application follows
        /// <see cref="ObjectTransform.ApplyToLinkedSet"/>.
        /// </summary>
        public Task<IReadOnlyList<WorldObjectSnapshot>> SetTransformsAsync(IReadOnlyList<ObjectBatchTransform> transforms, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(transforms);
            if (transforms.Count == 0)
            {
                throw new ArgumentException("At least one transform is required.", nameof(transforms));
            }
            var seen = new HashSet<Guid>();
            foreach (var item in transforms)
            {
                ArgumentNullException.ThrowIfNull(item);
                ArgumentOutOfRangeException.ThrowIfEqual(item.ObjectId, Guid.Empty);
                if (item.Transform is null)
                {
                    throw new ArgumentException("Every batch entry needs a transform.", nameof(transforms));
                }
                if (item.Transform.Position is null && item.Transform.Rotation is null && item.Transform.Scale is null)
                {
                    throw new ArgumentException("Every transform needs a position, rotation or scale.", nameof(transforms));
                }
                if (seen.Add(item.ObjectId) == false)
                {
                    throw new ArgumentException("Duplicate object ids are not allowed in one batch.", nameof(transforms));
                }
                // The range check depends on the object: region coordinates for world roots, an attachment
                // offset for worn attachment roots. The controller validates it once the object is resolved.
                if (item.Transform.Position is { } position && IsFinite(position) == false)
                {
                    throw new ArgumentOutOfRangeException(nameof(transforms), "Use finite coordinates.");
                }
                if (item.Transform.Scale is { } scale)
                {
                    ValidateScale(scale);
                }
                if (item.Transform.Rotation is { } rotation)
                {
                    ValidateRotation(rotation);
                }
            }

            _client.Rlv.DemandNotHeldSeat(transforms.Select(item => item.ObjectId));
            return _client.GetConnectedSession().Objects.SetTransformsAsync(transforms.Select(item => (item.ObjectId, item.Transform)).ToArray(), cancellationToken);
        }

        /// <summary>Edits one linked child part relative to its root; the root itself uses SetTransformAsync.</summary>
        public Task<WorldObjectSnapshot> SetPartTransformAsync(Guid objectId, ObjectPartTransform transform, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            _client.Rlv.DemandNotHeldSeat([objectId]);
            ArgumentNullException.ThrowIfNull(transform);
            if (transform.Position is null && transform.Rotation is null && transform.Scale is null)
            {
                throw new ArgumentException("Supply a position, rotation, or scale.", nameof(transform));
            }
            if (transform.UniformScale == true && transform.Scale is null)
            {
                throw new ArgumentException("Uniform scale requires a new scale.", nameof(transform));
            }
            if (transform.Position is { } position)
            {
                ValidatePartPosition(position);
            }
            if (transform.Rotation is { } rotation)
            {
                ValidateRotation(rotation);
            }
            if (transform.Scale is { } scale)
            {
                ValidateScale(scale);
            }

            return _client.GetConnectedSession().Objects.SetPartTransformAsync(objectId, transform, cancellationToken);
        }

        public Task<ObjectProperties> GetPropertiesAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().Objects.GetPropertiesAsync(objectId, cancellationToken);
        }

        /// <summary>Fetches current contents and available script runtime state of an owned object. Requires RequestTaskInventory.</summary>
        public Task<ObjectInventorySnapshot> GetInventoryAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().GetObjectInventoryAsync(objectId, cancellationToken);
        }

        /// <summary>
        /// Asks about the contents of anyone's object, as the buy windows do for an object that is for sale. What the region
        /// tells is up to it (llviewerobject.cpp:3036-3090).
        /// </summary>
        public Task<ObjectInventorySnapshot> GetVisibleInventoryAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().ReadObjectInventoryAsync(objectId, cancellationToken);
        }

        /// <summary>Downloads source through its task-inventory identity. Requires owned, modifiable object and owned copy/modify LSL source item.</summary>
        public Task<ObjectScriptSource> GetScriptSourceAsync(Guid objectId, Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return _client.GetConnectedSession().GetObjectScriptSourceAsync(objectId, itemId, cancellationToken);
        }

        /// <summary>Creates a default LSL script and confirms a new owned inventory item. Disabled by default; never automatically retries creation.</summary>
        public Task<ObjectInventoryItem> CreateScriptAsync(Guid objectId, string name, string description = "", bool enabled = false, CancellationToken cancellationToken = default)
        {
            return CreateScriptAsync(objectId, name, description, enabled, ScriptLanguage.Lsl, null, cancellationToken);
        }

        /// <summary>
        /// Creates a new script with the viewer subtype (LSL or Lua). The optional template item is only used by the legacy
        /// RezScript fallback; the viewer overrides the new item's subtype with the template's subtype.
        /// </summary>
        public Task<ObjectInventoryItem> CreateScriptAsync(
            Guid objectId,
            string name,
            string description,
            bool enabled,
            ScriptLanguage language,
            Guid? templateItemId = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            name = InventoryNames.Usable(name);
            description = InventoryNames.UsableDescription(description);
            if (Enum.IsDefined(language) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(language));
            }
            if (templateItemId == Guid.Empty)
            {
                throw new ArgumentOutOfRangeException(nameof(templateItemId));
            }

            return _client.GetConnectedSession().CreateObjectScriptAsync(objectId, name, description, enabled, language, templateItemId, cancellationToken);
        }

        public Task<ObjectScriptState> GetScriptStateAsync(Guid objectId, Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return _client.GetConnectedSession().GetObjectScriptStateAsync(objectId, itemId, cancellationToken);
        }

        public Task<ObjectScriptState> SetScriptRunningAsync(Guid objectId, Guid itemId, bool running, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return _client.GetConnectedSession().SetObjectScriptRunningAsync(objectId, itemId, running, cancellationToken);
        }

        /// <summary>
        /// Reads the active region's four PBR terrain material overrides through the ModifyRegion capability
        /// (llpbrterrainfeatures.cpp:84-140). Each override's Face is the terrain swatch index (0-3) and is applied as a
        /// delta over the material asset named by the matching terrain detail id.
        /// </summary>
        public Task<IReadOnlyList<ObjectMaterialFaceOverride>> GetTerrainMaterialOverridesAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetTerrainMaterialOverridesAsync(cancellationToken);
        }

        /// <summary>
        /// Reads a connected region's terrain material overrides through that region's own ModifyRegion
        /// capability; a neighbour region's overrides describe its terrain PBR swatches.
        /// </summary>
        public Task<IReadOnlyList<ObjectMaterialFaceOverride>> GetTerrainMaterialOverridesForRegionAsync(ulong regionHandle, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetTerrainMaterialOverridesForRegionAsync(regionHandle, cancellationToken);
        }

        /// <summary>
        /// Reads every legacy bluff material the region knows through the RenderMaterials capability
        /// (llmaterialmgr.cpp:804-860), keyed by the 16-byte material id carried as a Guid.
        /// </summary>
        public Task<IReadOnlyDictionary<Guid, LegacyMaterial>> GetAllLegacyMaterialsAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetAllLegacyMaterialsAsync(0, cancellationToken);
        }

        /// <summary>The same from one connected region, the agent's or a neighbour; <c>CapabilityNotGranted</c> until it has its capabilities.</summary>
        public Task<IReadOnlyDictionary<Guid, LegacyMaterial>> GetAllLegacyMaterialsForRegionAsync(ulong regionHandle, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetAllLegacyMaterialsAsync(regionHandle, cancellationToken);
        }

        /// <summary>
        /// Looks up legacy bluff materials by id through RenderMaterials (llmaterialmgr.cpp:608-690). The ids are sent
        /// as a zipped binary LLSD array; the region caps the batch with SimulatorFeatures.MaxMaterialsPerTransaction.
        /// </summary>
        public Task<IReadOnlyDictionary<Guid, LegacyMaterial>> GetLegacyMaterialsAsync(IReadOnlyList<Guid> materialIds, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetLegacyMaterialsAsync(0, materialIds, cancellationToken);
        }

        /// <summary>
        /// The same from one connected region. A region knows only the materials of its own objects, so ask the one that
        /// holds the object; <c>CapabilityNotGranted</c> until a neighbour has its capabilities.
        /// </summary>
        public Task<IReadOnlyDictionary<Guid, LegacyMaterial>> GetLegacyMaterialsForRegionAsync(ulong regionHandle, IReadOnlyList<Guid> materialIds, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetLegacyMaterialsAsync(regionHandle, materialIds, cancellationToken);
        }

        /// <summary>
        /// Sets or clears legacy bluff materials on object faces through RenderMaterials (llmaterialmgr.cpp:894-990).
        /// A null material clears the face; the batch is capped by MaxMaterialsPerTransaction.
        /// </summary>
        public Task SetLegacyFaceMaterialsAsync(IReadOnlyList<LegacyFaceMaterialUpdate> updates, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().SetLegacyFaceMaterialsAsync(updates, cancellationToken);
        }

        /// <summary>
        /// Resolves the experience associated with an object's script item through the GetMetadata capability
        /// (llexperiencecache.cpp:571-620), or null when the script has none. This is the script editor's
        /// "associated experience" lookup.
        /// </summary>
        public Task<Guid?> GetScriptExperienceAsync(Guid objectId, Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return _client.GetConnectedSession().GetScriptExperienceAsync(objectId, itemId, cancellationToken);
        }

        /// <summary>Edits the name/description of owned modifiable task contents and confirms metadata/permission/available-asset preservation through fresh inventory readback.</summary>
        public Task<ObjectInventoryItem> UpdateInventoryMetadataAsync(Guid objectId, Guid itemId, string? name = null, string? description = null, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            if (name is null && description is null)
            {
                throw new ArgumentException("Supply a name or description.");
            }
            if (name is not null)
            {
                // The object's list is text in which spaces around a name are lost
                name = InventoryNames.Usable(name).Trim();
            }
            if (description is not null)
            {
                if (description.Length > 127 || IsCanonicalTaskInventoryText(description, isName: false) == false)
                {
                    throw new ArgumentException("Task inventory descriptions require at most 127 printable ASCII bytes or LF, without '|'.", nameof(description));
                }
            }
            return _client.GetConnectedSession().UpdateObjectInventoryMetadataAsync(objectId, itemId, name, description, cancellationToken);
        }

        /// <summary>
        /// Bulk permissions: sets next-owner/everyone/group masks on every task-inventory item of
        /// <paramref name="assetTypes"/> (null for all) the agent owns with modify rights, then confirms the stored
        /// masks with one readback loop (llfloaterbulkpermission.cpp:303-425).
        /// </summary>
        public Task<ObjectInventoryPermissionResult> UpdateInventoryPermissionsAsync(Guid objectId, IReadOnlyCollection<int>? assetTypes, uint nextOwnerMask, uint everyoneMask, uint groupMask, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().UpdateObjectInventoryPermissionsAsync(objectId, assetTypes, nextOwnerMask, everyoneMask, groupMask, cancellationToken);
        }

        /// <summary>
        /// Edits task-inventory name/description, group/everyone/next-owner masks, flags or sale info, then confirms
        /// every field through fresh inventory readback. The simulator remains the permission authority
        /// (llviewerobject.cpp:3733-3763; llfloaterbulkpermission.cpp:330-425).
        /// </summary>
        public Task<ObjectInventoryItem> UpdateInventoryItemAsync(Guid objectId, Guid itemId, ObjectInventoryItemEdit edit, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(edit);
            if (edit is { Name: null, Description: null, GroupMask: null, EveryoneMask: null, NextOwnerMask: null, Flags: null, SaleType: null, SalePrice: null })
            {
                throw new ArgumentException("Supply at least one editable field.", nameof(edit));
            }
            if (edit.Name is { } name)
            {
                edit = edit with { Name = InventoryNames.Usable(name).Trim() };
            }
            if (edit.Description is { } description && (description.Length > 127 || IsCanonicalTaskInventoryText(description, isName: false) == false))
            {
                throw new ArgumentException("Task inventory descriptions require at most 127 printable ASCII bytes or LF, without '|'.", nameof(edit));
            }
            if (edit.SalePrice is < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(edit), edit.SalePrice, "The sale price cannot be negative.");
            }

            return _client.GetConnectedSession().UpdateObjectInventoryItemAsync(objectId, itemId, edit, cancellationToken);
        }

        /// <summary>
        /// Inserts a personal inventory item into an owned modifiable world object's contents with
        /// UpdateTaskInventory and confirms it through fresh task-inventory readback.
        /// </summary>
        public Task<ObjectInventoryItem> InsertInventoryItemAsync(Guid objectId, Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            var session = _client.GetConnectedSession();
            return RlvClient.Then(_client.Rlv.DemandInventoryDropAsync(objectId, cancellationToken), () => session.InsertObjectInventoryItemAsync(objectId, itemId, cancellationToken));
        }

        /// <summary>Permanently removes one item from an owned modifiable object's contents, confirming absence through inventory readback. Does not move it to personal Trash.</summary>
        public Task<ObjectInventorySnapshot> RemoveInventoryItemAsync(Guid objectId, Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return _client.GetConnectedSession().RemoveObjectInventoryItemAsync(objectId, itemId, cancellationToken);
        }

        /// <summary>Queues the viewer's menu touch pair without a surface pick. Return does not confirm delivery or an object response.</summary>
        public Task RequestTouchAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            _client.Rlv.DemandTouch(objectId);
            return _client.GetConnectedSession().RequestObjectTouchAsync(objectId, cancellationToken);
        }

        /// <summary>
        /// Queues a grab/release pair carrying the caller's pick SurfaceInfo, which scripts read through
        /// llDetectedTouch*. A headless client has no renderer pick, so the caller computes the face and coordinates.
        /// </summary>
        public Task RequestTouchAsync(Guid objectId, TouchSurfaceInfo surface, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            _client.Rlv.DemandTouch(objectId);
            return _client.GetConnectedSession().RequestObjectTouchAsync(objectId, surface, cancellationToken);
        }

        /// <summary>Queues a reset of an owned modifiable script. Return does not confirm reset or execution; observe a script-defined effect separately.</summary>
        public Task RequestScriptResetAsync(Guid objectId, Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return _client.GetConnectedSession().RequestObjectScriptResetAsync(objectId, itemId, cancellationToken);
        }

        /// <summary>Saves source and requests compilation. Compiler failure is returned explicitly; successful compilation is not proof of execution.</summary>
        public Task<ObjectScriptCompilationResult> UploadScriptAsync(Guid objectId, Guid itemId, string source, bool running = false, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            var bytes = ScriptSourceEncoding.Encode(source);

            return _client.GetConnectedSession().UploadObjectScriptAsync(objectId, itemId, bytes, running, cancellationToken);
        }

        /// <summary>
        /// Saves source with the editor's compile target (lsl2, mono, luau or lsl-luau) and associated experience.
        /// The result carries the uploader's compile answer; call GetScriptStateAsync to observe server script state.
        /// </summary>
        public Task<ObjectScriptCompilationResult> UploadScriptAsync(
            Guid objectId,
            Guid itemId,
            string source,
            bool running,
            string target,
            Guid experience,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentException.ThrowIfNullOrWhiteSpace(target);
            var bytes = ScriptSourceEncoding.Encode(source);

            return _client.GetConnectedSession().UploadObjectScriptAsync(objectId, itemId, bytes, running, target, experience, cancellationToken);
        }

        public Task<ObjectProperties> SetNameAsync(Guid objectId, string name, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            name = name is "" ? name : InventoryNames.Usable(name);
            return _client.GetConnectedSession().Objects.SetTextAsync(objectId, name, description: false, cancellationToken);
        }

        public Task<ObjectProperties> SetDescriptionAsync(Guid objectId, string description, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            description = InventoryNames.UsableDescription(description);
            return _client.GetConnectedSession().Objects.SetTextAsync(objectId, description, description: true, cancellationToken);
        }

        /// <summary>Deletes an owned object and waits for its simulator scene removal, not merely an ACK.</summary>
        public Task DeleteAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            _client.Rlv.DemandDeleteOrReturn([objectId]);
            return _client.GetConnectedSession().Objects.DeleteAsync(objectId, cancellationToken);
        }

        /// <summary>Deletes an owned object with the viewer force-delete flag when <paramref name="force"/> is true.</summary>
        public Task DeleteAsync(Guid objectId, bool force, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            _client.Rlv.DemandDeleteOrReturn([objectId]);
            return _client.GetConnectedSession().Objects.DeleteAsync(objectId, force, cancellationToken);
        }

        /// <summary>
        /// Switches the region between its normal interest list and full-region 360 streaming, matching
        /// LLViewerRegion::setInterestListMode (llviewerregion.cpp:3619-3654). The viewer starts in Default mode and
        /// skips a POST when the requested mode is unchanged.
        /// </summary>
        public Task SetInterestListModeAsync(InterestListMode mode, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().SetInterestListModeAsync(mode, cancellationToken);
        }

        /// <summary>
        /// Resets full-region interest with DELETE, matching LLViewerRegion::resetInterestList
        /// (llviewerregion.cpp:3656-3667). Like the viewer, the cached mode is not changed.
        /// </summary>
        public Task ResetInterestListAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().ResetInterestListAsync(cancellationToken);
        }

        internal static void ValidatePosition(Vector3 position)
        {
            if (IsFinite(position) == false || position.X < 0 || position.Y < 0 || position.X > 256 || position.Y > 256 || position.Z < 0 || position.Z > 4096)
            {
                throw new ArgumentOutOfRangeException(nameof(position), "Use finite coordinates within the current region.");
            }

        }

        /// <summary>MAX_ATTACHMENT_DIST (llpanelobject.cpp:96): attachment offsets stay within 3.5 m of the point.</summary>
        public const float MaximumAttachmentOffset = 3.5f;

        internal static void ValidateAttachmentPosition(Vector3 position)
        {
            if (IsFinite(position) == false || position.Length() > MaximumAttachmentOffset + 0.001f)
            {
                throw new ArgumentOutOfRangeException(nameof(position), "Use a finite attachment offset within 3.5 meters of the attachment point.");
            }
        }

        internal static void ValidatePartPosition(Vector3 position)
        {
            // Linked part positions are parent-relative offsets, so negative components are valid.
            const float MaximumOffset = 4096;
            if (IsFinite(position) == false || MathF.Abs(position.X) > MaximumOffset || MathF.Abs(position.Y) > MaximumOffset || MathF.Abs(position.Z) > MaximumOffset)
            {
                throw new ArgumentOutOfRangeException(nameof(position), "Use a finite parent-relative offset within 4096 meters per axis.");
            }
        }

        internal static bool IsCanonicalTaskInventoryText(string text, bool isName)
        {
            return text.All(character => character < 127 && (character >= 32 || (isName == false && character == '\n')) && character != '|')
                && (isName == false || text == text.Trim());
        }

        internal static void ValidateScale(Vector3 scale)
        {
            if (IsFinite(scale) == false || scale.X < 0.01f || scale.Y < 0.01f || scale.Z < 0.01f || scale.X > 64 || scale.Y > 64 || scale.Z > 64)
            {
                throw new ArgumentOutOfRangeException(nameof(scale), "Each primitive dimension must be between 0.01 and 64 meters.");
            }
        }

        internal static void ValidateRotation(Quaternion rotation)
        {
            var vector = new Vector3(rotation.X, rotation.Y, rotation.Z);
            var lengthSquared = rotation.LengthSquared();
            if (IsFinite(vector) == false || float.IsFinite(rotation.W) == false || lengthSquared < 0.000001f || float.IsFinite(lengthSquared) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(rotation), "Use a finite, nonzero quaternion.");
            }
        }

        private static bool IsFinite(Vector3 value)
        {
            return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
        }

        private static void ValidateText(string text, string parameter, int maximumBytes)
        {
            ArgumentNullException.ThrowIfNull(text, parameter);
            if (text.Any(char.IsControl) == true || System.Text.Encoding.UTF8.GetByteCount(text) > maximumBytes)
            {
                throw new ArgumentException($"Use text without control characters and at most {maximumBytes} UTF-8 bytes.", parameter);
            }
        }
    }
}
