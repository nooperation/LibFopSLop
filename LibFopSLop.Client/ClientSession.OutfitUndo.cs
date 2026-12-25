using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private const int MaxRememberedOutfits = 10;

        /// <summary>
        /// The region answers a change of outfit with attachments coming and going, and those edit the links as well. Within
        /// this time after a change they belong to it.
        /// </summary>
        private static readonly TimeSpan s_outfitChangeSettles = TimeSpan.FromSeconds(30);

        /// <summary>What was worn before each of the last changes, oldest first. Guarded by the outfit edit gate for writing.</summary>
        private readonly List<IReadOnlyList<OutfitEntry>> _outfitsBefore = [];
        private long _outfitChangedAt;

        public int RememberedOutfits
        {
            get
            {
                lock (_outfitsBefore)
                {
                    return _outfitsBefore.Count;
                }
            }
        }

        private void RememberOutfit(IReadOnlyList<OutfitEntry> before, bool followsRegion)
        {
            lock (_outfitsBefore)
            {
                if (followsRegion && _outfitChangedAt != 0 && _services.Time.GetElapsedTime(_outfitChangedAt) < s_outfitChangeSettles)
                {
                    return;
                }

                _outfitChangedAt = _services.Time.GetTimestamp();
                _outfitsBefore.Add(before);
                if (_outfitsBefore.Count > MaxRememberedOutfits)
                {
                    _outfitsBefore.RemoveAt(0);
                }
            }
        }

        /// <summary>
        /// Wears again what was worn before the last change. Things that are gone or in the Trash since then stay off. Null when
        /// nothing is remembered.
        /// </summary>
        public async Task<OutfitUndoResult?> UndoOutfitChangeAsync(CancellationToken token,
            Func<IReadOnlyList<OutfitEntry>, IReadOnlyList<OutfitEntry>, IReadOnlyList<OutfitEntry>>? filter = null)
        {
            // A change that is still being made counts as the last one
            await _outfitEditGate.WaitAsync(token).ConfigureAwait(false);
            _outfitEditGate.Release();
            while (true)
            {
                IReadOnlyList<OutfitEntry> before;
                lock (_outfitsBefore)
                {
                    if (_outfitsBefore.Count == 0)
                    {
                        return null;
                    }

                    before = _outfitsBefore[^1];
                }

                var missing = new List<string>();
                var result = await EditOutfitAsync(async (_, current, ct) =>
                {
                    missing.Clear();
                    var kept = await KeepAvailableAsync(before, current, missing, ct).ConfigureAwait(false);
                    var desired = OutfitComposition.Restore(current, kept);
                    return filter?.Invoke(current, desired) ?? desired;
                }, token, origin: OutfitEditOrigin.Undo).ConfigureAwait(false);

                lock (_outfitsBefore)
                {
                    _outfitsBefore.Remove(before);
                    _outfitChangedAt = _services.Time.GetTimestamp();
                }

                if (result.LinksChanged)
                {
                    return new OutfitUndoResult(result, missing);
                }

                // That state is what is worn now, so the change was taken back by hand: go one further
            }
        }

        private async Task<IReadOnlyList<OutfitEntry>> KeepAvailableAsync(IReadOnlyList<OutfitEntry> before, IReadOnlyList<OutfitEntry> current, List<string> missing, CancellationToken token)
        {
            var worn = current.Select(entry => (entry.TargetId, entry.IsFolder)).ToHashSet();
            var trash = _login?.Inventory?.Folders.FirstOrDefault(static folder => folder.PreferredType == TrashFolder)?.Id ?? Guid.Empty;
            var kept = new List<OutfitEntry>(before.Count);
            foreach (var entry in before)
            {
                if (worn.Contains((entry.TargetId, entry.IsFolder)) == false)
                {
                    Guid? parent;
                    try
                    {
                        parent = entry.IsFolder
                            ? (await FetchInventoryFolderAsync(entry.TargetId, InventorySource.Personal, token).ConfigureAwait(false)).Folder.ParentId
                            : (await FetchInventoryItemAsync(entry.TargetId, token).ConfigureAwait(false)).ParentId;
                    }
                    catch (GridException error) when (error.HttpStatus is 404 or 410)
                    {
                        parent = null;
                    }

                    if (parent is null || (parent == trash && trash != Guid.Empty))
                    {
                        if (entry.IsFolder == false)
                        {
                            missing.Add(entry.Name);
                        }

                        continue;
                    }
                }

                kept.Add(entry);
            }

            return kept;
        }

        private enum OutfitEditOrigin
        {
            /// <summary>Asked for here.</summary>
            Resident,

            /// <summary>An attachment came or went in the region.</summary>
            Region,
            Undo,
        }
    }
}
