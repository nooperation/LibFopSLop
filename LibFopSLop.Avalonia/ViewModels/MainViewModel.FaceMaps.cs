using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Normal map, specular map and transparency mode of faces (the Bumpiness and Shininess parts of LLPanelFace).</summary>
    public sealed partial class MainViewModel
    {
        private const int MapReadTries = 8;

        /// <summary>Null when the region did not answer.</summary>
        public async Task<FaceMaps?> LoadFaceMapsAsync(Guid objectId, ObjectSurfaceFace face)
        {
            if (_session.Client is not { } client)
            {
                return null;
            }

            try
            {
                var token = _sessionLifetime.Token;
                var maps = await ReadMapsAsync(client, objectId, [face.MaterialId], token).ConfigureAwait(true);
                return new FaceMaps(maps.GetValueOrDefault(face.MaterialId), await FacePictureHasAlphaAsync(client, face.TextureId, token).ConfigureAwait(true));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DiagnosticsHub.Record("face-maps", "The maps of a face could not be read.", new { face.MaterialId, error = exception.Message });
                return null;
            }
        }

        /// <summary>
        /// Puts the maps on one face, or on every face when <paramref name="face"/> is null, and waits until the region shows them.
        /// Every face keeps its own picture, so each decides for itself what its alpha mode can be.
        /// </summary>
        public Task<ObjectEditOutcome> ApplyFaceMapsAsync(Guid objectId, int? face, LegacyMaterial wanted) => EditPartsAsync("face-maps", [objectId], async (client, id, token) =>
        {
            var part = client.Objects.FindObserved(id) ?? throw new ObjectException("ObjectNotObserved", id);
            var surfaces = await client.Objects.GetSurfaceFacesAsync(id, token).ConfigureAwait(true);
            if (face >= surfaces.Count)
            {
                throw new InvalidOperationException($"This part has faces 0 to {surfaces.Count - 1}.");
            }

            var changed = surfaces.ToArray();
            var updates = new List<LegacyFaceMaterialUpdate>();
            for (var index = 0; index < changed.Length; index++)
            {
                if (face is not null && face != index)
                {
                    continue;
                }

                var material = FaceMaps.ToStore(wanted, await FacePictureHasAlphaAsync(client, surfaces[index].TextureId, token).ConfigureAwait(true));
                changed[index] = FaceMaps.Surface(surfaces[index], material);
                if (material is not null || surfaces[index].MaterialId != Guid.Empty)
                {
                    updates.Add(new LegacyFaceMaterialUpdate(part.LocalId, index, material, part.RegionHandle));
                }
            }

            if (updates.Count == 0)
            {
                return;
            }

            if (changed.SequenceEqual(surfaces) == false)
            {
                await client.Objects.SetSurfaceFacesAsync(id, changed, token).ConfigureAwait(true);
            }

            await client.Objects.SetLegacyFaceMaterialsAsync(updates, token).ConfigureAwait(true);
            for (var attempt = 0; attempt < MapReadTries; attempt++)
            {
                await Task.Delay(700, token).ConfigureAwait(true);
                var now = await client.Objects.GetSurfaceFacesAsync(id, token).ConfigureAwait(true);
                var stored = await ReadMapsAsync(client, id, updates.Select(update => now[update.Face].MaterialId), token).ConfigureAwait(true);
                if (updates.All(update => FaceMaps.IsSame(stored.GetValueOrDefault(now[update.Face].MaterialId), update.Material)))
                {
                    return;
                }
            }

            throw new InvalidOperationException("The region did not take the change.");
        });

        private async Task<bool> FacePictureHasAlphaAsync(SecondLifeClient client, Guid textureId, CancellationToken token)
        {
            return textureId != Guid.Empty
                && FaceMaps.HasAlphaChannel(await Textures.GetTextureBytesAsync(client, textureId, token).ConfigureAwait(true));
        }
    }
}
