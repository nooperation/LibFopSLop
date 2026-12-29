using LibFopSLop.Avalonia.Services;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>A parcel in the list of the land that somebody owns.</summary>
    public sealed record LandHoldingRow(TeleportHistoryEntry Entry, string Place, string Area)
    {
        public string AccessibleName => $"{Entry.Title}, {Place}, {Area}";

        /// <summary>The row the official floater shows (llfloaterlandholdings.cpp:230-262); null for one without an owner.</summary>
        public static LandHoldingRow? From(SimPlaceRow place)
        {
            if (place.OwnerId == Guid.Empty)
            {
                return null;
            }

            var entry = new TeleportHistoryEntry(
                string.IsNullOrWhiteSpace(place.Name) ? "(unnamed parcel)" : place.Name,
                place.GlobalX,
                place.GlobalY,
                place.GlobalZ,
                default)
            {
                RegionName = place.SimName,
            };
            var local = entry.LocalPosition;
            return new LandHoldingRow(
                entry,
                $"{place.SimName} ({local.X:0}, {local.Y:0})",
                place.BillableArea == place.ActualArea ? $"{place.ActualArea:N0} m²" : $"{place.BillableArea:N0} / {place.ActualArea:N0} m²");
        }
    }

    /// <summary>The land a group owns and what its members give for it, in square metres.</summary>
    public sealed record GroupLand(IReadOnlyList<LandHoldingRow> Parcels, long Contributed, long InUse)
    {
        /// <summary>The row without an owner carries the contributions (LLPanelGroupLandMoney::impl::processGroupLand, llpanelgrouplandmoney.cpp:416-460).</summary>
        public static GroupLand From(IReadOnlyList<SimPlaceRow> places)
        {
            var total = places.FirstOrDefault(static place => place.OwnerId == Guid.Empty);
            var parcels = places.Where(static place => place.OwnerId != Guid.Empty).ToArray();
            return new GroupLand(
                parcels.Select(LandHoldingRow.From).OfType<LandHoldingRow>().OrderBy(static row => row.Entry.Title, StringComparer.CurrentCultureIgnoreCase).ToArray(),
                total?.ActualArea ?? 0,
                parcels.Length > 0 ? parcels.Sum(static place => (long)place.BillableArea) : total?.BillableArea ?? 0);
        }

        public string Summary
        {
            get
            {
                var parcels = Parcels.Count switch
                {
                    0 => "The group owns no land.",
                    1 => "1 parcel.",
                    _ => $"{Parcels.Count} parcels.",
                };
                var left = Contributed - InUse;
                return $"{parcels} The members give {Contributed:N0} m², {InUse:N0} m² of it in use, "
                    + (left < 0 ? $"which is {-left:N0} m² too little: they need to give more." : $"{left:N0} m² free.");
            }
        }
    }
}
