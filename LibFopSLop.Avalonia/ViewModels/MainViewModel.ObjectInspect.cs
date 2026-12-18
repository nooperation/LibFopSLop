using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One prim row of the object details list (LLFloaterInspect columns).</summary>
    public sealed record ObjectInspectRow(
        Guid ObjectId,
        bool IsRoot,
        string Name,
        Guid OwnerId,
        string OwnerName,
        Guid CreatorId,
        string CreatorName,
        string CreationDate);

    /// <summary>
    /// Object details (<c>llfloaterinspect.cpp:193-311</c>): every prim of the selected linksets with name, owner,
    /// creator and creation date. Properties come from one batched ObjectSelect (254 per packet); prims that were not
    /// already explicitly selected are deselected again afterwards.
    /// </summary>
    public sealed partial class MainViewModel
    {
        public event EventHandler<IReadOnlyList<Guid>>? ObjectInspectRequested;

        public void RequestObjectInspect(IReadOnlyList<Guid> rootIds)
        {
            if (rootIds.Count > 0)
            {
                ObjectInspectRequested?.Invoke(this, rootIds);
            }
        }

        /// <summary>Expands roots to root-first linkset prims (seated avatars excluded) from the observed scene.</summary>
        public IReadOnlyList<Guid> ExpandLinksetPrims(IReadOnlyList<Guid> rootIds)
        {
            if (Client is not { } client || rootIds.Count == 0)
            {
                return rootIds;
            }

            var observed = client.Objects.GetObserved();
            var byId = new Dictionary<Guid, WorldObjectSnapshot>(observed.Count);
            var children = new Dictionary<(ulong Region, uint Parent), List<Guid>>();
            foreach (var snapshot in observed)
            {
                byId[snapshot.Id] = snapshot;
                if (snapshot.ParentLocalId != 0 && snapshot.Pcode != 47)
                {
                    var key = (snapshot.RegionHandle, snapshot.ParentLocalId);
                    if (children.TryGetValue(key, out var list) == false)
                    {
                        children[key] = list = [];
                    }

                    list.Add(snapshot.Id);
                }
            }

            var result = new List<Guid>(rootIds.Count * 4);
            var seen = new HashSet<Guid>();
            foreach (var rootId in rootIds)
            {
                if (seen.Add(rootId) == false)
                {
                    continue;
                }

                result.Add(rootId);
                if (byId.TryGetValue(rootId, out var root)
                    && children.TryGetValue((root.RegionHandle, root.LocalId), out var parts))
                {
                    foreach (var part in parts)
                    {
                        if (seen.Add(part))
                        {
                            result.Add(part);
                        }
                    }
                }
            }

            return result;
        }

        public async Task<IReadOnlyList<ObjectInspectRow>> LoadObjectInspectRowsAsync(IReadOnlyList<Guid> rootIds)
        {
            if (Client is not { } client || rootIds.Count == 0)
            {
                return [];
            }

            var ids = ExpandLinksetPrims(rootIds);
            var rootSet = rootIds.ToHashSet();
            var alreadySelected = client.Objects.SelectedIds.ToHashSet();
            var toSelect = ids.Where(id => alreadySelected.Contains(id) == false).ToArray();
            var properties = new Dictionary<Guid, ObjectProperties>(ids.Count);
            foreach (var snapshot in client.Objects.GetObserved())
            {
                if (snapshot.Properties is { } cached && alreadySelected.Contains(snapshot.Id))
                {
                    properties[snapshot.Id] = cached;
                }
            }

            if (toSelect.Length > 0)
            {
                try
                {
                    foreach (var received in await client.Objects.SelectAsync(toSelect, _sessionLifetime.Token).ConfigureAwait(true))
                    {
                        properties[received.Id] = received;
                    }
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    DiagnosticsHub.Record("object-inspect", "Object properties read failed.", new { error = error.Message, requested = toSelect.Length });
                }
                finally
                {
                    try
                    {
                        await client.Objects.DeselectAsync(toSelect, _sessionLifetime.Token).ConfigureAwait(true);
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        DiagnosticsHub.Record("object-inspect", "Object deselect failed.", new { error = error.Message });
                    }
                }
            }

            var people = properties.Values
                .SelectMany(item => new[] { item.OwnerId, item.CreatorId })
                .Where(id => id != Guid.Empty)
                .Distinct()
                .ToArray();
            IReadOnlyDictionary<Guid, string> names = new Dictionary<Guid, string>();
            if (people.Length > 0)
            {
                try
                {
                    names = await ResolveResidentNamesAsync(people, _sessionLifetime.Token).ConfigureAwait(true);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    DiagnosticsHub.Record("object-inspect", "Resident names unavailable.", new { error = error.Message });
                }
            }

            var rows = new List<ObjectInspectRow>(ids.Count);
            foreach (var id in ids)
            {
                if (properties.TryGetValue(id, out var item) == false)
                {
                    rows.Add(new ObjectInspectRow(id, rootSet.Contains(id), "(properties unavailable)", Guid.Empty, string.Empty, Guid.Empty, string.Empty, "Unknown"));
                    continue;
                }

                rows.Add(new ObjectInspectRow(
                    id,
                    rootSet.Contains(id),
                    item.Name,
                    item.OwnerId,
                    NameOrId(names, item.OwnerId),
                    item.CreatorId,
                    NameOrId(names, item.CreatorId),
                    FormatCreationDate(item.CreationDate)));
            }

            DiagnosticsHub.Record("object-inspect", "Object details loaded.", new
            {
                roots = rootIds.Count,
                prims = rows.Count,
                selected = toSelect.Length,
                rows = rows.Take(8).Select(row => new { row.Name, row.OwnerName, row.CreatorName, row.CreationDate }).ToArray(),
            });
            return rows;
        }

        /// <summary>
        /// LLFloaterInspect's date column: <c>mCreationDate</c> is microseconds since 1970 shown in local time; 0 is
        /// "Unknown".
        /// </summary>
        public static string FormatCreationDate(ulong microseconds)
        {
            if (microseconds == 0 || microseconds / 1_000_000 > 253_402_300_799UL)
            {
                return "Unknown";
            }

            return DateTimeOffset.FromUnixTimeSeconds((long)(microseconds / 1_000_000))
                .ToLocalTime()
                .ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string NameOrId(IReadOnlyDictionary<Guid, string> names, Guid id)
        {
            if (id == Guid.Empty)
            {
                return string.Empty;
            }

            return names.TryGetValue(id, out var name) && string.IsNullOrWhiteSpace(name) == false ? name : id.ToString("D");
        }
    }
}
