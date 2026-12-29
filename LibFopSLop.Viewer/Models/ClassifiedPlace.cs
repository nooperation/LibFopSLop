using System.Globalization;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Models
{
    /// <summary>What a classified ad says, in words, and where it leads (LLPanelProfileClassified).</summary>
    public static class ClassifiedPlace
    {
        /// <summary>The least the grid takes for an ad (MINIMUM_PRICE_FOR_LISTING, llpanelprofileclassifieds.cpp:67).</summary>
        public const int LowestPrice = 50;

        /// <summary>The most the official price field takes (floater_publish_classified.xml).</summary>
        public const int HighestPrice = 999_999;

        /// <summary>MAX_AVATAR_CLASSIFIEDS.</summary>
        public const int MostPerPerson = 100;

        /// <summary>Either bit says so (is_cf_mature, llclassifiedflags.cpp:64-67).</summary>
        public static bool IsModerate(byte flags) => (flags & (ClassifiedFlags.Mature | ClassifiedFlags.QueryIncludeMature)) != 0;

        public static bool RenewsItself(byte flags) => (flags & ClassifiedFlags.AutoRenew) != 0;

        /// <summary>The flags an ad is saved with (LLPanelProfileClassified::getFlags).</summary>
        public static byte Flags(bool moderate, bool renews) => ClassifiedFlags.PackQuery(false, moderate, false, renews);

        /// <summary>Why the grid would not take this name, or null (LLPanelProfileClassified::isValidName).</summary>
        public static string? NameProblem(string name)
        {
            if (name.Length == 0)
            {
                return "The ad needs a name.";
            }

            return char.IsAsciiLetterOrDigit(name[0]) ? null : "The name has to start with a letter from A to Z or a number.";
        }

        public static string Location(AvatarClassified classified)
        {
            var spot = string.Create(
                CultureInfo.InvariantCulture,
                $"({Math.Floor(PickPlace.InRegion(classified.PositionX)):0}, {Math.Floor(PickPlace.InRegion(classified.PositionY)):0}, {classified.PositionZ:0})");
            var names = string.Join(", ", new[] { classified.ParcelName, classified.SimName }.Where(static name => string.IsNullOrWhiteSpace(name) == false));
            return names.Length > 0 ? $"{names} {spot}" : spot;
        }

        public static string Facts(AvatarClassified classified, IReadOnlyList<LoginClassifiedCategory> categories)
        {
            var category = categories.FirstOrDefault(row => row.CategoryId == classified.Category)?.Name ?? $"Category {classified.Category}";
            return $"{category}, {(IsModerate(classified.Flags) ? "Moderate" : "General")} content, L${classified.PriceForListing:N0}{Day(", published ", classified.CreationDate)}{Day(", runs until ", classified.ExpirationDate)}";
        }

        public static LandmarkTarget Target(AvatarClassified classified)
        {
            var gridX = (int)Math.Floor(classified.PositionX / 256.0);
            var gridY = (int)Math.Floor(classified.PositionY / 256.0);
            return new LandmarkTarget(
                classified.Name,
                classified.SimName,
                RegionsClient.HandleFromGlobal(gridX * 256.0, gridY * 256.0),
                gridX,
                gridY,
                (float)PickPlace.InRegion(classified.PositionX),
                (float)PickPlace.InRegion(classified.PositionY),
                (float)classified.PositionZ)
            {
                MarkerLabel = classified.Name,
            };
        }

        /// <summary>The day in words, or nothing: the grid sends 0 for the day an ad ends.</summary>
        public static string Day(string words, long seconds) =>
            seconds <= 0 ? string.Empty : words + DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime.ToString("d", CultureInfo.CurrentCulture);
    }
}
