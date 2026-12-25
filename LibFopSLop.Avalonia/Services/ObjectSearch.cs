using System.Globalization;
using System.Numerics;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    public enum ObjectSearchText
    {
        /// <summary>Name, description and the text that floats above the object.</summary>
        Object,
        Owner,
        Group,
        Creator,
        LastOwner,
    }

    public enum ObjectSearchSort
    {
        Distance,
        Name,
        Description,
        Price,
        LandImpact,
        Parts,
        Person,
    }

    /// <summary>One object as the search sees it. What the region has not told yet is null or empty.</summary>
    public sealed record FoundObject(
        Guid Id,
        uint LocalId,
        string Name,
        string Description,
        string HoverText,
        double? Distance,
        Vector3? Position,
        ObjectFlags Flags,
        ObjectClickAction ClickAction,
        Guid OwnerId,
        Guid GroupId,
        Guid CreatorId,
        Guid LastOwnerId,
        ObjectSaleType SaleType,
        int SalePrice,
        int? Parts,
        bool HasSitText,
        bool IsKnown)
    {
        /// <summary>What the official viewer writes into a new object; it says nothing.</summary>
        private const string NoDescription = "(No Description)";

        public int? LandImpact { get; init; }

        public bool IsWorn { get; init; }

        public bool IsPart { get; init; }

        public string Label => Name.Length == 0 ? $"Unnamed object #{LocalId}" : Name;

        public bool IsGroupOwned => Flags.HasFlag(ObjectFlags.GroupOwned);

        public bool IsForSale => SaleType != ObjectSaleType.NotForSale;

        public bool IsClickable => Flags.HasFlag(ObjectFlags.HandlesTouch)
            || ClickAction is ObjectClickAction.Sit or ObjectClickAction.Buy or ObjectClickAction.Pay or ObjectClickAction.Open
                or ObjectClickAction.Play or ObjectClickAction.OpenMedia or ObjectClickAction.Zoom;

        public bool IsSittable => ClickAction == ObjectClickAction.Sit || HasSitText;

        public Guid Person(ObjectSearchText who) => who switch
        {
            ObjectSearchText.Group => GroupId,
            ObjectSearchText.Creator => CreatorId,
            ObjectSearchText.LastOwner => LastOwnerId,
            _ => IsGroupOwned ? Guid.Empty : OwnerId,
        };

        public static FoundObject From(WorldObjectSnapshot snapshot, ObjectPropertiesFamily? family, double? distance)
        {
            // Both answers come from the region; the full one also names the creator
            var full = snapshot.Properties;
            var ownerId = full?.OwnerId ?? family?.OwnerId ?? Guid.Empty;
            return new FoundObject(
                snapshot.Id,
                snapshot.LocalId,
                full?.Name ?? family?.Name ?? string.Empty,
                (full?.Description ?? family?.Description) is { } description && description != NoDescription ? description : string.Empty,
                snapshot.Text ?? string.Empty,
                distance,
                snapshot.Position,
                snapshot.Flags,
                snapshot.ClickAction ?? ObjectClickAction.Touch,
                ownerId != Guid.Empty ? ownerId : snapshot.OwnerId,
                full?.GroupId ?? family?.GroupId ?? Guid.Empty,
                full?.CreatorId ?? Guid.Empty,
                full?.LastOwnerId ?? family?.LastOwnerId ?? Guid.Empty,
                (ObjectSaleType)(full?.SaleType ?? family?.SaleType ?? 0),
                full?.SalePrice ?? family?.SalePrice ?? 0,
                snapshot.LinksetPrimCount,
                string.IsNullOrWhiteSpace(full?.SitName) == false,
                full is not null || family is not null);
        }
    }

    /// <summary>What the user is looking for. Everything that is set has to fit.</summary>
    public sealed record ObjectSearchFilter
    {
        public string Text { get; init; } = string.Empty;

        public ObjectSearchText TextIn { get; init; }

        public double? MostDistance { get; init; }

        public Guid? OwnerId { get; init; }

        public bool Clickable { get; init; }

        public bool Scripted { get; init; }

        public bool Sittable { get; init; }

        public bool ForSale { get; init; }

        public int? LeastPrice { get; init; }

        public int? MostPrice { get; init; }

        public bool Physical { get; init; }

        public bool Temporary { get; init; }

        public bool TakesMoney { get; init; }

        /// <summary>The user may take a copy of it.</summary>
        public bool Copyable { get; init; }

        /// <summary>The land it has to stand on, or null for all.</summary>
        public Func<Vector3, bool>? Land { get; init; }

        public bool WithWorn { get; init; }

        public bool WithParts { get; init; }

        /// <summary>The words of <see cref="Text"/> may stand anywhere and in any order.</summary>
        public bool Matches(FoundObject found, Func<ObjectSearchText, string> nameOf)
        {
            if ((found.IsWorn && WithWorn == false)
                || (found.IsPart && WithParts == false)
                || (MostDistance is { } most && found.Distance is { } distance && distance > most)
                || (Land is { } land && (found.Position is not { } place || land(place) == false))
                || (OwnerId is { } owner && (found.IsGroupOwned || found.OwnerId != owner))
                || (Clickable && found.IsClickable == false)
                || (Scripted && found.Flags.HasFlag(ObjectFlags.Scripted) == false)
                || (Sittable && found.IsSittable == false)
                || (Physical && found.Flags.HasFlag(ObjectFlags.Physics) == false)
                || (Temporary && found.Flags.HasFlag(ObjectFlags.Temporary) == false)
                || (TakesMoney && found.Flags.HasFlag(ObjectFlags.TakesMoney) == false)
                || (Copyable && found.Flags.HasFlag(ObjectFlags.CanCopy) == false))
            {
                return false;
            }

            if ((ForSale || LeastPrice is not null || MostPrice is not null)
                && (found.IsForSale == false || found.SalePrice < (LeastPrice ?? 0) || found.SalePrice > (MostPrice ?? int.MaxValue)))
            {
                return false;
            }

            var words = Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (words.Length == 0)
            {
                return true;
            }

            var text = TextIn == ObjectSearchText.Object
                ? $"{found.Name}\n{found.Description}\n{found.HoverText}"
                : nameOf(TextIn);
            return words.All(word => text.Contains(word, StringComparison.CurrentCultureIgnoreCase));
        }
    }

    /// <summary>The names of residents and groups at one moment, so that a search can run beside the user interface.</summary>
    public sealed record ObjectPeople(IReadOnlyDictionary<Guid, string> Residents, IReadOnlyDictionary<Guid, string> Groups)
    {
        public static ObjectPeople None { get; } = new(new Dictionary<Guid, string>(), new Dictionary<Guid, string>());

        /// <summary>Empty when it is nobody or not known yet.</summary>
        public string NameOf(FoundObject found, ObjectSearchText who)
        {
            if (who == ObjectSearchText.Owner && found.IsGroupOwned)
            {
                return Groups.GetValueOrDefault(found.GroupId) is { Length: > 0 } group ? $"{group} (group)" : "a group";
            }

            return (who == ObjectSearchText.Group ? Groups : Residents).GetValueOrDefault(found.Person(who), string.Empty);
        }
    }

    public static class ObjectSearch
    {
        /// <summary>Sorted, with what is not known at the end either way round, and the nearest first among equals.</summary>
        public static IEnumerable<FoundObject> Order(IEnumerable<FoundObject> found, ObjectSearchSort sort, bool descending, Func<FoundObject, string> personOf)
        {
            return sort switch
            {
                ObjectSearchSort.Name => ByText(static item => item.Name),
                ObjectSearchSort.Description => ByText(static item => item.Description),
                ObjectSearchSort.Person => ByText(personOf),
                ObjectSearchSort.Price => ByNumber(static item => item.IsForSale ? item.SalePrice : null),
                ObjectSearchSort.LandImpact => ByNumber(static item => item.LandImpact),
                ObjectSearchSort.Parts => ByNumber(static item => item.Parts),
                _ => ByNumber(static item => item.Distance),
            };

            IEnumerable<FoundObject> ByText(Func<FoundObject, string> value)
            {
                var known = found.OrderBy(item => value(item).Length == 0);
                return (descending
                        ? known.ThenByDescending(value, StringComparer.CurrentCultureIgnoreCase)
                        : known.ThenBy(value, StringComparer.CurrentCultureIgnoreCase))
                    .ThenBy(static item => item.Distance ?? double.MaxValue);
            }

            IEnumerable<FoundObject> ByNumber(Func<FoundObject, double?> value)
            {
                var known = found.OrderBy(item => value(item) is null);
                return (descending ? known.ThenByDescending(value) : known.ThenBy(value)).ThenBy(static item => item.Distance ?? double.MaxValue);
            }
        }

        /// <summary>The list as a table for a spreadsheet.</summary>
        public static void WriteTable(TextWriter writer, IEnumerable<FoundObject> found, Func<FoundObject, ObjectSearchText, string> nameOf)
        {
            writer.WriteLine(CsvText.Row("Name", "Description", "Distance", "Position", "Price", "Land impact", "Parts", "Owner", "Group", "Creator", "Last owner", "UUID"));
            foreach (var item in found)
            {
                writer.WriteLine(CsvText.Row(
                    item.Name,
                    item.Description,
                    Number(item.Distance is { } distance ? Math.Round(distance) : null),
                    PositionText(item.Position),
                    item.IsForSale ? Number(item.SalePrice) : string.Empty,
                    Number(item.LandImpact),
                    Number(item.Parts),
                    nameOf(item, ObjectSearchText.Owner),
                    nameOf(item, ObjectSearchText.Group),
                    nameOf(item, ObjectSearchText.Creator),
                    nameOf(item, ObjectSearchText.LastOwner),
                    item.Id.ToString("D")));
            }

            static string Number(double? value) => value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        }

        public static string PositionText(Vector3? position) => position is { } value
            ? FormattableString.Invariant($"{value.X:0}, {value.Y:0}, {value.Z:0}")
            : string.Empty;
    }
}
