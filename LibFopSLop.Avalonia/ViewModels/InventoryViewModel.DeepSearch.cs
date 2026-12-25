using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// The searches of the Search tab that have to read the items: a phrase inside scripts and notecards, and landmarks
    /// whose region is gone. The rows come in as they are found; any other search ends it.
    /// </summary>
    public sealed partial class InventoryViewModel
    {
        private const int NotecardKind = 4;
        private const int ScriptKind = 5;
        private const int LandmarkKind = 10;
        private const int ReadersAtOnce = 6;
        private const uint CopyAndModify = 0x8000 | 0x4000;
        private const byte RegionDown = 254;

        private CancellationTokenSource? _deepSearch;
        private DeepSearchKind _trashableFinds;

        private enum DeepSearchKind
        {
            None,
            Text,
            Landmarks,
            Links,
            Folders,
        }

        public bool IsDeepSearching => _deepSearch is not null;

        /// <summary>Whether the rows lead nowhere, such as landmarks of regions that are gone, so that the button can throw them away together.</summary>
        public bool CanTrashFinds => _trashableFinds != DeepSearchKind.None && IsDeepSearching == false;

        public string TrashFindsText => _trashableFinds switch
        {
            DeepSearchKind.Links => "Remove the links whose original is gone…",
            DeepSearchKind.Folders => "Move the empty folders to Trash…",
            _ => "Move those that are gone to Trash…",
        };

        public void StopDeepSearch()
        {
            _deepSearch?.Cancel();
        }

        /// <summary>Finds the phrase of the search box in the text of scripts and notecards; the kind, age and Trash choices count.</summary>
        public async Task SearchInsideAsync()
        {
            var phrase = SearchText.Trim();
            if (phrase.Length < 2)
            {
                SearchStatus = "Type the words to look for first.";
                return;
            }

            var kind = SearchKindIndex == 0 ? 0 : SearchKindIndex + 1;
            var start = SearchStart();
            var search = new InventorySearch(string.Empty, 0, start);
            int[] kinds = kind is NotecardKind or ScriptKind ? [kind] : [ScriptKind, NotecardKind];
            await RunDeepSearchAsync(
                DeepSearchKind.Text,
                item => kinds.Any(one => InventorySearch.IsOfKind(item, one)) && search.Matches(item),
                async (client, item, token) =>
                    await ReadTextAsync(client, item, token).ConfigureAwait(true) is { } text ? TextMatch.Find(text, phrase)?.ToString() : null).ConfigureAwait(true);
        }

        /// <summary>
        /// Finds landmarks whose region the map no longer has, that is down now, or that the grid gives no answer for. Search
        /// words and age narrow it down.
        /// </summary>
        public async Task FindDeadLandmarksAsync()
        {
            var regions = new Dictionary<Guid, Task<string?>>();
            var search = new InventorySearch(SearchText, 0, SearchStart());
            await RunDeepSearchAsync(
                DeepSearchKind.Landmarks,
                item => InventorySearch.IsOfKind(item, LandmarkKind) && search.Matches(item),
                async (client, item, token) =>
                {
                    var asset = await client.Inventory.GetInventoryAssetAsync(item.Id, InventorySource.Personal, ViewerAssetType.Landmark, token).ConfigureAwait(true);
                    var landmark = LandmarkCodec.Decode(asset);
                    if (landmark.LocalPosition is null)
                    {
                        // The oldest form has a place on the grid instead of a region
                        return landmark.GlobalPosition is { } global
                            ? await DescribeRegionProblemAsync(client, RegionsClient.HandleFromGlobal(global.X, global.Y), token).ConfigureAwait(true)
                            : null;
                    }

                    if (regions.TryGetValue(landmark.RegionId, out var known) == false)
                    {
                        known = DescribeRegionProblemAsync(client, landmark.RegionId, token);
                        regions[landmark.RegionId] = known;
                    }

                    return await known.ConfigureAwait(true);
                }).ConfigureAwait(true);
        }

        /// <summary>Moves the landmarks of regions that are gone to Trash, or removes the links without an original, after a question. One that is only down stays.</summary>
        public async Task TrashFindsAsync()
        {
            var rows = SearchRows.Where(row => LeadsNowhere(row) && IsTrashTarget(row)).ToList();
            if (CanTrashFinds == false || rows.Count == 0)
            {
                return;
            }

            foreach (var row in await TrashAsync(rows).ConfigureAwait(true))
            {
                SearchRows.Remove(row);
                row.SearchNote = string.Empty;
            }

            if (SearchRows.Any(LeadsNowhere) == false)
            {
                _trashableFinds = DeepSearchKind.None;
            }

            RaiseDeepSearch();
        }

        private bool LeadsNowhere(InventoryTreeNodeViewModel row) =>
            row.SearchNote is GoneNote or NoOriginalNote || (row.IsFolder && _trashableFinds == DeepSearchKind.Folders);

        private const string GoneNote = "The region is gone.";

        private static async Task<string?> DescribeRegionProblemAsync(SecondLifeClient client, Guid regionId, CancellationToken token)
        {
            try
            {
                var handle = await client.Regions.GetHandleAsync(regionId, token).ConfigureAwait(true);
                DiagnosticsHub.Record("landmark-check", "Region of a landmark.", new { regionId, handle });
                return handle == 0 ? GoneNote : await DescribeRegionProblemAsync(client, handle, token).ConfigureAwait(true);
            }
            catch (RegionException exception) when (exception.Code == "RegionHandleTimeout")
            {
                // No proof: an answer can also get lost, so these are not offered for the Trash
                return "No answer about the region. It may be gone.";
            }
        }

        private static async Task<string?> DescribeRegionProblemAsync(SecondLifeClient client, ulong handle, CancellationToken token)
        {
            var region = await client.Map.GetRegionByHandleAsync(handle, token).ConfigureAwait(true);
            DiagnosticsHub.Record("landmark-check", "Map answer.", new { handle, region?.Name, region?.Access });
            return region switch
            {
                null or { Exists: false } => GoneNote,
                { Access: RegionDown } => $"{region.Name} is offline now.",
                _ => null,
            };
        }

        private async Task RunDeepSearchAsync(
            DeepSearchKind kind,
            Func<InventoryItem, bool> wanted,
            Func<SecondLifeClient, InventoryItem, CancellationToken, Task<string?>> examine)
        {
            var found = new List<(InventoryItem Item, InventoryTreeNodeViewModel Folder)>();
            var missing = 0;
            foreach (var root in Roots.Where(static root => root.Source == InventorySource.Personal))
            {
                SearchFolder(root, wanted, found, ref missing, []);
            }

            found.Sort(static (left, right) => (right.Item.CreatedAt ?? 0).CompareTo(left.Item.CreatedAt ?? 0));
            await RunDeepSearchAsync(
                kind,
                found,
                missing,
                (client, entry, token) => examine(client, entry.Item, token),
                entry => InventoryTreeNodeViewModel.ItemNode(this, entry.Item, entry.Folder.Source, isLink: false, Guid.Empty, entry.Folder)).ConfigureAwait(true);
        }

        private async Task RunDeepSearchAsync<T>(
            DeepSearchKind kind,
            List<T> found,
            int missing,
            Func<SecondLifeClient, T, CancellationToken, Task<string?>> examine,
            Func<T, InventoryTreeNodeViewModel> toRow)
        {
            if (_owner.Client is not { } client)
            {
                SearchStatus = "Sign in to Second Life first.";
                return;
            }

            ClearSearchRows();
            _showsSearch = false;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(_owner.SessionToken);
            _deepSearch = stop;
            RaiseDeepSearch();
            var queue = new Queue<T>(found);
            var done = 0;
            var unread = 0;
            var clock = System.Diagnostics.Stopwatch.StartNew();

            string Progress() => $"{(kind == DeepSearchKind.Text ? "Looked inside" : "Checked")} {done:N0} of {found.Count:N0} {(kind == DeepSearchKind.Links ? "links in doubt" : kind == DeepSearchKind.Folders ? "folders" : "items")}, found {SearchRows.Count:N0}"
                + (unread > 0 ? $", {unread:N0} could not be read" : string.Empty)
                + (missing > 0 ? $", {missing:N0} folders have not been read yet" : string.Empty);

            async Task ReadAsync()
            {
                while (stop.IsCancellationRequested == false && SearchRows.Count < MaximumSearchRows && queue.TryDequeue(out var next))
                {
                    try
                    {
                        if (await examine(client, next, stop.Token).ConfigureAwait(true) is { } note && stop.IsCancellationRequested == false)
                        {
                            var row = toRow(next);
                            row.SearchNote = note;
                            SearchRows.Add(row);
                        }
                    }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception exception)
                    {
                        // Such as a script that may not be copied or changed, whose text nobody but its maker sees
                        unread++;
                        DiagnosticsHub.Record("inventory-deep-search", "An item could not be read.", new { item = next?.ToString(), error = exception.Message });
                    }

                    done++;
                    if (stop.IsCancellationRequested == false)
                    {
                        SearchStatus = $"{Progress()}…";
                    }
                }
            }

            try
            {
                await Task.WhenAll(Enumerable.Range(0, ReadersAtOnce).Select(_ => ReadAsync())).ConfigureAwait(true);
            }
            finally
            {
                if (ReferenceEquals(_deepSearch, stop))
                {
                    _deepSearch = null;
                    _trashableFinds = SearchRows.Any(LeadsNowhere) || (kind == DeepSearchKind.Folders && SearchRows.Count > 0) ? kind : DeepSearchKind.None;
                    SearchStatus = $"{Progress()}{(done < found.Count ? ". Stopped" : string.Empty)}.";
                    _owner.Announcer.Announce(SearchStatus, AnnouncementPriority.Polite);
                    RaiseDeepSearch();
                }

                DiagnosticsHub.Record("inventory-deep-search", "Search ended.", new { kind = kind.ToString(), items = found.Count, done, unread, missing, rows = SearchRows.Count, seconds = Math.Round(clock.Elapsed.TotalSeconds, 1), stopped = stop.IsCancellationRequested });
            }
        }

        /// <summary>Clears the rows and ends a search that is reading items.</summary>
        private void ClearSearchRows()
        {
            _searchTimer.Stop();
            if (_deepSearch is { } running)
            {
                _deepSearch = null;
                running.Cancel();
            }

            _trashableFinds = DeepSearchKind.None;
            _copies.Clear();
            // A folder's row is the one of the tree and stays
            foreach (var folder in SearchRows.Where(static row => row.IsFolder))
            {
                folder.SearchNote = string.Empty;
            }

            SearchRows.Clear();
            RaiseDeepSearch();
        }

        private void RaiseDeepSearch()
        {
            OnPropertyChanged(nameof(IsDeepSearching));
            OnPropertyChanged(nameof(CanTrashFinds));
            OnPropertyChanged(nameof(TrashFindsText));
        }

        /// <returns>The text, or null for an item that was never saved.</returns>
        private async Task<string?> ReadTextAsync(SecondLifeClient client, InventoryItem item, CancellationToken token)
        {
            var assetId = item.AssetId ?? Guid.Empty;
            if (_owner.ItemTexts.Find(item.Id, assetId) is { } remembered)
            {
                return remembered;
            }

            string text;
            if (InventorySearch.IsOfKind(item, ScriptKind))
            {
                if (item.OwnerMask is { } mask && (mask & CopyAndModify) != CopyAndModify)
                {
                    throw new InvalidOperationException("The script may not be read.");
                }

                text = (await client.Inventory.GetScriptSourceAsync(item.Id, token).ConfigureAwait(true)).Source;
            }
            else if (item.AssetId == Guid.Empty)
            {
                return null;
            }
            else
            {
                var asset = await client.Inventory.GetInventoryAssetAsync(item.Id, InventorySource.Personal, ViewerAssetType.Notecard, token).ConfigureAwait(true);
                text = NotecardCodec.DecodeContents(asset).Text;
            }

            _owner.ItemTexts.Remember(item.Id, assetId, text);
            return text;
        }
    }
}
