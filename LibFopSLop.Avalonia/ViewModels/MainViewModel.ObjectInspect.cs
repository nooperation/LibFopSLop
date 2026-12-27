using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One prim row of the object details list (LLFloaterInspect columns, and the link number).</summary>
    public sealed record ObjectInspectRow(
        Guid ObjectId,
        int LinkNumber,
        string Name,
        Guid OwnerId,
        string OwnerName,
        Guid CreatorId,
        string CreatorName,
        string CreationDate)
    {
        public override string ToString() => $"Link {LinkNumber}, {Name}, owner {OwnerName}, creator {CreatorName}, made {CreationDate}";
    }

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
            var children = new Dictionary<(ulong Region, uint Parent), List<WorldObjectSnapshot>>();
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

                    list.Add(snapshot);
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
                    foreach (var part in client.Objects.SortByLink(rootId, parts.OrderBy(static part => part.LocalId).Select(static part => part.Id).ToArray()))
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

        /// <summary>
        /// The properties of objects, which the simulator only sends for selected ones: what is not selected is selected for a moment.
        /// Objects that could not be read are missing.
        /// </summary>
        internal async Task<Dictionary<Guid, ObjectProperties>> ReadPropertiesAsync(SecondLifeClient client, IReadOnlyList<Guid> ids)
        {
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

            return properties;
        }

        public async Task<IReadOnlyList<ObjectInspectRow>> LoadObjectInspectRowsAsync(IReadOnlyList<Guid> rootIds, bool wholeLinksets = true)
        {
            if (Client is not { } client || rootIds.Count == 0)
            {
                return [];
            }

            var ids = wholeLinksets ? ExpandLinksetPrims(rootIds) : rootIds;
            var properties = await ReadPropertiesAsync(client, ids).ConfigureAwait(true);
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
            var links = LinkNumbersOf(ids);
            foreach (var id in ids)
            {
                var link = links.GetValueOrDefault(id);
                if (properties.TryGetValue(id, out var item) == false)
                {
                    rows.Add(new ObjectInspectRow(id, link, "(properties unavailable)", Guid.Empty, string.Empty, Guid.Empty, string.Empty, "Unknown"));
                    continue;
                }

                rows.Add(new ObjectInspectRow(
                    id,
                    link,
                    item.Name,
                    item.OwnerId,
                    RlvNameFor(item.OwnerId, NameOrId(names, item.OwnerId)),
                    item.CreatorId,
                    RlvCreatorName(item.CreatorId, item.OwnerId, NameOrId(names, item.CreatorId)),
                    FormatCreationDate(item.CreationDate)));
            }

            DiagnosticsHub.Record("object-inspect", "Object details loaded.", new
            {
                roots = rootIds.Count,
                prims = rows.Count,
                rows = rows.Take(8).Select(row => new { row.LinkNumber, row.Name, row.OwnerName, row.CreatorName, row.CreationDate }).ToArray(),
            });
            return rows;
        }

        /// <summary>What llGetLinkNumber gives: 0 for a prim on its own, else 1 for the root and so on.</summary>
        private Dictionary<Guid, int> LinkNumbersOf(IReadOnlyList<Guid> ids)
        {
            var numbers = new Dictionary<Guid, int>(ids.Count);
            foreach (var id in ids)
            {
                if (numbers.ContainsKey(id))
                {
                    continue;
                }

                var members = RenderScene.CollectLinksetInOrder(id);
                for (var index = 0; index < members.Length; index++)
                {
                    numbers[members[index]] = members.Length == 1 ? 0 : index + 1;
                }
            }

            return numbers;
        }

        /// <summary>
        /// Names parts one after the other (<see cref="PartNames"/>). Returns what to tell the user; stops at the first that is
        /// refused, because the rest of the object would be too.
        /// </summary>
        public async Task<string> RenamePartsAsync(IReadOnlyList<Guid> partIds, string pattern, IProgress<int>? progress = null)
        {
            if (Client is not { } client)
            {
                return "Sign in first.";
            }

            var renamed = 0;
            string? error = null;
            try
            {
                foreach (var id in partIds)
                {
                    progress?.Report(renamed);
                    await client.Objects.SetNameAsync(id, PartNames.For(pattern.Trim(), renamed + 1), _sessionLifetime.Token).ConfigureAwait(true);
                    renamed++;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                error = exception is ArgumentException ? "Object names have at most 63 characters and no line breaks or |." : ErrorText.Describe(exception);
            }

            DiagnosticsHub.Record("object-inspect", "Parts renamed.", new { renamed, of = partIds.Count, pattern, error });
            return error is null
                ? $"Renamed {renamed} part{(renamed == 1 ? string.Empty : "s")}."
                : $"Renamed {renamed} of {partIds.Count} parts. {error}";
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
                .ToString("G", System.Globalization.CultureInfo.CurrentCulture);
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
