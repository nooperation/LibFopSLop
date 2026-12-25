namespace LibFopSLop.Avalonia.Services
{
    /// <param name="RightsTo">What the user lets the friend do; <paramref name="RightsFrom"/> the other way round.</param>
    public sealed record FriendRow(string Name, Guid Id, uint RightsTo, uint RightsFrom, IReadOnlyList<string> Lists);

    /// <summary>The friends in a CSV file.</summary>
    public static class FriendListFile
    {
        // lluserrelations.h, LLRelationship: 1 online status, 2 map, 4 modify objects
        private static readonly uint[] s_rights = [1, 2, 4];

        public static void Write(TextWriter writer, IEnumerable<FriendRow> friends)
        {
            writer.WriteLine(CsvText.Row(
                "Name", "UUID", "Sees when I am online", "Sees me on the map", "May edit my objects",
                "I see when they are online", "I see them on the map", "I may edit their objects", "My lists"));
            foreach (var friend in friends.OrderBy(static friend => friend.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                writer.WriteLine(CsvText.Row(
                    [friend.Name, friend.Id.ToString("D"), .. Rights(friend.RightsTo), .. Rights(friend.RightsFrom), string.Join("; ", friend.Lists)]));
            }
        }

        private static IEnumerable<string> Rights(uint rights) => s_rights.Select(right => (rights & right) != 0 ? "yes" : "no");
    }
}
