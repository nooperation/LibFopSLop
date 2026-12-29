using System.Collections.Concurrent;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        // Generated standard-bump normal maps by synthetic id (15 at most), so a scene texture trim
        // re-applies them without fetching and regenerating.
        private readonly ConcurrentDictionary<Guid, WorldTextureAsset> _standardBumpNormalMaps = new();
        private readonly ConcurrentDictionary<Guid, byte> _standardBumpLoads = new();

        /// <summary>
        /// Fetches a standard bump code's grid texture through the normal texture pipeline (the official
        /// LLStandardBumpmap::addstandard fetches the std_bump.ini ids from the grid), generates its
        /// normal map and publishes it under the synthetic id the faces reference.
        /// </summary>
        private async Task LoadStandardBumpNormalMapAsync(SecondLifeClient client, Guid normalMapId, byte bump, CancellationToken cancellationToken)
        {
            if (_standardBumpNormalMaps.TryGetValue(normalMapId, out var generated))
            {
                RenderScene.ApplyTexture(generated);
                return;
            }

            if (_standardBumpLoads.TryAdd(normalMapId, 0) == false)
            {
                return;
            }

            try
            {
                var source = await _worldTextureAssets
                    .GetAsync(client, WorldStandardBumpMaps.SourceTextureId(bump), cancellationToken, prioritize: false)
                    .ConfigureAwait(false);
                if (source is null
                    || cancellationToken.IsCancellationRequested
                    || source.Rgba.Length < source.Width * source.Height * 4)
                {
                    return;
                }

                generated = await Task.Run(() => CreateStandardBumpNormalMap(normalMapId, source), cancellationToken).ConfigureAwait(false);
                _standardBumpNormalMaps[normalMapId] = generated;
                RenderScene.ApplyTexture(generated);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            finally
            {
                _standardBumpLoads.TryRemove(normalMapId, out _);
            }
        }

        internal static WorldTextureAsset CreateStandardBumpNormalMap(Guid normalMapId, WorldTextureAsset source)
        {
            // Data map: never BC-compressed (normal precision), mipmapped like the official
            // (generateNormalMapFromAlpha result uploaded with mips), retained like other local images.
            var pixels = WorldStandardBumpMaps.GenerateNormalMap(source.Width, source.Height, source.Rgba, source.HasAlpha);
            return new WorldTextureAsset(normalMapId, source.Width, source.Height, pixels, HasAlpha: false)
            {
                MipLevels = WorldTextureAssetService.BuildMipLevels(source.Width, source.Height, pixels),
                Retain = true,
            };
        }
    }
}
