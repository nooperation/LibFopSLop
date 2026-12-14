using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        private static readonly HashSet<Guid> s_noDerenderedObjects = [];
        private IReadOnlySet<Guid> _derenderedObjects = s_noDerenderedObjects;

        /// <summary>
        /// Objects hidden client-side by the Derender context action (the object and its observed
        /// linkset family). Bound to the viewport, which excludes them from the meshes, picking,
        /// lights and particles. Cleared when the region is replaced.
        /// </summary>
        public IReadOnlySet<Guid> DerenderedObjects => _derenderedObjects;

        /// <summary>
        /// Hides the object and its observed linkset family. Pure client state: no simulator message
        /// is sent, matching alternate-viewer derender, and the ids survive until cleared or the
        /// region is replaced.
        /// </summary>
        public void DerenderObject(Guid objectId)
        {
            if (objectId == Guid.Empty)
            {
                return;
            }

            var family = ResolveObservedObjectFamily(objectId);
            var next = new HashSet<Guid>(_derenderedObjects);
            next.UnionWith(family);
            next.Add(objectId);
            if (next.SetEquals(_derenderedObjects))
            {
                return;
            }

            _derenderedObjects = next;
            OnPropertyChanged(nameof(DerenderedObjects));
        }

        public void ClearDerenderedObjects()
        {
            if (_derenderedObjects.Count == 0)
            {
                return;
            }

            _derenderedObjects = s_noDerenderedObjects;
            OnPropertyChanged(nameof(DerenderedObjects));
        }

        /// <summary>
        /// Resolves the observed linkset family (root and all parts) around an object so Derender
        /// hides the whole linkset rather than leaving orphaned child prims.
        /// </summary>
        private IReadOnlyList<Guid> ResolveObservedObjectFamily(Guid objectId)
        {
            var observed = _session.Client?.Objects.GetObserved();
            if (observed is null || observed.Count == 0)
            {
                return [objectId];
            }

            var byLocalId = new Dictionary<(ulong Region, uint LocalId), WorldObjectSnapshot>();
            foreach (var candidate in observed)
            {
                if (candidate.LocalId != 0)
                {
                    byLocalId[(candidate.RegionHandle, candidate.LocalId)] = candidate;
                }
            }

            var entity = observed.FirstOrDefault(candidate => candidate.Id == objectId);
            if (entity is null)
            {
                return [objectId];
            }

            var root = ResolveRoot(entity, byLocalId);
            var family = new List<Guid>();
            foreach (var candidate in observed)
            {
                if (ResolveRoot(candidate, byLocalId).Id == root.Id)
                {
                    family.Add(candidate.Id);
                }
            }

            return family.Count == 0 ? [objectId] : family;
        }

        private static WorldObjectSnapshot ResolveRoot(
            WorldObjectSnapshot entity,
            IReadOnlyDictionary<(ulong Region, uint LocalId), WorldObjectSnapshot> byLocalId)
        {
            var current = entity;
            for (var depth = 0; depth < 64 && current.ParentLocalId != 0; depth++)
            {
                if (byLocalId.TryGetValue((current.RegionHandle, current.ParentLocalId), out var parent) == false)
                {
                    break;
                }

                current = parent;
            }

            return current;
        }
    }
}
