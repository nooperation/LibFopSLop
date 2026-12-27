using System.Numerics;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Client.Blueprints;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// What LLPanelVolume and LLPanelFace offer besides light and flexible path: projector, reflection probe, physics, animated
    /// mesh, and copying these and the faces from one part to another. The copies are kept until the viewer closes.
    /// </summary>
    public sealed partial class MainViewModel
    {
        public CopiedFeatures? CopiedFeatures { get; private set; }

        public CopiedLight? CopiedLight { get; private set; }

        public CopiedFaces? CopiedFaces { get; private set; }

        private Guid _copiedFacesFrom;

        public bool CopiedFromSamePart(IReadOnlyList<Guid> objectIds) => objectIds is [var only] && only == _copiedFacesFrom;

        /// <summary>Null when there is nothing to edit it on; otherwise the values the region has.</summary>
        public async Task<(ObjectPhysicsSnapshot? Physics, string? Error)> LoadObjectPhysicsAsync(Guid objectId)
        {
            if (_session.Client is not { } client)
            {
                return (null, "Not connected.");
            }

            try
            {
                return (await client.Objects.GetPhysicsAsync(objectId, _sessionLifetime.Token).ConfigureAwait(true), null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return (null, ErrorText.Describe(exception));
            }
        }

        public Task<ObjectEditOutcome> ApplyObjectPhysicsAsync(Guid objectId, ObjectPhysicsChange change)
            => EditPartsAsync("physics", [objectId], (client, id, token) => client.Objects.SetPhysicsAsync(id, change, token));

        /// <summary>A light that throws a picture (LLPanelVolume::setLightTextureID); null makes it shine all around again.</summary>
        public Task<ObjectEditOutcome> ApplyObjectProjectorAsync(Guid objectId, ObjectLightImage? projector)
            => EditPartsAsync("projector", [objectId], (client, id, token) => SetProjectorAsync(client, id, projector, token));

        public Task<ObjectEditOutcome> SetAnimatedMeshAsync(Guid objectId, bool animated)
            => EditPartsAsync("animated-mesh", [objectId], (client, id, token) => client.Objects.SetExtendedMeshAsync(id, new ObjectExtendedMesh(animated), token));

        /// <summary>
        /// LLPanelVolume::doSendIsReflectionProbe and onCommitProbe: a new probe, or one whose volume changed, takes the shape of
        /// its volume and becomes phantom and invisible. Null makes it an ordinary part again; its looks do not come back.
        /// </summary>
        public Task<ObjectEditOutcome> ApplyObjectProbeAsync(Guid objectId, ObjectReflectionProbe? probe) => EditPartsAsync("reflection-probe", [objectId], async (client, id, token) =>
        {
            var part = client.Objects.FindObserved(id) ?? throw new ObjectException("ObjectNotObserved", id);
            var current = part.ExtraParams?.ReflectionProbe;
            if (probe is null)
            {
                if (current is null)
                {
                    return;
                }

                await client.Objects.ClearReflectionProbeAsync(id, token).ConfigureAwait(true);
                if (part.ParentLocalId == 0 && part.LinksetPrimCount > 1 && part.Flags.HasFlag(ObjectFlags.Phantom))
                {
                    await client.Objects.SetBehaviorAsync(id, new ObjectBehavior(Phantom: false), token).ConfigureAwait(true);
                }

                return;
            }

            await client.Objects.SetReflectionProbeAsync(id, probe, token).ConfigureAwait(true);
            if (current is not null && ((current.Flags & SimReflectionProbeParams.BoxVolume) != 0) == probe.BoxVolume)
            {
                return;
            }

            if (part.ParentLocalId == 0)
            {
                await client.Objects.SetBehaviorAsync(id, new ObjectBehavior(Phantom: true), token).ConfigureAwait(true);
            }

            if (client.Objects.GetPbrMaterialFaces(id) is { Count: > 0 } materials)
            {
                await client.Objects.ApplyMaterialAssetsAsync(materials.Select(face => new ObjectMaterialAssetUpdate(id, face.Face, Guid.Empty)).ToArray(), token).ConfigureAwait(true);
            }

            await client.Objects.SetPrimitiveKindAsync(id, probe.BoxVolume ? PrimitiveKind.Cube : PrimitiveKind.Sphere, token).ConfigureAwait(true);
            if (probe.BoxVolume == false && part.ParentLocalId == 0 && part.Scale is { } scale && (scale.X != scale.Y || scale.X != scale.Z))
            {
                await client.Objects.SetTransformAsync(id, new ObjectTransform(Scale: new Vector3(scale.X)), token).ConfigureAwait(true);
            }

            var faces = await client.Objects.GetSurfaceFacesAsync(id, token).ConfigureAwait(true);
            await client.Objects.SetSurfaceFacesAsync(id, faces.Select(static face => face with { Alpha = 0 }).ToArray(), token).ConfigureAwait(true);
        });

        public async Task<string> CopyFeaturesAsync(Guid objectId)
        {
            if (_session.Client is not { } client || client.Objects.FindObserved(objectId) is not { } part)
            {
                return "This part is no longer here.";
            }

            var (physics, error) = await LoadObjectPhysicsAsync(objectId).ConfigureAwait(true);
            CopiedFeatures = new CopiedFeatures(
                part.ExtraParams?.Flexible is { } flexible
                    ? new ObjectFlexible(flexible.Tension, flexible.AirFriction, flexible.Gravity, flexible.WindSensitivity, flexible.UserForce, flexible.SimulateLod)
                    : null,
                physics is null ? null : new ObjectPhysicsChange(physics.ShapeType, physics.Density, physics.Friction, physics.Restitution, physics.GravityMultiplier),
                part.Material);
            DiagnosticsHub.Record("object-clipboard", "Features copied.", new { objectId, CopiedFeatures, error });
            return error is null ? "Copied the flexible path, physics and material." : $"Copied the flexible path and material. The physics could not be read: {error}";
        }

        public Task<ObjectEditOutcome> PasteFeaturesAsync(IReadOnlyList<Guid> objectIds)
        {
            if (CopiedFeatures is not { } copied)
            {
                return Task.FromResult(new ObjectEditOutcome(false, Error: "No features were copied."));
            }

            return EditPartsAsync("paste-features", objectIds, async (client, id, token) =>
            {
                var part = client.Objects.FindObserved(id) ?? throw new ObjectException("ObjectNotObserved", id);
                if (copied.Material is { } material && part.Material != material)
                {
                    await client.Objects.SetMaterialAsync(id, material, token).ConfigureAwait(true);
                }

                if (copied.Physics is { } physics)
                {
                    // Only a linked part can be left out of the physics shape
                    if (physics.ShapeType == ObjectPhysicsShapeType.None && part.ParentLocalId == 0)
                    {
                        physics = physics with { ShapeType = null };
                    }

                    if (physics != new ObjectPhysicsChange())
                    {
                        await client.Objects.SetPhysicsAsync(id, physics, token).ConfigureAwait(true);
                    }
                }

                if (copied.Flexible is not null ? ObjectsClient.CanBeFlexible(part) : part.ExtraParams?.Flexible is not null)
                {
                    await client.Objects.SwitchFlexibleAsync(id, copied.Flexible, token).ConfigureAwait(true);
                }
            });
        }

        public string CopyLight(Guid objectId)
        {
            if (_session.Client is not { } client || client.Objects.FindObserved(objectId) is not { } part)
            {
                return "This part is no longer here.";
            }

            var light = part.ExtraParams?.Light;
            var image = light is null ? null : part.ExtraParams?.LightImage;
            var probe = part.ExtraParams?.ReflectionProbe;
            var mayUseImage = image is null || BlueprintsClient.IsEveryonesAsset(image.TextureId) || MayCopyAssetId(image.TextureId);
            CopiedLight = new CopiedLight(
                light is null ? null : new ObjectLight(light.Red, light.Green, light.Blue, light.Alpha, light.Radius, light.Cutoff, light.Falloff),
                image is null || mayUseImage == false ? null : new ObjectLightImage(image.TextureId, image.Direction),
                probe is null
                    ? null
                    : new ObjectReflectionProbe(
                        probe.Ambiance,
                        probe.ClipDistance,
                        (probe.Flags & SimReflectionProbeParams.BoxVolume) != 0,
                        (probe.Flags & SimReflectionProbeParams.Dynamic) != 0,
                        (probe.Flags & SimReflectionProbeParams.Mirror) != 0))
            {
                ProjectorLeftOut = mayUseImage == false,
            };
            DiagnosticsHub.Record("object-clipboard", "Light copied.", new { objectId, CopiedLight });
            var what = (light, probe) switch
            {
                (not null, not null) => "Copied the light and the reflection probe.",
                (not null, null) => "Copied the light.",
                (null, not null) => "Copied the reflection probe.",
                _ => "Copied: no light. Pasting turns a light off.",
            };
            return mayUseImage ? what : what + " Its projector picture stays behind, because you may not copy it.";
        }

        public Task<ObjectEditOutcome> PasteLightAsync(IReadOnlyList<Guid> objectIds)
        {
            if (CopiedLight is not { } copied)
            {
                return Task.FromResult(new ObjectEditOutcome(false, Error: "No light was copied."));
            }

            return EditPartsAsync("paste-light", objectIds, async (client, id, token) =>
            {
                var part = client.Objects.FindObserved(id) ?? throw new ObjectException("ObjectNotObserved", id);
                if (copied.Light is { } light)
                {
                    await client.Objects.SetLightAsync(id, light, token).ConfigureAwait(true);
                }
                else if (part.ExtraParams?.Light is not null)
                {
                    await client.Objects.ClearLightAsync(id, token).ConfigureAwait(true);
                }

                if (copied.ProjectorLeftOut == false)
                {
                    await SetProjectorAsync(client, id, copied.Projector, token).ConfigureAwait(true);
                }

                if (copied.Probe is { } probe)
                {
                    await client.Objects.SetReflectionProbeAsync(id, probe, token).ConfigureAwait(true);
                }
                else if (part.ExtraParams?.ReflectionProbe is not null)
                {
                    await client.Objects.ClearReflectionProbeAsync(id, token).ConfigureAwait(true);
                }
            });
        }

        /// <summary>LLPanelFace::onCopyColor and onCopyTexture in one: one face, or every face when <paramref name="face"/> is null.</summary>
        public async Task<string> CopyFacesAsync(Guid objectId, int? face)
        {
            if (_session.Client is not { } client)
            {
                return "Not connected.";
            }

            try
            {
                var token = _sessionLifetime.Token;
                var surfaces = await client.Objects.GetSurfaceFacesAsync(objectId, token).ConfigureAwait(true);
                if (face is { } wanted && wanted >= surfaces.Count)
                {
                    return $"This part has faces 0 to {surfaces.Count - 1}.";
                }

                var properties = await client.Objects.GetPropertiesAsync(objectId, token).ConfigureAwait(true);
                const uint Full = (uint)(ObjectPermissionBits.Copy | ObjectPermissionBits.Modify | ObjectPermissionBits.Transfer);
                var madeByOwner = properties.CreatorId == properties.OwnerId && (properties.OwnerMask & Full) == Full;
                var answers = new Dictionary<Guid, bool>();
                bool MayUse(Guid id)
                {
                    if (id == Guid.Empty || madeByOwner)
                    {
                        return true;
                    }

                    return answers.TryGetValue(id, out var may) ? may : answers[id] = BlueprintsClient.IsEveryonesAsset(id) || MayCopyAssetId(id);
                }

                var indexes = face is { } one ? [one] : Enumerable.Range(0, surfaces.Count).ToArray();
                var materials = await ReadMapsAsync(client, objectId, indexes.Select(index => surfaces[index].MaterialId), token).ConfigureAwait(true);
                var pbr = client.Objects.GetPbrMaterialFaces(objectId).ToDictionary(static row => row.Face, static row => row.MaterialId);
                var changes = client.Objects.GetMaterialOverride(objectId)?.Faces.ToDictionary(static row => row.Face);
                var copies = new List<CopiedFace>(indexes.Length);
                foreach (var index in indexes)
                {
                    var material = materials.GetValueOrDefault(surfaces[index].MaterialId);
                    var pbrId = pbr.GetValueOrDefault(index);
                    var change = pbrId == Guid.Empty ? null : changes?.GetValueOrDefault(index);
                    var mayUsePbr = MayUse(pbrId) && (change is null || change.Textures.All(MayUse));
                    copies.Add(new CopiedFace(surfaces[index])
                    {
                        MayUseTexture = MayUse(surfaces[index].TextureId),
                        Material = material,
                        MayUseNormalMap = material is null || MayUse(material.NormalMap),
                        MayUseSpecularMap = material is null || MayUse(material.SpecularMap),
                        PbrMaterial = pbrId,
                        MayUsePbr = mayUsePbr,
                        PbrChanges = change is not null && await LoadPbrFaceMaterialAsync(objectId, index, token).ConfigureAwait(true) is { } loaded
                            ? PbrMaterialOverrideCodec.Encode(loaded.Material)
                            : null,
                    });
                }

                CopiedFaces = new CopiedFaces(copies);
                _copiedFacesFrom = objectId;
                DiagnosticsHub.Record("object-clipboard", "Faces copied.", new { objectId, face, faces = copies.Count, CopiedFaces.LeftOut, withMaps = copies.Count(static copy => copy.Material is not null), withPbr = copies.Count(static copy => copy.PbrMaterial != Guid.Empty) });
                var text = face is null ? $"Copied {CountOf(copies.Count, "face")}." : $"Copied face {face}.";
                return CopiedFaces.LeftOut == 0
                    ? text
                    : $"{text} {CountOf(CopiedFaces.LeftOut, "texture or material", "textures or materials")} will only go onto this same part, because you may not copy {(CopiedFaces.LeftOut == 1 ? "it" : "them")}.";
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return $"Copying failed: {ErrorText.Describe(exception)}";
            }
        }

        /// <summary>Colour, transparency, glow and full bright onto one face, or every face when <paramref name="face"/> is null.</summary>
        public Task<ObjectEditOutcome> PasteFaceColorsAsync(IReadOnlyList<Guid> objectIds, int? face) => PasteFacesAsync("paste-color", objectIds, face, async (client, id, surfaces, copies, token) =>
        {
            await client.Objects.SetSurfaceFacesAsync(id, surfaces.Select((surface, index) => copies[index] is { } copy ? Models.CopiedFaces.WithColor(surface, copy.Surface) : surface).ToArray(), token).ConfigureAwait(true);
        });

        /// <summary>
        /// Everything else: the picture and how it lies, normal and specular maps and the PBR material. What the copied face did
        /// not have is taken away; the official viewer leaves an old normal map standing.
        /// </summary>
        public Task<ObjectEditOutcome> PasteFaceTexturesAsync(IReadOnlyList<Guid> objectIds, int? face) => PasteFacesAsync("paste-texture", objectIds, face, async (client, id, surfaces, copies, token) =>
        {
            var part = client.Objects.FindObserved(id) ?? throw new ObjectException("ObjectNotObserved", id);
            await client.Objects.SetSurfaceFacesAsync(id, surfaces.Select((surface, index) => copies[index] is { } copy ? Models.CopiedFaces.WithTexture(surface, copy) : surface).ToArray(), token).ConfigureAwait(true);

            var current = await ReadMapsAsync(client, id, surfaces.Where((_, index) => copies[index] is { Material: not null } copy && (copy.MayUseNormalMap && copy.MayUseSpecularMap) == false).Select(static surface => surface.MaterialId), token).ConfigureAwait(true);
            var maps = new List<LegacyFaceMaterialUpdate>();
            var pbrNow = client.Objects.GetPbrMaterialFaces(id).Select(static row => row.Face).ToHashSet();
            var pbr = new List<ObjectMaterialAssetUpdate>();
            for (var index = 0; index < copies.Length; index++)
            {
                if (copies[index] is not { } copy)
                {
                    continue;
                }

                if (copy.Material is not null || surfaces[index].MaterialId != Guid.Empty)
                {
                    maps.Add(new LegacyFaceMaterialUpdate(part.LocalId, index, Models.CopiedFaces.MaterialFor(current.GetValueOrDefault(surfaces[index].MaterialId), copy), part.RegionHandle));
                }

                if (copy.MayUsePbr && (copy.PbrMaterial != Guid.Empty || pbrNow.Contains(index)))
                {
                    pbr.Add(new ObjectMaterialAssetUpdate(id, index, copy.PbrMaterial, copy.PbrChanges));
                }
            }

            if (maps.Count > 0)
            {
                await client.Objects.SetLegacyFaceMaterialsAsync(maps, token).ConfigureAwait(true);
            }

            if (pbr.Count > 0)
            {
                await client.Objects.ApplyMaterialAssetsAsync(pbr, token).ConfigureAwait(true);
            }
        });

        /// <summary>The Texture tab's values on every face; the page and the maps each face has stay.</summary>
        public Task<ObjectEditOutcome> ApplySurfaceToEveryFaceAsync(Guid objectId, ObjectSurfaceFace value) => EditPartsAsync("texture-every-face", [objectId], async (client, id, token) =>
        {
            var surfaces = await client.Objects.GetSurfaceFacesAsync(id, token).ConfigureAwait(true);
            await client.Objects.SetSurfaceFacesAsync(
                id,
                surfaces.Select(surface => value with { MaterialId = surface.MaterialId, MediaFlags = (byte)((value.MediaFlags & 0x06) | (surface.MediaFlags & ~0x06)) }).ToArray(),
                token).ConfigureAwait(true);
        });

        /// <summary>LLSelectMgr::selectionTexScaleAutofit (llselectmgr.cpp:3076): every face from its own two sides; null means all faces.</summary>
        public Task<ObjectEditOutcome> ApplyRepeatsPerMeterAsync(Guid objectId, int? face, float repeats) => EditPartsAsync("texture-repeats", [objectId], async (client, id, token) =>
        {
            var scale = client.Objects.FindObserved(id)?.Scale ?? throw new InvalidOperationException("The size of the object is not known yet.");
            var surfaces = await client.Objects.GetSurfaceFacesAsync(id, token).ConfigureAwait(true);
            await client.Objects.SetSurfaceFacesAsync(
                id,
                surfaces.Select((surface, index) =>
                {
                    if (face is not null && face != index)
                    {
                        return surface;
                    }

                    var (s, t) = SurfaceFields.FaceSize(index, scale);
                    return surface with { ScaleS = s * repeats, ScaleT = t * repeats };
                }).ToArray(),
                token).ConfigureAwait(true);
        });

        private Task<ObjectEditOutcome> PasteFacesAsync(
            string action,
            IReadOnlyList<Guid> objectIds,
            int? face,
            Func<SecondLifeClient, Guid, IReadOnlyList<ObjectSurfaceFace>, CopiedFace?[], CancellationToken, Task> paste)
        {
            if (CopiedFaces is not { } copied)
            {
                return Task.FromResult(new ObjectEditOutcome(false, Error: "No face was copied."));
            }

            return EditPartsAsync(action, objectIds, async (client, id, token) =>
            {
                var surfaces = await client.Objects.GetSurfaceFacesAsync(id, token).ConfigureAwait(true);
                var copies = copied.For(surfaces.Count, face, out var error);
                if (error is not null)
                {
                    throw new InvalidOperationException(error);
                }

                if (id == _copiedFacesFrom)
                {
                    // What is on the part already may go onto its other faces
                    copies = copies.Select(static copy => copy is null ? null : copy with { MayUseTexture = true, MayUseNormalMap = true, MayUseSpecularMap = true, MayUsePbr = true }).ToArray();
                }

                await paste(client, id, surfaces, copies, token).ConfigureAwait(true);
            });
        }

        private static async Task SetProjectorAsync(SecondLifeClient client, Guid id, ObjectLightImage? projector, CancellationToken token)
        {
            if (projector is not null)
            {
                await client.Objects.SetLightImageAsync(id, projector, token).ConfigureAwait(true);
            }
            else if (client.Objects.FindObserved(id)?.ExtraParams?.LightImage is not null)
            {
                await client.Objects.ClearLightImageAsync(id, token).ConfigureAwait(true);
            }
        }

        private static async Task<IReadOnlyDictionary<Guid, LegacyMaterial>> ReadMapsAsync(SecondLifeClient client, Guid objectId, IEnumerable<Guid> materialIds, CancellationToken token)
        {
            var ids = materialIds.Where(static id => id != Guid.Empty).Distinct().ToArray();
            return ids.Length == 0
                ? new Dictionary<Guid, LegacyMaterial>()
                : await client.Objects.GetLegacyMaterialsForRegionAsync(client.Objects.FindObserved(objectId)?.RegionHandle ?? 0, ids, token).ConfigureAwait(true);
        }

        /// <summary>Puts another texture in the place of one on every face of the whole objects these parts belong to. Returns what to tell the user.</summary>
        public async Task<string> ReplaceTextureInObjectsAsync(IReadOnlyList<Guid> objectIds, Guid oldId, Guid newId)
        {
            var parts = objectIds.SelectMany(id => RenderScene.CollectLinksetInOrder(id)).Distinct().ToArray();
            var faces = 0;
            var changedParts = 0;
            var outcome = await EditPartsAsync("texture-replace", parts, async (client, id, token) =>
            {
                var changed = await client.Objects.ReplaceSurfaceTextureAsync(id, oldId, newId, token).ConfigureAwait(true);
                faces += changed;
                changedParts += changed > 0 ? 1 : 0;
            }).ConfigureAwait(true);
            var text = faces == 0
                ? "No face was changed."
                : $"Replaced the texture on {faces} face{(faces == 1 ? string.Empty : "s")} of {changedParts} part{(changedParts == 1 ? string.Empty : "s")}.";
            return outcome.Error is null ? text : $"{text} {outcome.Error}";
        }

        /// <summary>One after the other; the first failure is reported, the rest is still tried.</summary>
        private async Task<ObjectEditOutcome> EditPartsAsync(string action, IReadOnlyList<Guid> objectIds, Func<SecondLifeClient, Guid, CancellationToken, Task> edit)
        {
            if (_session.Client is not { } client)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            var ids = NormalizeObjectIds(objectIds);
            var applied = 0;
            string? error = null;
            foreach (var id in ids)
            {
                try
                {
                    await edit(client, id, _sessionLifetime.Token).ConfigureAwait(true);
                    applied++;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    error ??= exception is InvalidOperationException ? exception.Message : ErrorText.Describe(exception);
                }
            }

            if (error is not null && applied > 0)
            {
                error = $"{error} {applied} of {ids.Length} parts were changed.";
            }

            return CompleteEditAction(action, ids, error, applied);
        }
    }
}
