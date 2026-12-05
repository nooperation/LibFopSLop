using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        private readonly Dictionary<ulong, string> _neighborRegionNames = [];
        private readonly Dictionary<ulong, IReadOnlyDictionary<Guid, CoarseAvatarLocation>> _coarseRegions = [];

        /// <summary>The current and connected neighbouring regions as 256-metre grid cells.</summary>
        public IReadOnlySet<(int X, int Y)> ConnectedRegionGrids
        {
            get
            {
                var grids = new HashSet<(int X, int Y)>();
                if (State != SessionState.Connected || _session.Client is not { } client)
                {
                    return grids;
                }

                try
                {
                    if (client.Regions.Current is { } current)
                    {
                        grids.Add(RegionDistance.GridFromHandle(current.Handle));
                    }

                    foreach (var handle in client.Regions.Neighbors)
                    {
                        grids.Add(RegionDistance.GridFromHandle(handle));
                    }
                }
                catch (InvalidOperationException)
                {
                }

                return grids;
            }
        }

        /// <summary>Explains whether Nearby includes residents from connected neighbouring regions.</summary>
        public string NearbyRegionsSummary
        {
            get
            {
                var handles = ConnectedNeighborHandles;
                if (handles.Count == 0)
                {
                    return "Showing people in this region only.";
                }

                var names = handles
                    .Select(NeighborRegionName)
                    .Where(name => name.Length > 0)
                    .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
                    .ToArray();
                var count = $"{handles.Count} connected nearby {(handles.Count == 1 ? "region" : "regions")}";
                return names.Length == 0
                    ? $"Including people from {count}."
                    : $"Including people from {count}: {string.Join(", ", names)}.";
            }
        }

        private IReadOnlyList<ulong> ConnectedNeighborHandles
        {
            get
            {
                if (State != SessionState.Connected || _session.Client is not { } client)
                {
                    return [];
                }

                try
                {
                    return client.Regions.Neighbors;
                }
                catch (InvalidOperationException)
                {
                    return [];
                }
            }
        }

        private string NeighborRegionName(ulong handle)
        {
            if (_neighborRegionNames.TryGetValue(handle, out var name) && string.IsNullOrWhiteSpace(name) == false)
            {
                return name;
            }

            var (x, y) = RegionDistance.GridFromHandle(handle);
            return $"Region {x}, {y}";
        }

        /// <summary>Returns a region label for avatars outside the current region, or an empty string for local ones.</summary>
        private string RegionNameForHandle(ulong handle, ulong currentRegion)
        {
            if (handle == 0 || handle == currentRegion)
            {
                return string.Empty;
            }

            return NeighborRegionName(handle);
        }

        private void HandleNeighborAnnounced(NeighborRegionAnnouncedEvent announced)
        {
            _neighborRegionNames.TryAdd(announced.RegionHandle, string.Empty);
            RefreshNeighborViews();
        }

        private void HandleNeighborReady(NeighborRegionReadyEvent ready)
        {
            _neighborRegionNames[ready.RegionHandle] = ready.RegionName;
            RefreshNeighborViews();
        }

        private void HandleNeighborClosed(NeighborRegionClosedEvent closed)
        {
            _neighborRegionNames.Remove(closed.RegionHandle);
            _coarseRegions.Remove(closed.RegionHandle);
            RemoveAvatarsFromRegion(closed.RegionHandle);
            _remoteMapDotsFetchedAt = default;
            RefreshNeighborViews();
            RequestRemoteMapDotsForLocalMap();
        }

        /// <summary>
        /// Child circuits publish coarse, named positions for everyone in their region. They are the
        /// live source for neighbouring residents because full avatar updates stay on the parent circuit.
        /// </summary>
        private void HandleCoarseLocations(CoarseLocationsUpdatedEvent updated)
        {
            var locations = updated.Locations;
            if (locations.RegionHandle == 0 || State != SessionState.Connected || _session.Client is not { } client)
            {
                return;
            }

            ulong currentRegion;
            try
            {
                currentRegion = client.Regions.Current?.Handle ?? 0;
            }
            catch (InvalidOperationException)
            {
                return;
            }

            if (currentRegion != 0 && locations.RegionHandle == currentRegion)
            {
                // The active region already has full avatar updates from its own circuit.
                return;
            }

            // Coarse updates arrive several times a second per child circuit. Store the latest
            // snapshot and let the two-second radar tick merge it instead of refreshing per packet.
            _coarseRegions[locations.RegionHandle] = locations.Avatars
                .Where(avatar => avatar.AgentId != Guid.Empty)
                .GroupBy(avatar => avatar.AgentId)
                .ToDictionary(group => group.Key, group => group.First());
        }

        private void RefreshNeighborViews()
        {
            OnPropertyChanged(nameof(NearbyRegionsSummary));
            RefreshRadar();
        }

        private void RemoveAvatarsFromRegion(ulong regionHandle)
        {
            foreach (var pair in _avatarPositions
                .Where(candidate => candidate.Value.RegionHandle == regionHandle)
                .ToArray())
            {
                _avatarPositions.Remove(pair.Key);
                if (_avatarMap.Remove(pair.Key, out var avatar))
                {
                    NearbyAvatars.Remove(avatar);
                    FilteredNearbyAvatars.Remove(avatar);
                }
            }

            NotifyRosterSummaries();
        }

        private void ClearNeighborRegionTracking()
        {
            _neighborRegionNames.Clear();
            _coarseRegions.Clear();
            OnPropertyChanged(nameof(NearbyRegionsSummary));
            OnPropertyChanged(nameof(ConnectedRegionGrids));
        }
    }
}
