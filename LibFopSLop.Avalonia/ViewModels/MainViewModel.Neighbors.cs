using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        private readonly Dictionary<ulong, string> _neighborRegionNames = [];
        private readonly Dictionary<ulong, float> _neighborWaterHeights = [];
        private readonly Dictionary<ulong, IReadOnlyDictionary<Guid, CoarseAvatarLocation>> _coarseRegions = [];

        /// <summary>Water heights reported by child-region handshakes, keyed by region handle.</summary>
        public IReadOnlyDictionary<ulong, float> NeighborWaterHeights => new Dictionary<ulong, float>(_neighborWaterHeights);
        private readonly Dictionary<ulong, DateTimeOffset> _coarseRegionUpdatedAt = [];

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
                if (names.Length == 0 || (_rlv is { Enabled: true } rlv && rlv.Permissions.CanShowLoc() == false))
                {
                    // @showloc: neighbouring region names are hidden too (RlvUtil::filterLocation covers every region in view)
                    return $"Including people from {count}.";
                }

                return $"Including people from {count}: {string.Join(", ", names)}.";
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
            _neighborWaterHeights[ready.RegionHandle] = ready.WaterHeight;
            RefreshRenderWaterBodies();
            RefreshNeighborTerrainMaterial(ready.RegionHandle);
            // Each simulator owns its water body (LLViewerRegion::getWaterHeight); the renderer draws one
            // body per connected region, so a differing height is expected across some borders. Record it
            // so an unexpected border water seam can be checked against the reported heights.
            if (RenderScene.WaterHeight is { } agentWaterHeight
                && MathF.Abs(agentWaterHeight - ready.WaterHeight) > 0.01f)
            {
                DiagnosticsHub.Record("neighbor", "Neighbour region water height differs from the agent region.", new
                {
                    regionHandle = ready.RegionHandle,
                    neighbourWaterHeight = ready.WaterHeight,
                    agentWaterHeight,
                });
            }

            RefreshNeighborViews();
        }

        private void HandleNeighborClosed(NeighborRegionClosedEvent closed)
        {
            _neighborRegionNames.Remove(closed.RegionHandle);
            _neighborWaterHeights.Remove(closed.RegionHandle);
            _terrainMaterialsByRegion.Remove(closed.RegionHandle);
            RenderScene.RemoveRegionWind(closed.RegionHandle);
            RenderScene.SetTerrainMaterials(_terrainMaterialsByRegion);
            RefreshRenderWaterBodies();

            // Keep the last coarse snapshot for this tick. When the avatar crosses into this region,
            // the same handle is now the current region and its residents stay visible until the
            // root circuit's full avatar updates arrive. The radar prunes anything that is no longer
            // current or connected.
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
            _coarseRegionUpdatedAt[locations.RegionHandle] = DateTimeOffset.UtcNow;
        }

        private void RefreshNeighborViews()
        {
            OnPropertyChanged(nameof(NearbyRegionsSummary));
            RefreshRadar();
        }

        private void ClearNeighborRegionTracking()
        {
            _neighborRegionNames.Clear();
            _neighborWaterHeights.Clear();
            _terrainMaterialsByRegion.Clear();
            RenderScene.SetTerrainMaterials(_terrainMaterialsByRegion);
            _coarseRegions.Clear();
            _coarseRegionUpdatedAt.Clear();
            RefreshRenderWaterBodies();
            OnPropertyChanged(nameof(NearbyRegionsSummary));
            OnPropertyChanged(nameof(ConnectedRegionGrids));
        }
    }
}
