using System.Numerics;

namespace LibFopSLop.Client.Blueprints
{
    /// <summary>What was read, and what could not go into the file.</summary>
    public sealed record BlueprintCapture(ObjectBlueprint Blueprint)
    {
        /// <summary>Textures and materials the user may not copy; a blank one takes their place.</summary>
        public int AssetsLeftOut { get; init; }

        /// <summary>Prims that hold scripts or other items.</summary>
        public int PartsWithContents { get; init; }

        /// <summary>Faces with changes on top of their PBR material.</summary>
        public int PbrChangesLeftOut { get; init; }
    }

    public readonly record struct BlueprintProgress(int Done, int Total);

    /// <summary>Saves the user's own objects as an <see cref="ObjectBlueprint"/> and builds them again.</summary>
    public sealed class BlueprintsClient
    {
        /// <summary>IMG_WHITE (indra_constants.cpp:53), which every resident has as the Blank texture.</summary>
        public static readonly Guid BlankTexture = new("5748decc-f629-461c-9a36-a35a221fe21f");

        private const uint PrimPcode = 9;
        private const ObjectPermissionBits FullPermissions = ObjectPermissionBits.Copy | ObjectPermissionBits.Modify | ObjectPermissionBits.Transfer;
        private static readonly ObjectPhysicsChange s_ordinaryPhysics = new(ObjectPhysicsShapeType.Primitive, 1000, 0.6f, 0.5f, 1);

        // get_is_predefined_texture (lltexturectrl.cpp:84-97), and the transparent texture
        private static readonly HashSet<Guid> s_everyonesAssets =
        [
            BlankTexture,
            new("89556747-24cb-43ed-920b-47caed15465f"),
            new("87e0e8f7-8729-1ea8-cfc9-8915773009db"),
            new("85f28839-7a1c-b4e3-d71d-967792970a7b"),
            new("5b53359e-59dd-d8a2-04c3-9e65134da47a"),
            new("8dcd4a48-2d37-4909-9f78-f7a9eb4ef903"),
            ObjectsClient.DefaultSculptTexture,
            Protocol.MaterialCodec.BlankAssetId,
        ];

        private readonly SecondLifeClient _client;

        /// <summary>True for a texture or material that comes with every viewer, so its id may go anywhere.</summary>
        public static bool IsEveryonesAsset(Guid assetId) => s_everyonesAssets.Contains(assetId);

        internal BlueprintsClient(SecondLifeClient client) => _client = client;

        /// <summary>
        /// Reads whole objects. Refuses them unless this resident made and owns every part, with full permissions. An id of a
        /// texture or material is kept when it comes with every viewer or <paramref name="mayCopyAsset"/> agrees.
        /// </summary>
        public async Task<BlueprintCapture> CaptureAsync(
            IReadOnlyList<Guid> rootIds,
            Func<Guid, bool> mayCopyAsset,
            IProgress<BlueprintProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(rootIds);
            ArgumentNullException.ThrowIfNull(mayCopyAsset);
            var linksets = rootIds.Distinct().Select(FindLinkset).ToArray();
            if (linksets.Length is 0 or > ObjectBlueprint.MostObjects)
            {
                throw new BlueprintException($"Choose 1 to {ObjectBlueprint.MostObjects} objects.");
            }

            if (linksets.Select(static parts => parts[0].RegionHandle).Distinct().Count() > 1)
            {
                throw new BlueprintException("The objects are in different regions.");
            }

            var total = linksets.Sum(static parts => parts.Count);
            if (total > ObjectBlueprint.MostParts)
            {
                throw new BlueprintException($"These objects have {total} parts. A file holds {ObjectBlueprint.MostParts}.");
            }

            // Nothing is kept of anything until every part has been found to be the user's own
            var self = _client.GetConnectedSession().CurrentLogin?.Agent ?? throw new BlueprintException("Sign in first.");
            var properties = new Dictionary<Guid, ObjectProperties>(total);
            foreach (var part in linksets.SelectMany(static parts => parts))
            {
                var known = await _client.Objects.GetPropertiesAsync(part.Id, cancellationToken).ConfigureAwait(false);
                if (known.CreatorId != self || known.OwnerId != self || (known.BaseMask & (uint)FullPermissions) != (uint)FullPermissions)
                {
                    throw new BlueprintException($"You can only save what you made and own yourself. {Named(known)} has another creator or owner, or limited permissions.");
                }

                properties[part.Id] = known;
                progress?.Report(new BlueprintProgress(properties.Count, total * 2));
            }

            var assets = new AssetFilter(mayCopyAsset);
            var legacy = await ReadLegacyMaterialsAsync(linksets, properties, cancellationToken).ConfigureAwait(false);
            var physics = await ReadPhysicsAsync(properties.Keys.ToArray(), cancellationToken).ConfigureAwait(false);
            var objects = new List<BlueprintObject>(linksets.Length);
            var pbrChanges = 0;
            foreach (var parts in linksets)
            {
                objects.Add(new BlueprintObject
                {
                    Phantom = (parts[0].Flags & ObjectFlags.Phantom) != 0,
                    Parts = parts.Select(part => ReadPart(part, properties[part.Id], legacy, physics.GetValueOrDefault(part.Id), assets)).ToArray(),
                });
                pbrChanges += parts.Sum(part => _client.Objects.GetMaterialOverride(part.Id)?.Faces.Count ?? 0);
                progress?.Report(new BlueprintProgress(total + objects.Sum(static item => item.Parts.Count), total * 2));
            }

            var box = new ObjectBlueprint { Objects = objects }.Bounds();
            var origin = new Vector3((box.Low.X + box.High.X) / 2, (box.Low.Y + box.High.Y) / 2, box.Low.Z);
            return new BlueprintCapture(new ObjectBlueprint
            {
                Objects = objects.Select(item => item with { Parts = [item.Parts[0] with { Position = item.Parts[0].Position - origin }, .. item.Parts.Skip(1)] }).ToArray(),
            })
            {
                AssetsLeftOut = assets.LeftOut.Count,
                PartsWithContents = linksets.SelectMany(static parts => parts).Count(static part => (part.Flags & ObjectFlags.InventoryEmpty) == 0),
                PbrChangesLeftOut = pbrChanges,
            };
        }

        /// <summary>
        /// Builds everything with the bottom centre at <paramref name="place"/> in the active region and returns the roots.
        /// When it fails or is cancelled, what was built so far is deleted (it goes to the Trash).
        /// </summary>
        public async Task<IReadOnlyList<Guid>> BuildAsync(
            ObjectBlueprint blueprint,
            Vector3 place,
            IProgress<BlueprintProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(blueprint);
            foreach (var item in blueprint.Objects)
            {
                foreach (var part in item.Parts)
                {
                    var position = place + ObjectBlueprint.Place(item.Parts[0], part).Position;
                    if (position is not { X: >= 0 and < 256, Y: >= 0 and < 256, Z: > 0 and < 4096 })
                    {
                        throw new BlueprintException("Part of it would be outside the region. Stand farther from the border.");
                    }
                }
            }

            var total = blueprint.PartCount;
            var done = 0;
            var standing = new List<Guid>();
            try
            {
                foreach (var item in blueprint.Objects)
                {
                    var ids = new List<Guid>(item.Parts.Count);
                    foreach (var part in item.Parts)
                    {
                        var (offset, rotation) = ObjectBlueprint.Place(item.Parts[0], part);
                        await BuildPartAsync(part, place, place + offset, rotation, id =>
                        {
                            ids.Add(id);
                            standing.Add(id);
                        }, cancellationToken).ConfigureAwait(false);
                        progress?.Report(new BlueprintProgress(++done, total));
                    }

                    if (ids.Count > 1)
                    {
                        await _client.Objects.LinkAsync(ids[0], ids.Skip(1).ToArray(), cancellationToken).ConfigureAwait(false);
                        standing.RemoveAll(id => id != ids[0] && ids.Contains(id));
                    }

                    // The shape type None is only for the children of a linkset
                    for (var index = 0; index < ids.Count; index++)
                    {
                        if (item.Parts[index].Physics is { } physics)
                        {
                            await _client.Objects.SetPhysicsAsync(ids[index], physics, cancellationToken).ConfigureAwait(false);
                        }
                    }

                    if (item.Phantom)
                    {
                        await _client.Objects.SetBehaviorAsync(ids[0], new ObjectBehavior(Phantom: true), cancellationToken).ConfigureAwait(false);
                    }
                }

                return standing;
            }
            catch (Exception exception)
            {
                var left = await ClearAwayAsync(standing).ConfigureAwait(false);
                if (exception is OperationCanceledException && left == 0)
                {
                    throw;
                }

                var reason = exception is ObjectException { Code: "ObjectCreationTimeout" }
                    ? "The region did not create a part. Building may not be allowed here, or the land may be full."
                    : $"Building stopped: {exception.Message}";
                throw new BlueprintException(left == 0 ? reason : $"{reason} {left} parts could not be cleared away.", exception);
            }
        }

        private async Task BuildPartAsync(BlueprintPart part, Vector3 place, Vector3 position, Quaternion rotation, Action<Guid> created, CancellationToken token)
        {
            var objects = _client.Objects;
            // The region makes nothing in mid-air: every part starts where a ray down at the place meets something. Not
            // cancelled halfway, or a part would be left that nobody knows of
            var state = await objects.CreateAsync(new ObjectCreation(place with { Z = MathF.Max(0, place.Z - 20) })
            {
                Placement = ObjectPlacement.Raycast,
                RayStart = place with { Z = MathF.Min(4096, place.Z + 2) },
                Scale = part.Scale,
                Rotation = rotation,
                Material = part.Material,
            }, CancellationToken.None).ConfigureAwait(false);
            var id = state.Id;
            created(id);
            token.ThrowIfCancellationRequested();
            if (part.Shape != state.Shape)
            {
                await objects.SetShapeParametersAsync(id, part.Shape, token).ConfigureAwait(false);
            }

            if (part.Sculpt is { } sculpt)
            {
                await objects.SetSculptAsync(id, sculpt, token).ConfigureAwait(false);
            }

            if (part.Flexible is { } flexible)
            {
                await objects.SetFlexibleAsync(id, flexible, token).ConfigureAwait(false);
            }

            if (part.Light is { } light)
            {
                await objects.SetLightAsync(id, light, token).ConfigureAwait(false);
            }

            if (part.LightImage is { } image)
            {
                await objects.SetLightImageAsync(id, image, token).ConfigureAwait(false);
            }

            if (part.ReflectionProbe is { } probe)
            {
                await objects.SetReflectionProbeAsync(id, probe, token).ConfigureAwait(false);
            }

            await objects.SetTransformAsync(id, new ObjectTransform(position, rotation, part.Scale), token).ConfigureAwait(false);
            if (part.Faces.Count > 0)
            {
                await objects.SetSurfaceFacesAsync(id, part.Faces, token).ConfigureAwait(false);
            }

            if (part.Materials.Count > 0)
            {
                await objects.SetLegacyFaceMaterialsAsync(part.Materials.Select(row => new LegacyFaceMaterialUpdate(state.LocalId, row.Face, row.Material, state.RegionHandle)).ToArray(), token).ConfigureAwait(false);
            }

            if (part.PbrMaterials.Count > 0)
            {
                await objects.ApplyMaterialAssetsAsync(part.PbrMaterials.Select(row => new ObjectMaterialAssetUpdate(id, row.Face, row.MaterialId)).ToArray(), token).ConfigureAwait(false);
            }

            if (part.ClickAction != ObjectClickAction.Touch)
            {
                await objects.SetClickActionAsync(id, part.ClickAction, token).ConfigureAwait(false);
            }

            await SetNextOwnerAsync(id, part.NextOwner, token).ConfigureAwait(false);
            if (part.Description.Length > 0)
            {
                await objects.SetDescriptionAsync(id, part.Description, token).ConfigureAwait(false);
            }

            await objects.SetNameAsync(id, part.Name, token).ConfigureAwait(false);
        }

        private async Task SetNextOwnerAsync(Guid id, ObjectPermissionBits wanted, CancellationToken token)
        {
            wanted &= FullPermissions;
            var now = (ObjectPermissionBits)(await _client.Objects.GetPropertiesAsync(id, token).ConfigureAwait(false)).NextOwnerMask & FullPermissions;
            // Given first: the grid takes no object that can be neither copied nor given away
            if ((wanted & ~now) is not ObjectPermissionBits.None and var give)
            {
                await _client.Objects.SetPermissionsAsync(id, new ObjectPermissionChange(ObjectPermissionField.NextOwner, give, true), token).ConfigureAwait(false);
            }

            if ((now & ~wanted) is not ObjectPermissionBits.None and var take && (wanted & (ObjectPermissionBits.Copy | ObjectPermissionBits.Transfer)) != 0)
            {
                await _client.Objects.SetPermissionsAsync(id, new ObjectPermissionChange(ObjectPermissionField.NextOwner, take, false), token).ConfigureAwait(false);
            }
        }

        private async Task<int> ClearAwayAsync(IReadOnlyList<Guid> ids)
        {
            var left = 0;
            foreach (var id in ids)
            {
                try
                {
                    await _client.Objects.DeleteAsync(id, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // A linked child went with its root, for one
                    if (_client.Objects.FindObserved(id) is not null)
                    {
                        left++;
                    }
                }
            }

            return left;
        }

        private List<WorldObjectSnapshot> FindLinkset(Guid rootId)
        {
            if (_client.Objects.FindObserved(rootId) is not { } root)
            {
                throw new BlueprintException("An object is no longer here.");
            }

            if (root.ParentLocalId != 0)
            {
                throw new BlueprintException("Choose whole objects that stand in the region.");
            }

            var parts = _client.GetConnectedSession().Objects.GetLinkedParts(root).Prepend(root).ToList();
            if (root.LinksetPrimCount is { } count && count > parts.Count)
            {
                throw new BlueprintException($"Not every part of an object has arrived yet: {parts.Count} of {count}. Try again in a moment.");
            }

            foreach (var part in parts)
            {
                if (part.Pcode != PrimPcode || part.Position is null || part.Rotation is null || part.Scale is null || part.Shape is null)
                {
                    throw new BlueprintException("Trees, grass and parts that have not fully arrived cannot be saved.");
                }

                if (part.ExtraParams?.Sculpt is { } sculpt && ObjectBlueprint.IsMesh(sculpt.SculptType))
                {
                    throw new BlueprintException("An object has mesh parts. They can only be made by uploading the model again.");
                }
            }

            return parts;
        }

        private async Task<IReadOnlyDictionary<Guid, LegacyMaterial>> ReadLegacyMaterialsAsync(
            IEnumerable<List<WorldObjectSnapshot>> linksets,
            Dictionary<Guid, ObjectProperties> properties,
            CancellationToken token)
        {
            var regions = linksets.SelectMany(static parts => parts)
                .SelectMany(part => FacesOf(part, properties[part.Id]).Select(face => (part.RegionHandle, face.MaterialId)))
                .Where(static row => row.MaterialId != Guid.Empty)
                .Distinct()
                .GroupBy(static row => row.RegionHandle, static row => row.MaterialId);
            var materials = new Dictionary<Guid, LegacyMaterial>();
            foreach (var region in regions)
            {
                foreach (var some in region.Chunk(50))
                {
                    foreach (var (id, material) in await _client.Objects.GetLegacyMaterialsForRegionAsync(region.Key, some, token).ConfigureAwait(false))
                    {
                        materials[id] = material;
                    }
                }
            }

            return materials;
        }

        private async Task<Dictionary<Guid, ObjectPhysicsChange>> ReadPhysicsAsync(Guid[] ids, CancellationToken token)
        {
            var found = new Dictionary<Guid, ObjectPhysicsChange>();
            try
            {
                foreach (var id in ids)
                {
                    var physics = await _client.Objects.GetPhysicsAsync(id, token).ConfigureAwait(false);
                    var values = new ObjectPhysicsChange(physics.ShapeType, physics.Density, physics.Friction, physics.Restitution, physics.GravityMultiplier);
                    // The region tells only the shape type of some linked parts
                    if (values != s_ordinaryPhysics && values != new ObjectPhysicsChange(ObjectPhysicsShapeType.Primitive))
                    {
                        found[id] = values;
                    }
                }
            }
            catch (Protocol.Http.GridException exception) when (exception.Code == Protocol.Http.GridErrorCode.CapabilityNotGranted)
            {
                // A region without it has nothing to keep
            }

            return found;
        }

        private static IReadOnlyList<ObjectSurfaceFace> FacesOf(WorldObjectSnapshot part, ObjectProperties properties)
        {
            return part.TextureEntry is { Length: > 0 } entry && properties.TextureIds.Count > 0
                ? ObjectSurfaceCodec.DecodeTextureEntry(entry, properties.TextureIds.Count)
                : [];
        }

        private static BlueprintPart ReadPart(
            WorldObjectSnapshot part,
            ObjectProperties properties,
            IReadOnlyDictionary<Guid, LegacyMaterial> legacy,
            ObjectPhysicsChange? physics,
            AssetFilter assets)
        {
            var extra = part.ExtraParams;
            var faces = FacesOf(part, properties);
            return new BlueprintPart
            {
                Name = properties.Name,
                Description = properties.Description,
                Position = part.Position!.Value,
                Rotation = part.Rotation!.Value,
                Scale = part.Scale!.Value,
                Material = part.Material ?? ObjectMaterial.Wood,
                ClickAction = part.ClickAction ?? ObjectClickAction.Touch,
                Shape = part.Shape!,
                Sculpt = extra?.Sculpt is { } sculpt ? new ObjectSculpt(assets.Keep(sculpt.TextureId, ObjectsClient.DefaultSculptTexture), sculpt.SculptType) : null,
                Flexible = extra?.Flexible is { } flexible
                    ? new ObjectFlexible(flexible.Tension, flexible.AirFriction, flexible.Gravity, flexible.WindSensitivity, flexible.UserForce, flexible.SimulateLod)
                    : null,
                Light = extra?.Light is { } light ? new ObjectLight(light.Red, light.Green, light.Blue, light.Alpha, light.Radius, light.Cutoff, light.Falloff) : null,
                LightImage = extra?.LightImage is { } image && image.TextureId != Guid.Empty ? new ObjectLightImage(assets.Keep(image.TextureId, BlankTexture), image.Direction) : null,
                ReflectionProbe = extra?.ReflectionProbe is { } probe
                    ? new ObjectReflectionProbe(
                        probe.Ambiance,
                        probe.ClipDistance,
                        (probe.Flags & Protocol.Wire.SimReflectionProbeParams.BoxVolume) != 0,
                        (probe.Flags & Protocol.Wire.SimReflectionProbeParams.Dynamic) != 0,
                        (probe.Flags & Protocol.Wire.SimReflectionProbeParams.Mirror) != 0)
                    : null,
                // The media bit stays behind with the media, and the material goes by its values
                Faces = faces.Select(face => face with
                {
                    TextureId = assets.Keep(face.TextureId, BlankTexture),
                    MediaFlags = (byte)(face.MediaFlags & ~1),
                    MaterialId = Guid.Empty,
                }).ToArray(),
                Materials = faces
                    .Select((face, index) => (Face: index, Material: legacy.GetValueOrDefault(face.MaterialId)))
                    .Where(static row => row.Material is not null)
                    .Select(row => new BlueprintFaceMaterial(row.Face, row.Material! with
                    {
                        NormalMap = assets.Keep(row.Material.NormalMap, Guid.Empty),
                        SpecularMap = assets.Keep(row.Material.SpecularMap, Guid.Empty),
                    }))
                    .ToArray(),
                PbrMaterials = (extra?.RenderMaterial?.Entries ?? [])
                    .Select(row => new BlueprintFacePbr(row.Face, assets.Keep(row.MaterialId, Guid.Empty)))
                    .Where(row => row.MaterialId != Guid.Empty && row.Face < faces.Count)
                    .ToArray(),
                Physics = physics,
                NextOwner = (ObjectPermissionBits)properties.NextOwnerMask & FullPermissions,
            };
        }

        private static string Named(ObjectProperties properties) => string.IsNullOrWhiteSpace(properties.Name) ? "A part" : $"“{properties.Name}”";

        private sealed class AssetFilter(Func<Guid, bool> mayCopy)
        {
            private readonly Dictionary<Guid, bool> _answers = [];

            public HashSet<Guid> LeftOut { get; } = [];

            public Guid Keep(Guid id, Guid instead)
            {
                if (id == Guid.Empty || s_everyonesAssets.Contains(id))
                {
                    return id;
                }

                if (_answers.TryGetValue(id, out var allowed) == false)
                {
                    _answers[id] = allowed = mayCopy(id);
                }

                if (allowed)
                {
                    return id;
                }

                LeftOut.Add(id);
                return instead;
            }
        }
    }
}
