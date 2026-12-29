using System.Globalization;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One Parcel tab row (<c>panel_script_limits_region_memory.xml</c> columns).</summary>
    public sealed record ScriptInfoParcelRow(Guid ObjectId, int SizeKb, int Urls, string Name, string Owner, string Parcel, string Location, System.Numerics.Vector3? Position)
    {
        public override string ToString() => $"{Name}, {SizeKb} kb, {Urls} URLs, owner {Owner}, {Parcel}, {Location}";
    }

    /// <summary>One My avatar tab row (<c>panel_script_limits_my_avatar.xml</c> columns).</summary>
    public sealed record ScriptInfoAttachmentRow(Guid ObjectId, int SizeKb, int Urls, string Name, string Location)
    {
        public override string ToString() => $"{Name}, {SizeKb} kb, {Urls} URLs, {Location}";
    }

    /// <summary>A loaded Parcel tab: header lines plus rows.</summary>
    public sealed record ScriptInfoParcelView(string ParcelsListed, string MemoryUsed, string UrlsUsed, IReadOnlyList<ScriptInfoParcelRow> Rows);

    /// <summary>A loaded My avatar tab.</summary>
    public sealed record ScriptInfoAttachmentView(string MemoryUsed, string UrlsUsed, IReadOnlyList<ScriptInfoAttachmentRow> Rows);

    /// <summary>
    /// Script info (<c>LLFloaterScriptLimits</c>, llfloaterscriptlimits.cpp:396-640, and <c>LLFloaterMyScripts</c>,
    /// llfloatermyscripts.cpp:70-260): parcel script memory/URLs for the parcel the agent stands on and the agent's
    /// attachment scripts. Loads only on open or Refresh, never per frame.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private const int ScriptInfoKb = 1024;

        public event EventHandler? ScriptInfoRequested;

        public void RequestScriptInfo()
        {
            ScriptInfoRequested?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Loads the Parcel tab for the agent's parcel; owner names come from the document or the name caches.</summary>
        public async Task<ScriptInfoParcelView> LoadParcelScriptInfoAsync(CancellationToken token)
        {
            var client = _session.Client ?? throw new InvalidOperationException("Not connected.");
            var location = client.Avatar.Location ?? throw new InvalidOperationException("No Parcel Selected");
            var parcelId = await client.Parcels.GetParcelIdAsync(location.Position, token).ConfigureAwait(true);
            var resources = await client.Parcels.GetLandScriptResourcesAsync(parcelId, token).ConfigureAwait(true);

            var parcels = resources.Parcels ?? [];
            var agentIds = new HashSet<Guid>();
            var groupIds = new HashSet<Guid>();
            foreach (var parcel in parcels)
            {
                foreach (var item in parcel.Objects)
                {
                    if (item.OwnerName is null && item.OwnerId != Guid.Empty)
                    {
                        (item.GroupOwned ? groupIds : agentIds).Add(item.OwnerId);
                    }
                }
            }

            var names = agentIds.Count == 0
                ? new Dictionary<Guid, string>()
                : new Dictionary<Guid, string>(await ResolveResidentNamesAsync(agentIds, token).ConfigureAwait(true));
            if (groupIds.Count > 0)
            {
                try
                {
                    foreach (var group in await client.Names.ResolveGroupNamesAsync(groupIds.ToArray(), token).ConfigureAwait(true))
                    {
                        names[group.GroupId] = group.Name;
                    }
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    DiagnosticsHub.Record("script-info", "Group names unavailable.", new { error = error.GetType().Name, error.Message });
                }
            }

            var rows = new List<ScriptInfoParcelRow>();
            foreach (var parcel in parcels)
            {
                foreach (var item in parcel.Objects)
                {
                    var owner = item.OwnerName ?? names.GetValueOrDefault(item.OwnerId) ?? string.Empty;
                    owner = item.GroupOwned ? owner : RlvNameFor(item.OwnerId, owner);
                    var where = item.Location is { } p
                        ? string.Create(CultureInfo.InvariantCulture, $"<{p.X:0}, {p.Y:0}, {p.Z:0}>")
                        : string.Empty;
                    rows.Add(new ScriptInfoParcelRow(item.Id, (int)(item.MemoryBytes / ScriptInfoKb), item.UrlCount, item.Name, owner, parcel.Name, where, item.Location));
                }
            }

            var view = new ScriptInfoParcelView(
                resources.Parcels is null ? string.Empty : $"Parcels Listed: {parcels.Count}",
                ScriptInfoMemoryText(resources.MemoryUsedBytes, resources.MemoryAvailableBytes),
                ScriptInfoUrlText(resources.UrlsUsed, resources.UrlsAvailable),
                rows);
            DiagnosticsHub.Record("script-info", "Parcel script info loaded.", new
            {
                parcelId,
                parcels = parcels.Count,
                objects = rows.Count,
                view.MemoryUsed,
                view.UrlsUsed,
            });
            return view;
        }

        /// <summary>Loads the My avatar tab from AttachmentResources.</summary>
        public async Task<ScriptInfoAttachmentView> LoadMyScriptInfoAsync(CancellationToken token)
        {
            var client = _session.Client ?? throw new InvalidOperationException("Not connected.");
            var result = await client.Appearance.GetAttachmentResourcesAsync(token).ConfigureAwait(true);
            var rows = new List<ScriptInfoAttachmentRow>();
            foreach (var attachment in result.Attachments)
            {
                foreach (var item in attachment.Objects)
                {
                    rows.Add(new ScriptInfoAttachmentRow(item.Id, (int)(item.MemoryBytes / ScriptInfoKb), item.UrlCount, item.Name, AttachmentLocationNames.Describe(attachment.Location)));
                }
            }

            var summary = result.Summary;
            var view = new ScriptInfoAttachmentView(
                ScriptInfoMemoryText(summary?.MemoryUsedBytes, summary?.MemoryAvailableBytes),
                ScriptInfoUrlText(summary?.UrlsUsed, summary?.UrlsAvailable),
                rows);
            DiagnosticsHub.Record("script-info", "Attachment script info loaded.", new { objects = rows.Count, view.MemoryUsed, view.UrlsUsed });
            return view;
        }

        /// <summary>Highlight: a labelled beacon at the object's location (the official tracks it, showBeacon :791-812).</summary>
        public void HighlightScriptInfoObject(ScriptInfoParcelRow row)
        {
            if (row.Position is { } position)
            {
                RequestDebugBeacons([new World.WorldDebugBeacon { Position = position, ObjectId = row.ObjectId, Label = row.Name }]);
            }
        }

        /// <summary>ScriptLimitsMemoryUsed / ScriptLimitsMemoryUsedSimple (strings.xml), in kb.</summary>
        public static string ScriptInfoMemoryText(long? usedBytes, long? availableBytes)
        {
            if (usedBytes is not { } used || used < 0)
            {
                return string.Empty;
            }

            var usedKb = used / ScriptInfoKb;
            if (availableBytes is { } max && max > 0)
            {
                var maxKb = max / ScriptInfoKb;
                return string.Create(CultureInfo.InvariantCulture, $"Memory used: {usedKb} kb out of {maxKb} kb; {maxKb - usedKb} kb available");
            }

            return string.Create(CultureInfo.InvariantCulture, $"Memory used: {usedKb} kb");
        }

        /// <summary>ScriptLimitsURLsUsed / ScriptLimitsURLsUsedSimple.</summary>
        public static string ScriptInfoUrlText(int? used, int? available)
        {
            if (used is not { } count || count < 0)
            {
                return string.Empty;
            }

            return available is { } max && max >= 0
                ? string.Create(CultureInfo.InvariantCulture, $"URLs used: {count} out of {max}; {max - count} available")
                : string.Create(CultureInfo.InvariantCulture, $"URLs used: {count}");
        }
    }
}
