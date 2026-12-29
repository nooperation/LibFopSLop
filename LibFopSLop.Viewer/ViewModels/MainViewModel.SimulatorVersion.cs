using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Says when the region entered runs another simulator version than the one before; for scripters and testers.</summary>
    public sealed partial class MainViewModel
    {
        private string? _simulatorVersion;

        private void NoteSimulatorVersion()
        {
            string? version;
            try
            {
                version = _session.Client?.Regions.ChannelVersion;
            }
            catch (InvalidOperationException)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(version))
            {
                return;
            }

            var before = _simulatorVersion;
            _simulatorVersion = version;
            DiagnosticsHub.Record("simulator-version", "Simulator version of the region.", new { version, before });
            if (_settings.SimulatorVersionNotices && before is not null && before != version)
            {
                AddSystemMessage($"This region runs another simulator version: {version}. The last one ran {before}.", ChatMessageKind.System);
            }
        }
    }
}
