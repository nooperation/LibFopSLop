using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>One entry of a category box, with the number the grid knows it by.</summary>
    public sealed record SearchTopic(int Id, string Name)
    {
        public override string ToString() => Name;
    }

    /// <summary>How the rows of a search stand.</summary>
    public enum SearchOrder
    {
        AsReceived,
        Name,
        MostFirst,
        LeastFirst,
    }

    /// <summary>What the directory can be asked for besides words, and how its answers are put in order.</summary>
    public static class SearchChoices
    {
        /// <summary>panel_dir_places.xml:44-56, with the numbers of LLParcel::ECategory (llparcel.h:166-185).</summary>
        public static IReadOnlyList<SearchTopic> PlaceTopics { get; } =
        [
            new(-1, "Any category"),
            new(1, "Linden Location"),
            new(3, "Arts & Culture"),
            new(4, "Business"),
            new(5, "Educational"),
            new(6, "Gaming"),
            new(7, "Hangout"),
            new(8, "Newcomer Friendly"),
            new(9, "Parks & Nature"),
            new(10, "Residential"),
            new(11, "Shopping"),
            new(2, "Adult"),
            new(13, "Other"),
        ];

        /// <summary>The categories the grid named at sign-in, after one for all of them.</summary>
        public static IReadOnlyList<SearchTopic> Topics(IEnumerable<(int Id, string Name)> named)
        {
            // Zero is "any" to the grid, whatever a list calls it
            return [new SearchTopic(0, "Any category"), .. named.Where(static topic => topic.Id > 0).Select(static topic => new SearchTopic(topic.Id, topic.Name))];
        }

        /// <summary>The rating bits of a query (llpaneldirplaces.cpp:121-143). Zero when nothing is left that the resident may see.</summary>
        public static uint RatingFlags(bool general, bool moderate, bool adult, MaturityPreference allowed)
        {
            return (general ? DirFindFlags.IncludePg : 0)
                | (moderate && allowed >= MaturityPreference.Mature ? DirFindFlags.IncludeMature : 0)
                | (adult && allowed >= MaturityPreference.Adult ? DirFindFlags.IncludeAdult : 0);
        }

        /// <summary>The number a row is ordered by: members, traffic, the start of an event, or what an ad paid.</summary>
        public static double Measure(object payload)
        {
            return payload switch
            {
                DirectoryGroup group => group.Members,
                DirectoryPlace place => place.Dwell,
                DirectoryEvent searchEvent => searchEvent.UnixTime,
                DirectoryClassified classified => classified.PriceForListing,
                _ => 0,
            };
        }

        /// <summary>The rows in order; equal ones stay as they came.</summary>
        public static IReadOnlyList<T> Sort<T>(IReadOnlyList<T> rows, SearchOrder order, Func<T, string> name, Func<T, object> payload)
        {
            return order switch
            {
                SearchOrder.Name => [.. rows.OrderBy(name, StringComparer.CurrentCultureIgnoreCase)],
                SearchOrder.MostFirst => [.. rows.OrderByDescending(row => Measure(payload(row)))],
                SearchOrder.LeastFirst => [.. rows.OrderBy(row => Measure(payload(row)))],
                _ => rows,
            };
        }
    }
}
