using System.Text;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>An inventory item currently occupying an attachment point, shown in the attach chooser.</summary>
    public sealed record AttachmentOccupant(AttachmentPoint Point, string Name);

    /// <summary>Everything the attach chooser needs to describe the item and the points already in use.</summary>
    public sealed record AttachmentPromptRequest(string ItemName, IReadOnlyList<AttachmentOccupant> Occupants);

    /// <summary>One attachment point with the number sent on the wire and a readable, numbered label.</summary>
    public sealed record AttachmentPointInfo(AttachmentPoint Point, string Name, int Number, bool IsHud)
    {
        public string DisplayName => IsHud ? $"HUD {Name} ({Number})" : $"{Name} ({Number})";

        public override string ToString() => DisplayName;
    }

    /// <summary>
    /// The complete body and HUD attachment point table. Point 0 is a placeholder and is not offered;
    /// body points and HUD points are separate lists so menus can mirror the usual Attach To and
    /// Attach To HUD split.
    /// </summary>
    public static class AttachmentPoints
    {
        private static readonly IReadOnlyList<AttachmentPointInfo> s_all = Build();

        public static IReadOnlyList<AttachmentPointInfo> All => s_all;

        public static IReadOnlyList<AttachmentPointInfo> Body { get; } =
            Array.AsReadOnly(s_all.Where(info => info.IsHud == false).ToArray());

        public static IReadOnlyList<AttachmentPointInfo> Hud { get; } =
            Array.AsReadOnly(s_all.Where(info => info.IsHud == true).ToArray());

        public static string DisplayName(AttachmentPoint point)
        {
            var info = Find(point);
            return info is null ? InventoryText.AttachmentPointName(point) : info.DisplayName;
        }

        public static AttachmentPointInfo? Find(AttachmentPoint point)
        {
            foreach (var info in s_all)
            {
                if (info.Point == point)
                {
                    return info;
                }
            }

            return null;
        }

        private static IReadOnlyList<AttachmentPointInfo> Build()
        {
            var rows = new List<AttachmentPointInfo>(Enum.GetValues<AttachmentPoint>().Length);
            foreach (var point in Enum.GetValues<AttachmentPoint>())
            {
                if (point == AttachmentPoint.Default)
                {
                    continue;
                }

                var number = (int)point;
                var isHud = number is >= 31 and <= 38;
                var raw = point.ToString();
                var name = SplitWords(isHud ? raw[3..] : raw);
                rows.Add(new AttachmentPointInfo(point, name, number, isHud));
            }

            rows.Sort((left, right) => left.Number.CompareTo(right.Number));
            return rows.AsReadOnly();
        }

        private static string SplitWords(string value)
        {
            var builder = new StringBuilder(value.Length + 8);
            for (var index = 0; index < value.Length; index++)
            {
                var current = value[index];
                if (index > 0)
                {
                    var previous = value[index - 1];
                    if ((char.IsUpper(current) && (char.IsLower(previous) || char.IsDigit(previous)))
                        || (char.IsDigit(current) && char.IsLetter(previous)))
                    {
                        builder.Append(' ');
                    }
                }

                if (builder.Length == 0 || builder[^1] == ' ')
                {
                    builder.Append(char.ToUpperInvariant(current));
                }
                else
                {
                    builder.Append(current);
                }
            }

            return builder.ToString();
        }
    }
}
