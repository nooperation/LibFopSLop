namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// The group tag an account wears by itself in a region, or on a parcel of it. An empty <paramref name="GroupId"/> is no tag, and
    /// without a <paramref name="ParcelName"/> it is the whole region. Parcels go by name: their numbers change when land is divided.
    /// </summary>
    public sealed record GroupTagPlace(Guid AccountId, Guid GroupId, string GroupName, string RegionName, string? ParcelName)
    {
        public string PlaceText => ParcelName is null ? RegionName : $"{ParcelName}, {RegionName}";

        public string GroupText => GroupId == Guid.Empty ? "No tag" : GroupName;

        public override string ToString() => $"{GroupText}: {PlaceText}";

        public bool IsSamePlace(GroupTagPlace other) =>
            AccountId == other.AccountId && Same(RegionName, other.RegionName) && Same(ParcelName, other.ParcelName);

        /// <summary>What is set for a place; the parcel goes before its region.</summary>
        public static GroupTagPlace? Find(IEnumerable<GroupTagPlace> places, Guid account, string region, string? parcel)
        {
            GroupTagPlace? whole = null;
            foreach (var place in places)
            {
                if (place.AccountId != account || Same(place.RegionName, region) == false)
                {
                    continue;
                }

                if (place.ParcelName is null)
                {
                    whole = place;
                }
                else if (Same(place.ParcelName, parcel))
                {
                    return place;
                }
            }

            return whole;
        }

        private static bool Same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A tag worn because of a place, and the one from before, which comes back afterwards.</summary>
    public sealed record GroupTagLoan(Guid Worn, Guid Before)
    {
        /// <summary>
        /// What happens on arriving somewhere. A tag the user chose meanwhile stays: then there is nothing to give back.
        /// </summary>
        /// <returns>The loan from now on, and the group to make active or null for no change.</returns>
        public static (GroupTagLoan? Loan, Guid? Activate) Arrive(GroupTagLoan? loan, GroupTagPlace? place, Guid active)
        {
            if (loan is not null && loan.Worn != active)
            {
                loan = null;
            }

            if (place is null)
            {
                return (null, loan is not null && loan.Before != active ? loan.Before : null);
            }

            if (place.GroupId == active)
            {
                return (loan, null);
            }

            return (new GroupTagLoan(place.GroupId, loan?.Before ?? active), place.GroupId);
        }
    }
}
