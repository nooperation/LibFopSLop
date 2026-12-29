using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// The residents a parcel lets in or keeps out, as About Land changes them (LLParcel::addToAccessList and addToBanList,
    /// llparcel.cpp:760-872). Nobody is in both lists.
    /// </summary>
    public sealed record ParcelAccessLists(IReadOnlyList<ParcelAccessEntry> Allowed, IReadOnlyList<ParcelAccessEntry> Banned)
    {
        /// <param name="until">Unix seconds, 0 for always.</param>
        public ParcelAccessLists Add(IReadOnlyCollection<Guid> residents, bool isBan, int until)
        {
            var (to, from) = isBan ? (Banned, Allowed) : (Allowed, Banned);
            // One who is in the list for longer than this stays as they are
            var added = residents.Where(id => to.Any(entry => entry.Id == id && (entry.Time == 0 || (until != 0 && entry.Time >= until))) == false).ToHashSet();
            var newTo = to.Where(entry => added.Contains(entry.Id) == false).Concat(added.Select(id => new ParcelAccessEntry(id, until, 0))).ToArray();
            var newFrom = from.Where(entry => residents.Contains(entry.Id) == false).ToArray();
            return isBan ? new ParcelAccessLists(newFrom, newTo) : new ParcelAccessLists(newTo, newFrom);
        }

        public ParcelAccessLists Remove(IReadOnlyCollection<Guid> residents, bool isBan)
        {
            var kept = (isBan ? Banned : Allowed).Where(entry => residents.Contains(entry.Id) == false).ToArray();
            return isBan ? this with { Banned = kept } : this with { Allowed = kept };
        }
    }

    /// <summary>Who may enter a parcel, without the lists (LLPanelLandAccess::onCommitAny, llfloaterland.cpp).</summary>
    public sealed record ParcelAccessRules
    {
        private const uint UseGroup = 1u << 8;
        private const uint UseList = 1u << 9;
        private const uint UseBanList = 1u << 10;
        private const uint UsePasses = 1u << 11;
        private const uint DenyWithoutPayment = 1u << 22;
        private const uint DenyMinors = 1u << 31;

        public bool IsPublic { get; init; }
        public bool NeedsPaymentInfo { get; init; }
        public bool NeedsAge { get; init; }
        public bool AllowsGroup { get; init; }
        public bool SellsPasses { get; init; }
        public int PassPrice { get; init; }
        public float PassHours { get; init; }

        public static ParcelAccessRules From(SimParcelProperties parcel)
        {
            bool Has(uint flag) => (parcel.ParcelFlags & flag) != 0;
            var isPublic = Has(UseList) == false;
            return new ParcelAccessRules
            {
                IsPublic = isPublic,
                NeedsPaymentInfo = isPublic && Has(DenyWithoutPayment),
                NeedsAge = isPublic && Has(DenyMinors),
                AllowsGroup = Has(UseGroup),
                SellsPasses = isPublic == false && Has(UsePasses),
                PassPrice = parcel.PassPrice,
                PassHours = parcel.PassHours,
            };
        }

        /// <summary>The parcel with these rules; the same parcel when they are the ones it has.</summary>
        public SimParcelProperties ApplyTo(SimParcelProperties parcel)
        {
            if (this == From(parcel))
            {
                return parcel;
            }

            uint If(bool value, uint flag) => value ? flag : 0;
            var others = parcel.ParcelFlags & ~(UseGroup | UseList | UseBanList | UsePasses | DenyWithoutPayment | DenyMinors);
            return parcel with
            {
                ParcelFlags = others
                    | UseBanList
                    | If(AllowsGroup && parcel.GroupId != Guid.Empty, UseGroup)
                    | If(IsPublic == false, UseList)
                    | If(IsPublic == false && SellsPasses, UsePasses)
                    | If(IsPublic && NeedsPaymentInfo, DenyWithoutPayment)
                    | If(IsPublic && NeedsAge, DenyMinors),
                PassPrice = PassPrice,
                PassHours = PassHours,
            };
        }
    }
}
