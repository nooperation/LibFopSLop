using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Drives the Beacons window categories: scans the observed object set once per world tick and
    /// publishes the beacons for the world view.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private WorldBeaconOptions _beaconOptions = new(
            Enabled: false,
            Physical: false,
            Scripted: false,
            ScriptedTouch: false,
            Sound: false,
            Particles: false,
            Media: false,
            WidthPixels: 1f);
        private bool _categoryBeaconsActive;
        private IReadOnlyList<WorldDebugBeacon> _lastCategoryBeacons = [];

        public WorldBeaconOptions BeaconOptions => _beaconOptions;

        /// <summary>The beacons produced by the last category scan, for diagnostics.</summary>
        public IReadOnlyList<WorldDebugBeacon> CategoryBeacons => _lastCategoryBeacons;

        public void SetBeaconOptions(WorldBeaconOptions options)
        {
            _beaconOptions = options with { WidthPixels = Math.Clamp(options.WidthPixels, 1f, 16f) };
            RefreshCategoryBeacons();
        }

        private void ClearCategoryBeacons()
        {
            if (_categoryBeaconsActive == false)
            {
                return;
            }

            _categoryBeaconsActive = false;
            _lastCategoryBeacons = [];
            CategoryBeaconsRequested?.Invoke(this, []);
        }

        private void RefreshCategoryBeacons()
        {
            var client = _session.Client;
            if (client is null
                || _beaconOptions.Enabled == false
                || _beaconOptions.AnyCategory == false)
            {
                ClearCategoryBeacons();
                return;
            }

            var beacons = WorldBeaconCategoryScanner.Scan(client.Objects.GetObserved(), _beaconOptions);
            _categoryBeaconsActive = beacons.Count > 0;
            _lastCategoryBeacons = beacons;
            CategoryBeaconsRequested?.Invoke(this, beacons);
        }
    }
}
