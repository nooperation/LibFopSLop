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
        Temporary = 1u << 29,
    }

    /// <summary>Position is a known surface hit for SurfacePoint placement, or the end of the simulator ray for Raycast placement. Creation returns the actual simulator transform.</summary>
    public sealed record ObjectCreation(Vector3 Position)
    {
        public PrimitiveKind Kind { get; init; } = PrimitiveKind.Cube;
        public Vector3 Scale { get; init; } = new(0.5f);
        public Quaternion Rotation { get; init; } = Quaternion.Identity;
        public ObjectMaterial Material { get; init; } = ObjectMaterial.Wood;
        public Guid GroupId { get; init; }
        public ObjectPlacement Placement { get; init; } = ObjectPlacement.SurfacePoint;
        public Vector3? RayStart { get; init; }
    }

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
    }

    public sealed record InventoryObjectRezzedEvent(Guid ItemId, Guid ObjectId, bool InventoryReferenceMatched) : ClientEvent;

    public sealed record ObjectBehavior(bool? Physics = null, bool? Temporary = null, bool? Phantom = null);
    public sealed record ObjectLinksetSnapshot(WorldObjectSnapshot Root, IReadOnlyList<WorldObjectSnapshot> RequestedParts);

    /// <summary>TransactionId is the local request ID; TransactionMatched states whether the simulator echoed it. AssetId is null when unavailable.</summary>
    public sealed record ObjectInventoryCopyCreatedEvent(Guid ObjectId, Guid TransactionId, Guid ItemId, Guid FolderId, Guid? AssetId, bool TransactionMatched = false) : ClientEvent;

    public sealed record ObjectInventoryCopyReplyObservedEvent(bool Decoded, bool TransactionMatched, int ItemCount, int FolderMatches = 0, int ZeroCallbacks = 0) : ClientEvent;

    public sealed record ObjectInventoryCopyReadbackObservedEvent(int CandidateCount, int MatchingCount, bool ObservedItemMatched) : ClientEvent;

    public sealed record ObjectInventoryCopyItemObservedEvent(bool OwnerMatched, bool CreatorMatched, bool ParentMatched, bool NameMatched, bool TypeMatched,
        bool AssetAssigned, bool WireAssetAssigned = false, bool AssetFieldPresent = false, bool ShadowFieldPresent = false) : ClientEvent;

    public enum ObjectPermissionField : byte
    {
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

    public sealed record ObjectPermissionChange(ObjectPermissionField Field, ObjectPermissionBits Mask, bool Enabled);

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

        /// <summary>Hover-text colour as the four bytes the template carries (LLColor4U).</summary>
        public byte[]? TextColor { get; init; }

        /// <summary>Linear velocity from the last terse update, null before one arrives.</summary>
        public Vector3? Velocity { get; init; }

        /// <summary>Linear acceleration from the last terse update, null before one arrives.</summary>
        public Vector3? Acceleration { get; init; }

        /// <summary>Angular velocity in radians per second from the last terse update.</summary>
        public Vector3? AngularVelocity { get; init; }
        public ObjectClickAction? ClickAction { get; init; }
        public PrimitiveKind? Kind { get; init; }
        public ObjectShapeParameters? Shape { get; init; }
        public SimExtraParams? ExtraParams { get; init; }
    }

    public sealed record ObjectChangedEvent(SceneChange Change, WorldObjectSnapshot Object) : ClientEvent;
    public sealed record ObjectOperationUnconfirmedEvent(string Operation, Guid? ObjectId, string Code) : ClientEvent;
    public sealed record ObjectDraggedEvent(Guid ObjectId, Vector3 RequestedDestination, WorldObjectSnapshot Result) : ClientEvent;

    /// <summary>Confirmed texture UUID on one face of a legacy texture-entry block.</summary>
    public sealed record ObjectSurface(Guid ObjectId, int Face, Guid TextureId, int FaceCount);

    public sealed record ObjectSurfaceUpdatedEvent(ObjectSurface Surface) : ClientEvent;

    public sealed class ObjectException(string code, Guid? objectId = null) : Exception(code)
    {
        public string Code { get; } = code;
        public Guid? ObjectId { get; } = objectId;
    }

    public sealed class ObjectsClient
    {
        private readonly SecondLifeClient _client;

        internal ObjectsClient(SecondLifeClient client)
        {
            _client = client;
        }

        public IReadOnlyList<WorldObjectSnapshot> GetObserved()
        {
            return _client.GetConnectedSession().Objects.GetObserved();
        }

        /// <summary>Waits for a newly created, selected object and confirms its ownership with simulator properties.</summary>
        public Task<WorldObjectSnapshot> CreateAsync(ObjectCreation creation, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(creation);
            ValidatePosition(creation.Position);
            ValidateScale(creation.Scale);
            ValidateRotation(creation.Rotation);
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

            return _client.GetConnectedSession().Objects.CreateAsync(creation, cancellationToken);
        }

        /// <summary>Rezzes a copyable personal inventory single-root object and verifies its world properties and inventory-original retention. Never automatically retries.</summary>
        public Task<WorldObjectSnapshot> RezInventoryAsync(Guid itemId, InventoryObjectPlacement placement, CancellationToken cancellationToken = default)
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
            return _client.GetConnectedSession().RezInventoryObjectAsync(itemId, placement, cancellationToken);
        }

        public Task<WorldObjectSnapshot> GetStateAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().Objects.GetStateAsync(objectId, cancellationToken);
        }

        public Task<ObjectProperties> SetPermissionsAsync(Guid objectId, ObjectPermissionChange change, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(change);
            var allowed = change.Field switch
            {
                ObjectPermissionField.Group => ObjectPermissionBits.Modify | ObjectPermissionBits.Copy | ObjectPermissionBits.Move,
                ObjectPermissionField.Everyone => ObjectPermissionBits.Copy | ObjectPermissionBits.Move,
                ObjectPermissionField.NextOwner => ObjectPermissionBits.Modify | ObjectPermissionBits.Copy | ObjectPermissionBits.Transfer,
                _ => throw new ArgumentOutOfRangeException(nameof(change)),
            };
            if (change.Mask == ObjectPermissionBits.None || (change.Mask & ~allowed) != ObjectPermissionBits.None)
            {
                throw new ArgumentException("The permission mask is empty or unsupported for this field.", nameof(change));
            }

            return _client.GetConnectedSession().Objects.SetPermissionsAsync(objectId, change, cancellationToken);
        }

        public Task<ObjectLinksetSnapshot> LinkAsync(Guid rootId, IReadOnlyList<Guid> childRootIds, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(rootId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(childRootIds);
            Guid[] ids = [rootId, .. childRootIds];
            ValidatePartIds(ids, minimum: 2);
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
            return _client.GetConnectedSession().TakeObjectCopyAsync(objectId, destinationFolderId, cancellationToken);
        }

        public Task<IReadOnlyList<WorldObjectSnapshot>> UnlinkAsync(IReadOnlyList<Guid> objectIds, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            var ids = objectIds.ToArray();
            ValidatePartIds(ids, minimum: 1);
            return _client.GetConnectedSession().Objects.UnlinkAsync(ids, cancellationToken);
        }

        private static void ValidatePartIds(IReadOnlyList<Guid> ids, int minimum)
        {
            const int MaximumPartsPerPacket = 254;
            if (ids.Count < minimum || ids.Count > MaximumPartsPerPacket || ids.Contains(Guid.Empty) == true || ids.Distinct().Count() != ids.Count)
            {
                throw new ArgumentException($"Supply {minimum} to {MaximumPartsPerPacket} distinct nonempty object IDs.", nameof(ids));
            }
        }

        public Task<WorldObjectSnapshot> SetPrimitiveKindAsync(Guid objectId, PrimitiveKind kind, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            if (Enum.IsDefined(kind) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(kind));
            }

            return _client.GetConnectedSession().Objects.SetPrimitiveKindAsync(objectId, kind, cancellationToken);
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

        /// <summary>Copies an owned copyable modifiable personal script into an owned modifiable world root and confirms source, runtime and original retention.</summary>

        public Task<ObjectScriptInsertionResult> InsertScriptAsync(Guid objectId, Guid inventoryItemId, bool running = false, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(inventoryItemId, Guid.Empty);
            return _client.GetConnectedSession().InsertPersonalScriptAsync(objectId, inventoryItemId, running, cancellationToken);
        }

        /// <summary>Creates a gesture item inside an owned modifiable world root through CreateTaskInventoryItem.</summary>
        public Task<ObjectInventoryItem> CreateGestureAsync(Guid objectId, string name, string description = "", CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            return _client.GetConnectedSession().CreateObjectGestureAsync(objectId, name, description, cancellationToken);
        }

        /// <summary>Creates a material item inside an owned modifiable world root through CreateTaskInventoryItem.</summary>
        public Task<ObjectInventoryItem> CreateMaterialAsync(Guid objectId, string name, string description = "", CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            return _client.GetConnectedSession().CreateObjectMaterialAsync(objectId, name, description, cancellationToken);
        }

        /// <summary>Creates a settings item inside an owned modifiable world root through CreateTaskInventoryItem.</summary>
        public Task<ObjectInventoryItem> CreateSettingsAsync(Guid objectId, string name, string description = "", CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            return _client.GetConnectedSession().CreateObjectSettingsAsync(objectId, name, description, cancellationToken);
        }

        /// <summary>Copies an owned copyable personal gesture into an owned modifiable world root as a new task item.</summary>
        public Task<ObjectInventoryItem> InsertGestureAsync(Guid objectId, Guid inventoryItemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(inventoryItemId, Guid.Empty);
            return _client.GetConnectedSession().InsertPersonalGestureAsync(objectId, inventoryItemId, cancellationToken);
        }

        /// <summary>Copies an owned copyable personal material into an owned modifiable world root as a new task item.</summary>
        public Task<ObjectInventoryItem> InsertMaterialAsync(Guid objectId, Guid inventoryItemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(inventoryItemId, Guid.Empty);
            return _client.GetConnectedSession().InsertPersonalMaterialAsync(objectId, inventoryItemId, cancellationToken);
        }

        /// <summary>Copies an owned copyable personal settings item into an owned modifiable world root as a new task item.</summary>
        public Task<ObjectInventoryItem> InsertSettingsAsync(Guid objectId, Guid inventoryItemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(inventoryItemId, Guid.Empty);
            return _client.GetConnectedSession().InsertPersonalSettingsAsync(objectId, inventoryItemId, cancellationToken);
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

        /// <summary>Saves a world settings item through UpdateSettingsTaskInventory and confirms the new asset id.</summary>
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
            return _client.GetConnectedSession().InsertPersonalNotecardAsync(objectId, inventoryItemId, cancellationToken);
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

        public Task<WorldObjectSnapshot> SetClickActionAsync(Guid objectId, ObjectClickAction action, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            if (Enum.IsDefined(action) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(action));
            }
            return _client.GetConnectedSession().Objects.SetClickActionAsync(objectId, action, cancellationToken);
        }

        /// <summary>Sets an owned modifiable root's for-sale state and confirms the properties readback.</summary>
        /// <summary>
        /// Buys an object for sale with the viewer's ObjectBuy message and returns the buyer's MoneyBalanceReply. Re-read
        /// <see cref="GetPropertiesAsync"/> afterwards: the ownership change is the completion evidence, not the reply alone.
        /// When <paramref name="salePrice"/> is null the price the owner published is used.
        /// </summary>
        public async Task<MoneyBalance> BuyAsync(Guid objectId, ObjectSaleType? saleType = null, int? salePrice = null,
            Guid categoryId = default, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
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

            var snapshot = GetObserved().FirstOrDefault(item => item.Id == objectId)
                ?? throw new ObjectException("ObjectNotObserved", objectId);
            return await _client.GetConnectedSession().BuyObjectAsync(snapshot.LocalId, type.Value, price.Value, categoryId, cancellationToken).ConfigureAwait(false);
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

        /// <summary>Drags an owned modifiable world root toward a region position and requires observed movement.</summary>
        public Task<WorldObjectSnapshot> DragAsync(Guid objectId, Vector3 destination, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ValidatePosition(destination);
            return _client.GetConnectedSession().Objects.DragAsync(objectId, destination, cancellationToken);
        }

        /// <summary>Sets one face texture on an owned modifiable root while preserving the other faces' texture-entry fields.</summary>
        public Task<ObjectSurface> SetSurfaceTextureAsync(Guid objectId, int face, Guid textureId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfNegative(face);
            ArgumentOutOfRangeException.ThrowIfEqual(textureId, Guid.Empty);
            return _client.GetConnectedSession().Objects.SetSurfaceTextureAsync(objectId, face, textureId, cancellationToken);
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
        public Task<ObjectProperties> SetOwnerAsync(Guid objectId, Guid ownerId, Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            if (ownerId != Guid.Empty && groupId != Guid.Empty && ownerId != groupId)
            {
                throw new ArgumentException("An agent owner cannot be combined with an unrelated group; clear the group or deed the object to it.", nameof(groupId));
            }

            return _client.GetConnectedSession().Objects.SetOwnerAsync(objectId, ownerId, groupId, cancellationToken);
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
        public Task<WorldObjectSnapshot> AttachAsync(Guid objectId, AttachmentPoint point, Quaternion? rotation = null,
            bool addToExisting = true, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().AttachObjectAsync(objectId, point, rotation, addToExisting, cancellationToken);
        }

        /// <summary>Drops an attachment as a world root at its current position and confirms the parent is cleared.</summary>
        public Task<WorldObjectSnapshot> DropAttachmentAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().DropAttachmentAsync(objectId, cancellationToken);
        }

        /// <summary>Detaches an attachment back into inventory; the new inventory item is not identified by any reply.</summary>
        public Task DetachAttachmentAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().DetachAttachmentAsync(objectId, cancellationToken);
        }
        /// <summary>Requests the hover/pay identity document for one object and waits for its matching reply.</summary>
        public Task<ObjectPropertiesFamily> GetPropertiesFamilyAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().GetObjectPropertiesFamilyAsync(objectId, cancellationToken);
        }

        /// <summary>Sets the object's group association, or clears it with an empty ID.</summary>
        public Task<ObjectProperties> SetGroupAsync(Guid objectId, Guid groupId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().Objects.SetGroupAsync(objectId, groupId, cancellationToken);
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
        public Task NavigateMediaAsync(Guid objectId, int face, string url, CancellationToken cancellationToken = default)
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
        /// <summary>Duplicates an owned copyable root with a region-local offset and returns the new owned root.</summary>
        public Task<WorldObjectSnapshot> DuplicateAsync(Guid objectId, Vector3 offset, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().DuplicateObjectAsync(objectId, offset, cancellationToken);
        }

        /// <summary>Duplicates an owned copyable root along the create tool's ray; the server decides the final placement.</summary>
        public Task<WorldObjectSnapshot> DuplicateOnRayAsync(Guid objectId, ObjectDuplicateRay ray, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(ray);
            return _client.GetConnectedSession().DuplicateObjectOnRayAsync(objectId, ray, cancellationToken);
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

        /// <summary>Assigns a sculpt map and sculpt type to a primitive and confirms both by readback.</summary>
        public Task<WorldObjectSnapshot> SetSculptAsync(Guid objectId, ObjectSculpt sculpt, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(sculpt);
            return _client.GetConnectedSession().SetObjectSculptAsync(objectId, sculpt, cancellationToken);
        }

        /// <summary>Assigns a projector light texture and its direction vector to a primitive.</summary>
        public Task<WorldObjectSnapshot> SetLightImageAsync(Guid objectId, ObjectLightImage lightImage, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(lightImage);
            return _client.GetConnectedSession().SetObjectLightImageAsync(objectId, lightImage, cancellationToken);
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

            return _client.GetConnectedSession().Objects.SetTransformAsync(objectId, transform, cancellationToken);
        }

        /// <summary>Edits one linked child part relative to its root; the root itself uses SetTransformAsync.</summary>
        public Task<WorldObjectSnapshot> SetPartTransformAsync(Guid objectId, ObjectPartTransform transform, CancellationToken cancellationToken = default)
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
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            InventoryClient.ValidateInventoryName(name);
            ValidateText(description, nameof(description), 127);
            return _client.GetConnectedSession().CreateObjectScriptAsync(objectId, name, description, enabled, cancellationToken);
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
                InventoryClient.ValidateInventoryName(name);
                if (IsCanonicalTaskInventoryText(name, isName: true) == false)
                {
                    throw new ArgumentException("Task inventory names require printable ASCII without '|', controls or surrounding whitespace.", nameof(name));
                }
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
            return _client.GetConnectedSession().RequestObjectTouchAsync(objectId, cancellationToken);
        }

        /// <summary>Queues a reset of an owned modifiable script. Return does not confirm reset or execution; observe a script-defined effect separately.</summary>
        public Task RequestScriptResetAsync(Guid objectId, Guid itemId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            return _client.GetConnectedSession().RequestObjectScriptResetAsync(objectId, itemId, cancellationToken);
        }

        /// <summary>Saves source and requests Mono compilation. Compiler failure is returned explicitly; successful compilation is not proof of execution.</summary>
        public Task<ObjectScriptCompilationResult> UploadScriptAsync(Guid objectId, Guid itemId, string source, bool running = false, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            var bytes = ScriptSourceEncoding.Encode(source);

            return _client.GetConnectedSession().UploadObjectScriptAsync(objectId, itemId, bytes, running, cancellationToken);
        }

        public Task<ObjectProperties> SetNameAsync(Guid objectId, string name, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ValidateText(name, nameof(name), 63);
            return _client.GetConnectedSession().Objects.SetTextAsync(objectId, name, description: false, cancellationToken);
        }

        public Task<ObjectProperties> SetDescriptionAsync(Guid objectId, string description, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ValidateText(description, nameof(description), 127);
            return _client.GetConnectedSession().Objects.SetTextAsync(objectId, description, description: true, cancellationToken);
        }

        /// <summary>Deletes an owned object and waits for its simulator scene removal, not merely an ACK.</summary>
        public Task DeleteAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().Objects.DeleteAsync(objectId, cancellationToken);
        }

        internal static void ValidatePosition(Vector3 position)
        {
            if (IsFinite(position) == false || position.X < 0 || position.Y < 0 || position.X > 256 || position.Y > 256 || position.Z < 0 || position.Z > 4096)
            {
                throw new ArgumentOutOfRangeException(nameof(position), "Use finite coordinates within the current region.");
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
