using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        /// <summary>
        /// True when the current region granted RetrieveNavMeshSrc, the official
        /// LLPathfindingManager::isPathfindingEnabledForRegion test (the capability URL exists).
        /// </summary>
        public bool IsPathfindingEnabled
        {
            get
            {
                try
                {
                    return _session.Client?.Capabilities.GetGranted()
                        .Contains("RetrieveNavMeshSrc", StringComparer.Ordinal) == true;
                }
                catch (InvalidOperationException)
                {
                    return false;
                }
            }
        }

        /// <summary>
        /// Pathfinding menu gates from LLSelectMgr::selectGetEditableLinksets and
        /// selectGetViewableCharacters. Our selection stores root/part objects rather than every linkset
        /// node, so the gate is evaluated per selected object; physics/temporary/character/volume-detect
        /// objects cannot be linksets, and a character selection needs the Character flag.
        /// </summary>
        public (bool Linksets, bool Characters) ResolvePathfindingSelectionState(IEnumerable<Guid> objectIds)
        {
            var client = _session.Client;
            if (client is null || IsPathfindingEnabled == false)
            {
                return (false, false);
            }

            var ids = objectIds.Where(id => id != Guid.Empty).Distinct().ToArray();
            if (ids.Length == 0)
            {
                return (false, false);
            }

            var regionHandle = client.Avatar.Location?.RegionHandle ?? 0;
            var observed = client.Objects.GetObserved().ToDictionary(snapshot => snapshot.Id);
            var isEstateManager = client.Parcels.IsEstateManager;
            var linksets = true;
            var characters = true;
            foreach (var id in ids)
            {
                if (observed.TryGetValue(id, out var snapshot) == false
                    || (regionHandle != 0 && snapshot.RegionHandle != regionHandle))
                {
                    linksets = false;
                    characters = false;
                    break;
                }

                if (snapshot.Flags.HasFlag(ObjectFlags.Character) == false)
                {
                    characters = false;
                }

                var editable = snapshot.Flags.HasFlag(ObjectFlags.Physics) == false
                    && snapshot.Flags.HasFlag(ObjectFlags.Temporary) == false
                    && snapshot.Flags.HasFlag(ObjectFlags.Character) == false
                    && snapshot.Flags.HasFlag(ObjectFlags.VolumeDetect) == false
                    && (isEstateManager
                        || snapshot.Flags.HasFlag(ObjectFlags.OwnedByYou)
                        || snapshot.Flags.HasFlag(ObjectFlags.CanMove));
                if (editable == false)
                {
                    linksets = false;
                }
            }

            return (linksets, characters);
        }

        public async Task<IReadOnlyList<PathfindingLinkset>> LoadPathfindingLinksetsAsync(CancellationToken cancellationToken)
        {
            var client = _session.Client
                ?? throw new InvalidOperationException("Not connected.");
            var linksets = await client.Features.GetPathfindingLinksetsAsync(cancellationToken).ConfigureAwait(true);
            DiagnosticsHub.Record("pathfinding", "Pathfinding linksets loaded.", new
            {
                count = linksets.Count,
            });
            return linksets;
        }

        public async Task<IReadOnlyList<PathfindingCharacter>> LoadPathfindingCharactersAsync(CancellationToken cancellationToken)
        {
            var client = _session.Client
                ?? throw new InvalidOperationException("Not connected.");
            var characters = await client.Features.GetPathfindingCharactersAsync(cancellationToken).ConfigureAwait(true);
            DiagnosticsHub.Record("pathfinding", "Pathfinding characters loaded.", new
            {
                count = characters.Count,
            });
            return characters;
        }
    }
}
