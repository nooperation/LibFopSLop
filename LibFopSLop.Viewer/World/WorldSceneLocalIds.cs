namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Maps simulator local ids to scene-unique local ids. A simulator's local ids are only unique
    /// inside that simulator, while the render scene holds the agent's region and up to eight
    /// neighbours in one table keyed by local id. Without this mapping a neighbour's object replaces
    /// (or adopts the children of) an unrelated object that happens to share its number, which
    /// scatters linkset children and attachments across the scene.
    /// </summary>
    /// <remarks>
    /// Objects first seen in the agent's current region keep their simulator id whenever it is free,
    /// so diagnostics stay readable; everything else receives an id allocated downwards from
    /// <see cref="FirstSyntheticId"/>. A mapping never changes while its region is tracked, so an
    /// object keeps its scene id across updates and border crossings. Anything that talks to a
    /// simulator must use <see cref="WorldSceneObject.SimulatorLocalId"/>, never the scene id.
    /// </remarks>
    internal sealed class WorldSceneLocalIds
    {
        // The scene moves a preserved self avatar subtree to the very top of the range
        // (WorldScene.ClearPreservingSelfAvatar); stay below it.
        internal const uint FirstSyntheticId = uint.MaxValue - (1u << 20);

        private readonly Lock _gate = new();
        private readonly Dictionary<ulong, Dictionary<uint, uint>> _byRegion = [];
        private readonly HashSet<uint> _used = [];
        private uint _nextSynthetic = FirstSyntheticId;

        /// <summary>Returns the scene id for a simulator local id; zero (no parent) stays zero.</summary>
        public uint Map(ulong regionHandle, uint localId, ulong currentRegionHandle)
        {
            if (localId == 0)
            {
                return 0;
            }

            lock (_gate)
            {
                if (_byRegion.TryGetValue(regionHandle, out var region) == false)
                {
                    region = [];
                    _byRegion[regionHandle] = region;
                }

                if (region.TryGetValue(localId, out var sceneId) == true)
                {
                    return sceneId;
                }

                if (regionHandle == currentRegionHandle
                    && localId < FirstSyntheticId
                    && _used.Add(localId) == true)
                {
                    sceneId = localId;
                }
                else
                {
                    do
                    {
                        sceneId = _nextSynthetic--;
                        if (_nextSynthetic == 0)
                        {
                            _nextSynthetic = FirstSyntheticId;
                        }
                    }
                    while (_used.Add(sceneId) == false);
                }

                region[localId] = sceneId;
                return sceneId;
            }
        }

        /// <summary>
        /// <see cref="Map"/>, except that an unmapped simulator id adopts <paramref name="preferredSceneId"/> when that id
        /// is in use: an avatar that changed region keeps its scene id, so children that still name it stay attached.
        /// </summary>
        public uint MapPreferring(ulong regionHandle, uint localId, ulong currentRegionHandle, uint preferredSceneId)
        {
            if (localId == 0)
            {
                return 0;
            }

            if (preferredSceneId != 0)
            {
                lock (_gate)
                {
                    if (_byRegion.TryGetValue(regionHandle, out var region) == false)
                    {
                        region = [];
                        _byRegion[regionHandle] = region;
                    }

                    if (region.TryGetValue(localId, out var sceneId) == true)
                    {
                        return sceneId;
                    }

                    if (_used.Contains(preferredSceneId) == true)
                    {
                        region[localId] = preferredSceneId;
                        return preferredSceneId;
                    }
                }
            }

            return Map(regionHandle, localId, currentRegionHandle);
        }

        /// <summary>Returns the scene id only when the simulator id has already been mapped.</summary>
        public bool TryGet(ulong regionHandle, uint localId, out uint sceneId)
        {
            lock (_gate)
            {
                if (_byRegion.TryGetValue(regionHandle, out var region) == true
                    && region.TryGetValue(localId, out sceneId) == true)
                {
                    return true;
                }
            }

            sceneId = 0;
            return false;
        }

        /// <summary>
        /// Forgets every region except the kept ones. Call when the scene is cleared (a teleport or a new
        /// session); the dropped regions' objects are no longer in the scene, so their ids can be reused.
        /// </summary>
        public void RetainRegions(Func<ulong, bool> keep)
        {
            ArgumentNullException.ThrowIfNull(keep);
            lock (_gate)
            {
                List<ulong>? dropped = null;
                foreach (var pair in _byRegion)
                {
                    if (keep(pair.Key) == false)
                    {
                        (dropped ??= []).Add(pair.Key);
                    }
                }

                if (dropped is null)
                {
                    return;
                }

                foreach (var handle in dropped)
                {
                    foreach (var sceneId in _byRegion[handle].Values)
                    {
                        _used.Remove(sceneId);
                    }

                    _byRegion.Remove(handle);
                }

                // A kept region may share an id with a dropped one (MapPreferring); it stays in use.
                foreach (var region in _byRegion.Values)
                {
                    foreach (var sceneId in region.Values)
                    {
                        _used.Add(sceneId);
                    }
                }
            }
        }

        public int RegionCount
        {
            get
            {
                lock (_gate)
                {
                    return _byRegion.Count;
                }
            }
        }

        public int MappedCount
        {
            get
            {
                lock (_gate)
                {
                    return _used.Count;
                }
            }
        }
    }
}
