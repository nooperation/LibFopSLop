using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>The caches of a running viewer, for whichever app starts it.</summary>
    internal static class ViewerCaches
    {
        /// <summary>
        /// Registers the session-lifetime caches with the process memory budget (trimmed cheapest first under
        /// pressure; see <see cref="MemoryBudget"/>) and starts its 2 s sampler. The viewport's static cell
        /// cache registers itself.
        /// </summary>
        public static void Register(MainViewModel viewModel)
        {
            var budget = MemoryBudget.Shared;
            foreach (var cache in viewModel.Textures.TrimmableCaches)
            {
                budget.Register(cache);
            }

            budget.Register(viewModel.MapTiles.TrimmableCache);
            budget.Register(viewModel.WorldTextureAssets);
            budget.Register(viewModel.WorldGeometryAssets);
            budget.Register(viewModel.RenderScene);
            budget.Register(DecoderBufferTrim.Instance);
            budget.Register(MeshUploadBuffers.Instance);
            budget.Register(viewModel.SelfWearables);
            budget.Register(viewModel.Audio);
            budget.Start();
        }
    }
}
