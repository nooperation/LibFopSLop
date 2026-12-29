using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Statistics window support (SS1): gathers the counters one refresh reads, without scene walks.</summary>
    public sealed partial class MainViewModel
    {
        public event EventHandler? StatisticsRequested;

        public void RequestStatistics()
        {
            StatisticsRequested?.Invoke(this, EventArgs.Empty);
        }

        internal StatisticsInputs ReadStatisticsInputs(WorldViewport? viewport, FrameTimeStatistics frames, double elapsedSeconds)
        {
            var window = frames.ReadWindow();
            CircuitHealth? health = null;
            if (_session.Client is { } client)
            {
                try
                {
                    health = client.Diagnostics.GetCircuitHealth();
                }
                catch (InvalidOperationException)
                {
                }
            }

            var (triangles, occluded, textures, textureBytes) = viewport?.ReadStatistics() ?? default;
            return new StatisticsInputs(
                elapsedSeconds,
                window.MeanFrameMilliseconds,
                window.MeanJitterMilliseconds,
                frames,
                health,
                triangles,
                RenderScene.ObjectCount,
                _session.ObjectAdds,
                occluded,
                textures,
                textureBytes,
                WorldSurfaceMaterialInterner.Count,
                _lastSimStats);
        }
    }
}
