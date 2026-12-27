using System.Numerics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Keeps textures as "Stretch textures" says when objects are resized.</summary>
    public sealed partial class MainViewModel
    {
        private const int PbrTextureSlots = 4;

        private Task _textureFit = Task.CompletedTask;

        private readonly record struct Resized(Guid Id, Vector3 Before, Vector3 After);

        /// <summary>A linkset grows with its root, so all its parts count.</summary>
        private static IEnumerable<WorldObjectSnapshot> WithLinkedParts(WorldObjectSnapshot target, IReadOnlyList<WorldObjectSnapshot> observed)
        {
            return target.ParentLocalId != 0
                ? [target]
                : observed.Where(part => part.ParentLocalId == target.LocalId && part.RegionHandle == target.RegionHandle && part.Scale is not null).Prepend(target);
        }

        private static Resized[] ResizedBy(IEnumerable<ObjectBatchTransform> roots, IEnumerable<PartTransformTarget> parts, Dictionary<Guid, WorldObjectSnapshot> before)
        {
            return [.. roots.Select(static row => (Id: row.ObjectId, row.Transform.Scale))
                .Concat(parts.Select(static row => (row.Id, row.Scale)))
                .Where(row => row.Scale is not null && before[row.Id].Scale is not null)
                .Select(row => new Resized(row.Id, before[row.Id].Scale!.Value, row.Scale!.Value))];
        }

        /// <summary>One resize after the other: the repeats of the next one start from those of the last.</summary>
        private void FitTextures(IReadOnlyList<Resized> parts)
        {
            var stretch = StretchTextures;
            var changed = parts.Where(part => part.Before != part.After && MayNeedFit(part.Id, stretch)).ToArray();
            if (changed.Length > 0)
            {
                _textureFit = FitTexturesAfterAsync(_textureFit, changed, stretch);
            }
        }

        /// <summary>Most objects have no planar face; asking the region about each of them would take long.</summary>
        private bool MayNeedFit(Guid id, bool stretch)
        {
            return stretch == false
                || RenderScene.TryGetObject(id, out var part) == false
                || part is null
                || part.FaceMaterials.Any(static face => face.PlanarMapping);
        }

        private async Task FitTexturesAfterAsync(Task earlier, IReadOnlyList<Resized> parts, bool stretch)
        {
            await earlier.ConfigureAwait(true);
            if (_session.Client is not { } client)
            {
                return;
            }

            var faces = 0;
            string? error = null;
            foreach (var part in parts)
            {
                try
                {
                    faces += await FitPartAsync(client, part, stretch, _sessionLifetime.Token).ConfigureAwait(true);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception exception)
                {
                    error ??= ErrorText.Describe(exception);
                }
            }

            DiagnosticsHub.Record("texture-fit", "Textures fitted to a new size.", new { stretch, parts = parts.Count, faces, error });
            if (error is not null)
            {
                Announcer.Announce($"The textures could not follow the new size. {error}", AnnouncementPriority.Polite);
            }
        }

        private async Task<int> FitPartAsync(SecondLifeClient client, Resized part, bool stretch, CancellationToken token)
        {
            var surfaces = await client.Objects.GetSurfaceFacesAsync(part.Id, token).ConfigureAwait(true);
            var next = surfaces.ToArray();
            var ratios = new Dictionary<int, Vector2>();
            for (var face = 0; face < next.Length; face++)
            {
                if (TextureFit.Ratio(face, next[face].TexGen, part.Before, part.After, stretch) is { } ratio)
                {
                    ratios[face] = ratio;
                    next[face] = TextureFit.Fit(next[face], ratio);
                }
            }

            if (ratios.Count == 0)
            {
                return 0;
            }

            await client.Objects.SetSurfaceFacesAsync(part.Id, next, token).ConfigureAwait(true);
            var maps = await ReadMapsAsync(client, part.Id, ratios.Keys.Select(face => surfaces[face].MaterialId), token).ConfigureAwait(true);
            if (maps.Count > 0 && client.Objects.FindObserved(part.Id) is { } observed)
            {
                var updates = ratios
                    .Where(row => maps.ContainsKey(surfaces[row.Key].MaterialId))
                    .Select(row => new LegacyFaceMaterialUpdate(observed.LocalId, row.Key, TextureFit.Fit(maps[surfaces[row.Key].MaterialId], row.Value), observed.RegionHandle))
                    .ToArray();
                await client.Objects.SetLegacyFaceMaterialsAsync(updates, token).ConfigureAwait(true);
            }

            var changes = client.Objects.GetMaterialOverride(part.Id)?.Faces.ToDictionary(static row => row.Face);
            var pbr = client.Objects.GetPbrMaterialFaces(part.Id)
                .Where(row => ratios.ContainsKey(row.Face))
                .Select(row =>
                {
                    var own = changes?.GetValueOrDefault(row.Face);
                    var placements = Enumerable.Range(0, PbrTextureSlots)
                        .Select(slot => TextureFit.Fit(PbrFaceChanges.Placement(own, slot), ratios[row.Face]))
                        .ToArray();
                    return new ObjectMaterialFaceUpdate(part.Id, row.Face, PbrFaceChanges.Encode(own, placements));
                })
                .ToArray();
            if (pbr.Length > 0)
            {
                await client.Objects.SetMaterialOverridesAsync(pbr, token).ConfigureAwait(true);
            }

            return ratios.Count;
        }
    }
}
