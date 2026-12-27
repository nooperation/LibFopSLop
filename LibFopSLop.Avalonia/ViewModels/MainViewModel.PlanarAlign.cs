using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Lines up textures over the flat faces of an object, and loads the textures of an object again.</summary>
    public sealed partial class MainViewModel
    {
        private const byte PlanarMapping = 1;

        /// <summary>
        /// Continues the texture of one face over every other planar face of the whole object that looks the same way, normal
        /// and shine map included.
        /// </summary>
        /// <returns>What happened, for the status line.</returns>
        public async Task<string> AlignPlanarFacesAsync(Guid objectId, int face)
        {
            if (_session.Client is not { } client)
            {
                return "Not connected.";
            }

            if (FlatFacesOf(objectId).TryGetValue(face, out var pattern) == false)
            {
                return "This face is not flat, or its shape has not loaded yet.";
            }

            var changed = 0;
            var chosenPart = await client.Objects.GetSurfaceFacesAsync(objectId, _sessionLifetime.Token).ConfigureAwait(true);
            if (face >= chosenPart.Count || chosenPart[face].TexGen != PlanarMapping)
            {
                return "This face does not use planar mapping. Choose Planar, apply it, and do the same for the faces to line up.";
            }

            var chosen = chosenPart[face];
            var maps = await ReadMapsAsync(client, objectId, [chosen.MaterialId], _sessionLifetime.Token).ConfigureAwait(true);
            var chosenMaps = maps.GetValueOrDefault(chosen.MaterialId);
            var outcome = await EditPartsAsync("texture-align", RenderScene.CollectLinksetInOrder(objectId), async (_, id, token) =>
            {
                var flat = FlatFacesOf(id);
                var surfaces = await client.Objects.GetSurfaceFacesAsync(id, token).ConfigureAwait(true);
                var targets = Enumerable.Range(0, surfaces.Count)
                    .Where(index => (id == objectId && index == face) == false
                        && surfaces[index].TexGen == PlanarMapping
                        && flat.TryGetValue(index, out var other)
                        && PlanarAlign.LookTheSameWay(pattern, other))
                    .ToList();
                if (targets.Count == 0)
                {
                    return;
                }

                var next = surfaces.ToArray();
                foreach (var index in targets)
                {
                    next[index] = PlaceTexture(next[index], PlanarAlign.Continue(pattern, PlacementOf(chosen), flat[index]));
                }

                await client.Objects.SetSurfaceFacesAsync(id, next, token).ConfigureAwait(true);
                changed += targets.Count;
                if (chosenMaps is null)
                {
                    return;
                }

                var own = await ReadMapsAsync(client, id, targets.Select(index => surfaces[index].MaterialId), token).ConfigureAwait(true);
                var part = client.Objects.FindObserved(id) ?? throw new ObjectException("ObjectNotObserved", id);
                var updates = new List<LegacyFaceMaterialUpdate>();
                foreach (var index in targets)
                {
                    if (own.GetValueOrDefault(surfaces[index].MaterialId) is { } material
                        && PlaceMaps(material, chosenMaps, placement => PlanarAlign.Continue(pattern, placement, flat[index])) is var placed
                        && placed != material)
                    {
                        updates.Add(new LegacyFaceMaterialUpdate(part.LocalId, index, placed, part.RegionHandle));
                    }
                }

                if (updates.Count > 0)
                {
                    await client.Objects.SetLegacyFaceMaterialsAsync(updates, token).ConfigureAwait(true);
                }
            }).ConfigureAwait(true);

            var lined = changed == 1 ? "1 face was lined up" : $"{changed} faces were lined up";
            if (outcome.Error is { } error)
            {
                return changed == 0 ? error : $"{lined}. {error}";
            }

            return changed == 0 ? "No other flat face with planar mapping looks the same way." : $"{lined}.";
        }

        /// <summary>Loads every texture of a whole object from the grid again, for one that came broken or stayed blurred.</summary>
        public async Task ReloadObjectTexturesAsync(Guid objectId)
        {
            if (_session.Client is not { } client)
            {
                return;
            }

            var parts = new List<WorldSceneObject>();
            foreach (var id in RenderScene.CollectLinksetInOrder(objectId))
            {
                if (RenderScene.TryGetObject(id, out var part) && part is not null)
                {
                    parts.Add(part);
                }
            }

            if (parts.Count == 0)
            {
                return;
            }

            var textures = TexturesOf(parts);
            await client.ForgetAssetsAsync(ViewerAssetType.Texture, textures, _sessionLifetime.Token).ConfigureAwait(true);
            var forgotten = RestartTextures(client, parts, textures, alsoFromDisk: true);
            Announcer.Announce(textures.Count == 1 ? "Loading 1 texture again." : $"Loading {textures.Count} textures again.", AnnouncementPriority.Polite);
            DiagnosticsHub.Record("texture-reload", "Object textures restarted.", new { objectId, parts = parts.Count, textures, forgotten });
        }

        private Dictionary<int, PlanarFace> FlatFacesOf(Guid id)
        {
            return RenderScene.TryGetObject(id, out var part) && part is not null && RenderScene.TryGetRenderTransform(id, out var transform)
                ? PlanarAlign.FindFlatFaces(part, transform)
                : [];
        }

        private static TexturePlacement PlacementOf(ObjectSurfaceFace face)
        {
            return new TexturePlacement(
                face.ScaleS,
                face.ScaleT,
                SurfaceFields.Offset(face.OffsetS),
                SurfaceFields.Offset(face.OffsetT),
                float.DegreesToRadians(SurfaceFields.RotationDegrees(face.Rotation)));
        }

        private static ObjectSurfaceFace PlaceTexture(ObjectSurfaceFace face, TexturePlacement placement)
        {
            return face with
            {
                ScaleS = placement.ScaleS,
                ScaleT = placement.ScaleT,
                OffsetS = SurfaceFields.PackOffset(placement.OffsetS),
                OffsetT = SurfaceFields.PackOffset(placement.OffsetT),
                Rotation = SurfaceFields.PackRotation(float.RadiansToDegrees(placement.Rotation)),
            };
        }

        /// <summary>Only a map both faces have can go on from one to the other.</summary>
        private static LegacyMaterial PlaceMaps(LegacyMaterial material, LegacyMaterial chosen, Func<TexturePlacement, TexturePlacement> place)
        {
            if (material.NormalMap != Guid.Empty && chosen.NormalMap != Guid.Empty)
            {
                var normal = place(new TexturePlacement(chosen.NormalRepeatX, chosen.NormalRepeatY, chosen.NormalOffsetX, chosen.NormalOffsetY, chosen.NormalRotation));
                material = material with
                {
                    NormalRepeatX = normal.ScaleS,
                    NormalRepeatY = normal.ScaleT,
                    NormalOffsetX = normal.OffsetS,
                    NormalOffsetY = normal.OffsetT,
                    NormalRotation = normal.Rotation,
                };
            }

            if (material.SpecularMap != Guid.Empty && chosen.SpecularMap != Guid.Empty)
            {
                var shine = place(new TexturePlacement(chosen.SpecularRepeatX, chosen.SpecularRepeatY, chosen.SpecularOffsetX, chosen.SpecularOffsetY, chosen.SpecularRotation));
                material = material with
                {
                    SpecularRepeatX = shine.ScaleS,
                    SpecularRepeatY = shine.ScaleT,
                    SpecularOffsetX = shine.OffsetS,
                    SpecularOffsetY = shine.OffsetT,
                    SpecularRotation = shine.Rotation,
                };
            }

            return material;
        }
    }
}
