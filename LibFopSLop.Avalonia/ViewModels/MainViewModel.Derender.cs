using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        private static readonly HashSet<Guid> s_noDerenderedObjects = [];
        private readonly List<HiddenObject> _hiddenHere = [];
        private IReadOnlySet<Guid>? _derenderedObjects;

        /// <summary>
        /// Objects hidden client-side by the Derender context actions (each object and its observed linkset family). Bound
        /// to the viewport, which excludes them from the meshes, picking, lights and particles.
        /// </summary>
        public IReadOnlySet<Guid> DerenderedObjects => _derenderedObjects ??= CollectDerenderedObjects();

        /// <summary>Everything hidden now: until the region changes first, then what stays hidden.</summary>
        public IReadOnlyList<HiddenObject> HiddenObjects => [.. _hiddenHere, .. _settings.HiddenObjects];

        public event EventHandler? HiddenObjectsChanged;

        /// <summary>
        /// Hides the object and its observed linkset family. Pure client state: no simulator message is sent, matching
        /// alternate-viewer derender. <paramref name="always"/> keeps it hidden after a region change and a restart.
        /// </summary>
        public void DerenderObject(Guid objectId, bool always = false)
        {
            if (objectId == Guid.Empty)
            {
                return;
            }

            var parts = ResolveObservedObjectFamily(objectId).Append(objectId).Distinct().ToArray();
            var name = _session.Client?.Objects.GetObserved()
                .Where(entity => parts.Contains(entity.Id))
                .OrderByDescending(entity => entity.ParentLocalId == 0)
                .Select(entity => entity.Properties?.Name)
                .FirstOrDefault(text => string.IsNullOrWhiteSpace(text) == false);
            // Where it is may be hidden by @showloc, and the list is kept
            var hidden = new HiddenObject(objectId, name ?? "Object", RlvLocationText(RegionName), parts, always);
            _hiddenHere.RemoveAll(entry => parts.Contains(entry.Id));
            if (always)
            {
                _settings.HiddenObjects.RemoveAll(entry => parts.Contains(entry.Id));
                _settings.HiddenObjects.Add(hidden);
                _settings.Save();
            }
            else
            {
                _hiddenHere.Add(hidden);
            }

            NotifyDerenderedObjects();
        }

        /// <summary>Shows a hidden object again.</summary>
        public void ShowHiddenObject(Guid objectId)
        {
            var kept = _settings.HiddenObjects.RemoveAll(entry => entry.Id == objectId);
            if (kept > 0)
            {
                _settings.Save();
            }

            if (_hiddenHere.RemoveAll(entry => entry.Id == objectId) + kept > 0)
            {
                NotifyDerenderedObjects();
            }
        }

        /// <summary>Shows what was hidden for this region only; what the user chose to keep hidden stays so.</summary>
        public void ClearDerenderedObjects()
        {
            if (_hiddenHere.Count == 0)
            {
                return;
            }

            _hiddenHere.Clear();
            NotifyDerenderedObjects();
        }

        private void NotifyDerenderedObjects()
        {
            _derenderedObjects = null;
            // Hidden objects ask for no textures or meshes; shown ones ask again
            _renderObjectLodScanRequested = true;
            OnPropertyChanged(nameof(DerenderedObjects));
            HiddenObjectsChanged?.Invoke(this, EventArgs.Empty);
        }

        private HashSet<Guid> CollectDerenderedObjects()
        {
            return _hiddenHere.Count == 0 && _settings.HiddenObjects.Count == 0
                ? s_noDerenderedObjects
                : HiddenObjects.SelectMany(entry => entry.Parts).ToHashSet();
        }

        /// <summary>The object's name, if the grid has told it.</summary>
        public string? ObservedObjectName(Guid objectId)
        {
            var name = _session.Client?.Objects.TryGetObservedById(objectId, out var observed) == true ? observed.Properties?.Name : null;
            return string.IsNullOrWhiteSpace(name) == false ? name
                : _hoverFamilyCache.TryGetValue(objectId, out var family) && string.IsNullOrWhiteSpace(family.Name) == false ? family.Name
                : null;
        }

        /// <summary>Asks for the names of objects; the answers arrive later. False if nothing could be asked.</summary>
        public async Task<bool> AskForObjectNamesAsync(IReadOnlyList<Guid> objectIds)
        {
            if (_session.Client is not { } client)
            {
                return false;
            }

            try
            {
                // Asking the usual way would stop a moving object of one's own, so those are asked for like the tooltip does
                var moving = objectIds.Where(id => client.Objects.TryGetObservedById(id, out var observed) && observed.Flags.HasFlag(ObjectFlags.Physics)).ToHashSet();
                foreach (var id in moving.Take(20))
                {
                    RequestHoverFamily(id);
                }

                await client.Objects.RequestPropertiesAsync([.. objectIds.Where(id => moving.Contains(id) == false)], SessionToken).ConfigureAwait(true);
                return true;
            }
            catch (Exception exception) when (exception is GridException or InvalidOperationException or OperationCanceledException)
            {
                DiagnosticsHub.Record("heavy-objects", "Asking for names failed.", new { error = exception.Message });
                return false;
            }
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
