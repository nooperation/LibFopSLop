using System.Globalization;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The list of nearby people as text.</summary>
    public sealed partial class MainViewModel
    {
        /// <summary>
        /// The people shown now, in their order, with tabs between name, distance, region and account age, which a spreadsheet
        /// takes as columns. Names and regions that a script hides stay hidden.
        /// </summary>
        public string DescribeNearbyPeople()
        {
            return string.Join(Environment.NewLine, FilteredNearbyAvatars.Select(person => NearbyLine(
                person.FormattedName,
                person.Distance,
                person.RegionName,
                AccountAgeText(person.AgentId))));
        }

        internal static string NearbyLine(string name, double? distance, string region, string age)
        {
            var metres = distance is { } known ? known.ToString("0", CultureInfo.CurrentCulture) + " m" : string.Empty;
            return string.Join('\t', new[] { name, metres, region, age }.Select(static part => part.Replace('\t', ' '))).TrimEnd('\t');
        }
    }
}
