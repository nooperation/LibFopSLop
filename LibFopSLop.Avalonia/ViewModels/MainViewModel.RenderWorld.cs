using System.Diagnostics;
using System.Numerics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        private readonly WorldGeometryAssetService _worldGeometryAssets = new();
        private readonly WorldTextureAssetService _worldTextureAssets = new();
        private readonly WorldMaterialAssetService _worldMaterialAssets = new();
        private readonly Dictionary<Guid, IReadOnlyList<WorldSurfaceMaterial>> _avatarAppearanceMaterials = new();
        private readonly Dictionary<Guid, Vector3> _avatarAppearanceScales = new();

        public WorldScene RenderScene { get; } = new();

        public WorldCamera RenderCamera { get; } = new();

        public int WorldQualityLevel
        {
            get => _settings.WorldQualityLevel;
            set
            {
                var quality = Math.Clamp(value, 0, 2);
                if (_settings.WorldQualityLevel == quality)
                {
                    return;
                }

                _settings.WorldQualityLevel = quality;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        private void InitializeRenderFixtureIfRequested()
        {
            if (string.Equals(Environment.GetEnvironmentVariable("LIBFOPSLOP_WORLD_FIXTURE"), "1", StringComparison.Ordinal) == false)
            {
                return;
            }

            var fixture = WorldSceneFixture.Create().Capture();
            RenderScene.ReplaceObjects(fixture.Objects);
            foreach (var patch in fixture.Terrain)
            {
                RenderScene.AddOrUpdate(patch);
            }

            RenderCamera.Update(new Vector3(128, 128, 24), Vector3.UnitX);
            KeepChatOpenAfterDisconnect = true;
        }

        private void RefreshRenderCamera()
        {
            var client = _session.Client;
            var location = client?.Avatar.Location;
            if (client is null || location is null)
            {
                return;
            }

            RenderCamera.Update(location.Position, client.Avatar.Heading);
        }

        private void UpsertRenderAvatar(SceneEntity entity, bool isSelf)
        {
            if (entity.Id == Guid.Empty || entity.LocalId == 0)
            {
                return;
            }

            var client = _session.Client;
            var location = client?.Avatar.Location;
            if (client is null || location is null || entity.RegionHandle != location.RegionHandle)
            {
                return;
            }

            var position = isSelf == true ? location.Position : entity.Position;
            if (position is not { } avatarPosition)
            {
                return;
            }

            var rotation = entity.Rotation ?? Quaternion.Identity;
            if (isSelf == true)
            {
                var heading = client.Avatar.Heading;
                if (heading.LengthSquared() > 0.0001f)
                {
                    rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.Atan2(heading.Y, heading.X));
                }
            }

            var existing = RenderScene.Capture().Objects.FirstOrDefault(worldObject =>
                worldObject.Id == entity.Id && worldObject.Shape == WorldPrimitiveShape.Avatar);
            var faceMaterials = _avatarAppearanceMaterials.TryGetValue(entity.Id, out var appearanceMaterials) == true
                ? appearanceMaterials
                : existing?.FaceMaterials ?? Array.Empty<WorldSurfaceMaterial>();
            var appearanceScale = _avatarAppearanceScales.TryGetValue(entity.Id, out var cachedAppearanceScale) == true
                ? cachedAppearanceScale
                : Vector3.One;
            var avatar = new WorldSceneObject(
                entity.Id,
                entity.LocalId,
                0,
                avatarPosition,
                rotation,
                new Vector3(appearanceScale.X, appearanceScale.Y, 1.5f * appearanceScale.Z),
                WorldPrimitiveShape.Avatar,
                Vector4.One)
            {
                FaceMaterials = faceMaterials,
            };
            RenderScene.AddOrUpdate(avatar);

            if (faceMaterials.Count > 0
                && (existing is null || existing.FaceMaterials.SequenceEqual(faceMaterials) == false))
            {
                QueueRenderAssets(client, avatar);
            }
        }

        private void ApplyAvatarAppearance(
            Guid avatarId,
            ReadOnlyMemory<byte> textureEntry,
            ReadOnlyMemory<byte> visualParameters)
        {
            if (avatarId == Guid.Empty)
            {
                return;
            }

            var avatar = RenderScene.Capture().Objects.FirstOrDefault(worldObject =>
                worldObject.Id == avatarId && worldObject.Shape == WorldPrimitiveShape.Avatar);
            var materials = _avatarAppearanceMaterials.TryGetValue(avatarId, out var cachedMaterials) == true
                ? cachedMaterials
                : avatar?.FaceMaterials ?? Array.Empty<WorldSurfaceMaterial>();
            if (textureEntry.IsEmpty == false)
            {
                try
                {
                    var surfaces = ObjectSurfaceCodec.DecodeTextureEntry(textureEntry.Span, ObjectSurfaceCodec.MaximumFaceCount);
                    var decodedMaterials = Enumerable.Range(0, surfaces.Count)
                        .Select(_ => new WorldSurfaceMaterial())
                        .ToArray();
                    foreach (var faceIndex in new[] { 8, 9, 10 })
                    {
                        if (faceIndex < surfaces.Count)
                        {
                            decodedMaterials[faceIndex] = ToWorldMaterial(surfaces[faceIndex]);
                        }
                    }

                    materials = Array.AsReadOnly(decodedMaterials);
                    _avatarAppearanceMaterials[avatarId] = materials;
                }
                catch (ObjectException exception)
                {
                    Debug.WriteLine($"Could not decode baked avatar texture entries for {avatarId}: {exception.Code}");
                }
            }

            var appearanceScale = _avatarAppearanceScales.TryGetValue(avatarId, out var cachedAppearanceScale) == true
                ? cachedAppearanceScale
                : Vector3.One;
            if (WorldAvatarVisualParameters.TryGetProxyScale(visualParameters.Span, out var decodedAppearanceScale) == true)
            {
                appearanceScale = decodedAppearanceScale;
                _avatarAppearanceScales[avatarId] = appearanceScale;
            }

            if (avatar is null)
            {
                return;
            }

            var materialsChanged = avatar.FaceMaterials.SequenceEqual(materials) == false;
            var updatedScale = new Vector3(appearanceScale.X, appearanceScale.Y, 1.5f * appearanceScale.Z);
            var scaleChanged = avatar.Scale != updatedScale;
            if (materialsChanged == false && scaleChanged == false)
            {
                return;
            }

            var updated = avatar with { FaceMaterials = materials, Scale = updatedScale };
            RenderScene.AddOrUpdate(updated);
            if (materialsChanged == true && _session.Client is { } client)
            {
                QueueRenderAssets(client, updated);
            }
        }

        private void RefreshRenderObjects()
        {
            var client = _session.Client;
            var location = client?.Avatar.Location;
            if (client is null || location is null)
            {
                return;
            }

            var objects = client.Objects
                .GetObserved()
                .Where(worldObject => worldObject.RegionHandle == location.RegionHandle)
                .Select(worldObject => ToRenderObject(worldObject, client.Objects.GetMaterialOverride(worldObject.RegionHandle, worldObject.LocalId)))
                .Where(worldObject => worldObject is not null)
                .Cast<WorldSceneObject>()
                .ToDictionary(worldObject => worldObject.Id);
            foreach (var avatar in RenderScene.Capture().Objects.Where(worldObject => worldObject.Shape == WorldPrimitiveShape.Avatar))
            {
                objects[avatar.Id] = avatar;
            }

            var renderObjects = objects.Values.ToArray();
            RenderScene.ReplaceObjects(renderObjects);
            foreach (var worldObject in renderObjects)
            {
                QueueRenderAssets(client, worldObject);
            }

            RefreshTerrainMaterial(client);
        }

        private void HandleRenderObjectChanged(ObjectChangedEvent changed)
        {
            var location = _session.Client?.Avatar.Location;
            if (changed.Change == SceneChange.Removed)
            {
                RenderScene.Remove(changed.Object.Id);
                return;
            }
            if (location is null || changed.Object.RegionHandle != location.RegionHandle)
            {
                return;
            }

            var materialOverride = _session.Client?.Objects.GetMaterialOverride(changed.Object.RegionHandle, changed.Object.LocalId);
            var renderObject = ToRenderObject(changed.Object, materialOverride);
            if (renderObject is null)
            {
                RenderScene.Remove(changed.Object.Id);
                return;
            }

            RenderScene.AddOrUpdate(renderObject);
            if (_session.Client is { } client)
            {
                QueueRenderAssets(client, renderObject);
            }
        }

        private void HandleRenderMaterialOverride(ObjectMaterialOverrideEvent materialOverride)
        {
            var client = _session.Client;
            var location = client?.Avatar.Location;
            if (client is null || location is null || materialOverride.RegionHandle != location.RegionHandle)
            {
                return;
            }

            var observed = client.Objects
                .GetObserved()
                .FirstOrDefault(worldObject => worldObject.RegionHandle == materialOverride.RegionHandle && worldObject.LocalId == materialOverride.LocalId);
            if (observed is null)
            {
                return;
            }

            var renderObject = ToRenderObject(observed, materialOverride);
            if (renderObject is null)
            {
                return;
            }

            RenderScene.AddOrUpdate(renderObject);
            QueueRenderAssets(client, renderObject);
        }

        private void QueueRenderAssets(SecondLifeClient client, WorldSceneObject worldObject)
        {
            QueueRenderGeometry(client, worldObject);
            QueueRenderTextures(client, worldObject.FaceMaterials);
            foreach (var material in worldObject.FaceMaterials)
            {
                if (material.LegacyMaterialId != Guid.Empty)
                {
                    _ = LoadRenderMaterialAsync(client, worldObject.Id, material.LegacyMaterialId, _sessionLifetime.Token);
                }
            }
        }

        private void QueueRenderTextures(SecondLifeClient client, IReadOnlyList<WorldSurfaceMaterial> materials)
        {
            var textureIds = materials
                .SelectMany(material => new[]
                {
                    material.TextureId,
                    material.NormalTextureId,
                    material.SpecularTextureId,
                    material.PbrMetallicRoughnessTextureId,
                    material.PbrEmissiveTextureId,
                    material.OcclusionTextureId,
                })
                .Where(textureId => textureId != Guid.Empty)
                .Distinct();
            foreach (var textureId in textureIds)
            {
                QueueRenderTexture(client, textureId);
            }
        }

        private void QueueRenderGeometry(SecondLifeClient client, WorldSceneObject worldObject)
        {
            if (worldObject.GeometryAssetId == Guid.Empty)
            {
                return;
            }

            if ((worldObject.GeometryType & 0x3F) == 5)
            {
                var desiredLod = WorldMeshBuilder.SelectMeshLod(worldObject, RenderCamera.Capture().Position);
                if (desiredLod != worldObject.GeometryLod)
                {
                    var current = RenderScene.Capture().Objects.FirstOrDefault(item => item.Id == worldObject.Id);
                    if (current is null || current.GeometryAssetId != worldObject.GeometryAssetId)
                    {
                        return;
                    }

                    worldObject = current with { GeometryLod = desiredLod, Geometry = null };
                    RenderScene.AddOrUpdate(worldObject);
                }
            }

            var generation = RenderScene.Capture().Generation;
            _ = LoadRenderGeometryAsync(client, worldObject, generation, _sessionLifetime.Token);
        }

        private void RefreshRenderObjectLods()
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            var cameraPosition = RenderCamera.Capture().Position;
            foreach (var worldObject in RenderScene.Capture().Objects)
            {
                if ((worldObject.GeometryType & 0x3F) == 5
                    && WorldMeshBuilder.SelectMeshLod(worldObject, cameraPosition) != worldObject.GeometryLod)
                {
                    QueueRenderGeometry(client, worldObject);
                }
            }
        }

        private async Task LoadRenderGeometryAsync(
            SecondLifeClient client,
            WorldSceneObject worldObject,
            long generation,
            CancellationToken cancellationToken)
        {
            try
            {
                var geometry = await _worldGeometryAssets.GetAsync(
                    client,
                    worldObject.GeometryAssetId,
                    worldObject.GeometryType,
                    cancellationToken,
                    worldObject.GeometryLod).ConfigureAwait(false);
                if (geometry is not null
                    && cancellationToken.IsCancellationRequested == false
                    && RenderScene.ApplyGeometry(
                        worldObject.Id,
                        worldObject.GeometryAssetId,
                        geometry,
                        worldObject.GeometryLod,
                        generation) == true)
                {
                    var updated = RenderScene.Capture().Objects.FirstOrDefault(item => item.Id == worldObject.Id);
                    if (updated is not null)
                    {
                        QueueRenderTextures(client, updated.FaceMaterials);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested == true)
            {
            }
        }

        private void QueueRenderTexture(SecondLifeClient client, Guid textureId)
        {
            if (textureId == Guid.Empty)
            {
                return;
            }

            var generation = RenderScene.Capture().Generation;
            _ = LoadRenderTextureAsync(client, textureId, generation, _sessionLifetime.Token);
        }

        private async Task LoadRenderTextureAsync(SecondLifeClient client, Guid textureId, long generation, CancellationToken cancellationToken)
        {
            var texture = await _worldTextureAssets.GetAsync(client, textureId, cancellationToken).ConfigureAwait(false);
            if (texture is not null && cancellationToken.IsCancellationRequested == false)
            {
                RenderScene.ApplyTexture(generation, texture);
            }
        }

        private async Task LoadRenderMaterialAsync(SecondLifeClient client, Guid objectId, Guid materialId, CancellationToken cancellationToken)
        {
            var legacy = await _worldMaterialAssets.GetAsync(client, materialId, cancellationToken).ConfigureAwait(false);
            if (legacy is null || cancellationToken.IsCancellationRequested == true)
            {
                return;
            }

            var current = RenderScene.Capture().Objects.FirstOrDefault(worldObject => worldObject.Id == objectId);
            if (current is null)
            {
                return;
            }

            var changed = false;
            var materials = current.FaceMaterials
                .Select(material =>
                {
                    if (material.LegacyMaterialId != materialId)
                    {
                        return material;
                    }

                    changed = true;
                    return ApplyLegacyMaterial(material, legacy);
                })
                .ToArray();
            if (changed == true && RenderScene.ApplyFaceMaterials(objectId, current.FaceMaterials, materials) == true)
            {
                QueueRenderTexture(client, legacy.NormalMap);
                QueueRenderTexture(client, legacy.SpecularMap);
            }
        }

        private void RefreshTerrainMaterial(SecondLifeClient client)
        {
            var handshake = client.Regions.Handshake;
            if (handshake is null)
            {
                return;
            }

            var features = client.Features.Current;
            var material = new WorldTerrainMaterial(
                handshake.TerrainTextureIds.Skip(4).Take(4).ToArray(),
                handshake.TerrainHeightStarts,
                handshake.TerrainHeightRanges)
            {
                PbrAdvertised = features?.PbrTerrainEnabled == true,
                PbrTransformsAdvertised = features?.PbrTerrainTransformsEnabled == true,
            };
            RenderScene.SetTerrainMaterial(material);
            foreach (var textureId in material.LegacyTextureIds)
            {
                QueueRenderTexture(client, textureId);
            }
        }

        private void HandleTerrainPatch(TerrainPatchReceivedEvent patch)
        {
            const byte LandLayer = 0x4C;
            const byte LandExtendedLayer = 0x4D;
            var location = _session.Client?.Avatar.Location;
            if (location is null
                || patch.RegionHandle != location.RegionHandle
                || patch.LayerType is not (LandLayer or LandExtendedLayer))
            {
                return;
            }

            RenderScene.AddOrUpdate(new WorldTerrainPatch(
                patch.PatchX,
                patch.PatchY,
                patch.Size,
                patch.Heights));
        }

        private static WorldSceneObject? ToRenderObject(WorldObjectSnapshot worldObject, ObjectMaterialOverrideEvent? materialOverride)
        {
            if (worldObject.Pcode is not (9 or 47 or 95 or 111 or 255)
                || worldObject.Position is not { } position
                || worldObject.Scale is not { } scale)
            {
                return null;
            }

            var rotation = worldObject.Rotation ?? Quaternion.Identity;
            var shape = worldObject.Pcode switch
            {
                47 => WorldPrimitiveShape.Avatar,
                95 => WorldPrimitiveShape.Grass,
                111 or 255 => WorldPrimitiveShape.Tree,
                _ => worldObject.Kind switch
                {
                    PrimitiveKind.Cylinder or PrimitiveKind.CylinderHemi or PrimitiveKind.Cone or PrimitiveKind.ConeHemi => WorldPrimitiveShape.Cylinder,
                    PrimitiveKind.Sphere or PrimitiveKind.SphereHemi => WorldPrimitiveShape.Sphere,
                    _ => WorldPrimitiveShape.Box,
                },
            };
            var color = worldObject.Material switch
            {
                ObjectMaterial.Metal => new Vector4(0.52f, 0.57f, 0.62f, 1),
                ObjectMaterial.Wood => new Vector4(0.55f, 0.38f, 0.2f, 1),
                ObjectMaterial.Glass => new Vector4(0.45f, 0.65f, 0.72f, 1),
                ObjectMaterial.Rubber => new Vector4(0.25f, 0.25f, 0.28f, 1),
                ObjectMaterial.Light => new Vector4(0.9f, 0.78f, 0.35f, 1),
                _ => new Vector4(0.62f, 0.58f, 0.52f, 1),
            };

            var sculpt = worldObject.ExtraParams?.Sculpt;
            return new WorldSceneObject(
                worldObject.Id,
                worldObject.LocalId,
                worldObject.ParentLocalId,
                position,
                rotation,
                scale,
                shape,
                color)
            {
                Parameters = ToRenderParameters(worldObject.Shape),
                Variant = worldObject.GenericData.Span.Length > 0 ? worldObject.GenericData.Span[0] : (byte)0,
                GeometryAssetId = sculpt?.TextureId ?? Guid.Empty,
                GeometryType = sculpt?.SculptType ?? 0,
                FaceMaterials = DecodeFaceMaterials(worldObject, color, materialOverride),
            };
        }

        private static IReadOnlyList<WorldSurfaceMaterial> DecodeFaceMaterials(
            WorldObjectSnapshot worldObject,
            Vector4 fallbackColor,
            ObjectMaterialOverrideEvent? materialOverride)
        {
            IReadOnlyList<WorldSurfaceMaterial> materials;
            var textureEntry = worldObject.TextureEntry;
            if (textureEntry is null || textureEntry.Length == 0)
            {
                materials = [new WorldSurfaceMaterial { Color = fallbackColor }];
            }
            else
            {
                try
                {
                    var propertyFaceCount = worldObject.Properties is null
                        ? 0
                        : worldObject.Properties.TextureIds.Count;
                    var faceCount = ObjectSurfaceCodec.MaximumFaceCount;
                    if (propertyFaceCount > 0 && propertyFaceCount <= ObjectSurfaceCodec.MaximumFaceCount)
                    {
                        faceCount = propertyFaceCount;
                    }

                    materials = ObjectSurfaceCodec
                        .DecodeTextureEntry(textureEntry, faceCount)
                        .Select(ToWorldMaterial)
                        .ToArray();
                }
                catch (ObjectException)
                {
                    materials = [new WorldSurfaceMaterial { Color = fallbackColor }];
                }
            }

            if (materialOverride is null)
            {
                return materials;
            }

            var merged = materials.ToArray();
            foreach (var faceOverride in materialOverride.Faces)
            {
                if (faceOverride.Face < 0 || faceOverride.Face >= merged.Length)
                {
                    continue;
                }

                merged[faceOverride.Face] = ApplyPbrOverride(merged[faceOverride.Face], faceOverride);
            }

            return merged;
        }

        private static WorldSurfaceMaterial ToWorldMaterial(ObjectSurfaceFace face)
        {
            var alphaMode = face.Alpha < byte.MaxValue ? WorldAlphaMode.Blend : WorldAlphaMode.Opaque;
            return new WorldSurfaceMaterial
            {
                TextureId = face.TextureId,
                Color = new Vector4(face.Red, face.Green, face.Blue, face.Alpha) / byte.MaxValue,
                TextureScale = new Vector2(face.ScaleS, face.ScaleT),
                TextureOffset = new Vector2(face.OffsetS, face.OffsetT) / short.MaxValue,
                TextureRotation = face.Rotation * MathF.PI / short.MaxValue,
                Fullbright = face.Fullbright,
                Glow = face.Glow / (float)byte.MaxValue,
                Shiny = face.Shiny,
                Bump = face.Bumpmap,
                LegacyMaterialId = face.MaterialId,
                AlphaMode = alphaMode,
            };
        }

        private static WorldSurfaceMaterial ApplyLegacyMaterial(WorldSurfaceMaterial material, LegacyMaterial legacy)
        {
            var alphaMode = legacy.DiffuseAlphaMode switch
            {
                1 => WorldAlphaMode.Blend,
                2 => WorldAlphaMode.Mask,
                _ => material.AlphaMode,
            };
            return material with
            {
                NormalTextureId = legacy.NormalMap,
                SpecularTextureId = legacy.SpecularMap,
                SpecularColor = new Vector3(legacy.SpecularRed, legacy.SpecularGreen, legacy.SpecularBlue) / byte.MaxValue,
                SpecularStrength = Math.Clamp(legacy.SpecularExponent / 255f + legacy.EnvironmentIntensity / 255f, 0, 1),
                AlphaMode = alphaMode,
                AlphaCutoff = legacy.AlphaMaskCutoff / 255f,
            };
        }

        private static WorldSurfaceMaterial ApplyPbrOverride(WorldSurfaceMaterial material, ObjectMaterialFaceOverride faceOverride)
        {
            var textures = faceOverride.Textures;
            var baseColor = faceOverride.BaseColor;
            var emissive = faceOverride.EmissiveColor;
            var alphaMode = faceOverride.AlphaMode switch
            {
                1 => WorldAlphaMode.Mask,
                2 => WorldAlphaMode.Blend,
                _ => material.AlphaMode,
            };
            var baseTransform = faceOverride.TextureTransforms.Count > 0
                ? faceOverride.TextureTransforms[0]
                : null;
            var textureScale = baseTransform?.Scale.Count >= 2
                ? new Vector2((float)baseTransform.Scale[0], (float)baseTransform.Scale[1])
                : material.TextureScale;
            var textureOffset = baseTransform?.Offset.Count >= 2
                ? new Vector2((float)baseTransform.Offset[0], (float)baseTransform.Offset[1])
                : material.TextureOffset;
            return material with
            {
                TextureId = textures.Count > 0 && textures[0] != Guid.Empty ? textures[0] : material.TextureId,
                NormalTextureId = textures.Count > 1 ? textures[1] : material.NormalTextureId,
                PbrMetallicRoughnessTextureId = textures.Count > 2 ? textures[2] : material.PbrMetallicRoughnessTextureId,
                PbrEmissiveTextureId = textures.Count > 3 ? textures[3] : material.PbrEmissiveTextureId,
                TextureScale = textureScale,
                TextureOffset = textureOffset,
                TextureRotation = (float)(baseTransform?.Rotation ?? material.TextureRotation),
                Color = baseColor.Count >= 4
                    ? new Vector4((float)baseColor[0], (float)baseColor[1], (float)baseColor[2], (float)baseColor[3])
                    : material.Color,
                EmissiveColor = emissive.Count >= 3
                    ? new Vector3((float)emissive[0], (float)emissive[1], (float)emissive[2])
                    : material.EmissiveColor,
                Metallic = (float)Math.Clamp(faceOverride.MetallicFactor ?? material.Metallic, 0, 1),
                Roughness = (float)Math.Clamp(faceOverride.RoughnessFactor ?? material.Roughness, 0, 1),
                AlphaMode = alphaMode,
                AlphaCutoff = (float)Math.Clamp(faceOverride.AlphaCutoff ?? material.AlphaCutoff, 0, 1),
                DoubleSided = faceOverride.DoubleSided ?? material.DoubleSided,
            };
        }

        private static WorldPrimitiveParameters ToRenderParameters(ObjectShapeParameters? shape)
        {
            if (shape is null)
            {
                return new WorldPrimitiveParameters();
            }

            return new WorldPrimitiveParameters
            {
                PathCurve = shape.PathCurve,
                ProfileCurve = shape.ProfileCurve,
                PathBegin = shape.PathBegin,
                PathEnd = shape.PathEnd,
                PathScaleX = shape.PathScaleX,
                PathScaleY = shape.PathScaleY,
                PathShearX = shape.PathShearX,
                PathShearY = shape.PathShearY,
                PathTwist = shape.PathTwist,
                PathTwistBegin = shape.PathTwistBegin,
                PathRadiusOffset = shape.PathRadiusOffset,
                PathTaperX = shape.PathTaperX,
                PathTaperY = shape.PathTaperY,
                PathRevolutions = shape.PathRevolutions,
                PathSkew = shape.PathSkew,
                ProfileBegin = shape.ProfileBegin,
                ProfileEnd = shape.ProfileEnd,
                ProfileHollow = shape.ProfileHollow,
            };
        }
    }
}
