using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Models
{
    /// <summary>An internet radio station of the user's own.</summary>
    public sealed record MusicStation(string Name, string Url)
    {
        public const int LongestName = 80;

        public override string ToString() => Name;

        /// <summary>
        /// Whether a server belongs to the site whose address the user entered: radio sites send the player on to a stream server of
        /// theirs. An encrypted address does not lead to a plain one unasked.
        /// </summary>
        public static bool IsSameSite(Uri entered, Uri next)
        {
            return (entered.Scheme != Uri.UriSchemeHttps || next.Scheme == Uri.UriSchemeHttps)
                && string.Equals(LinkSafety.OwnerDomain(LinkSafety.HostOf(entered)), LinkSafety.OwnerDomain(LinkSafety.HostOf(next)), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The station before or after the one that plays, around the end of the list; the first or last one when something else
        /// plays. Null without another station.
        /// </summary>
        public static MusicStation? Beside(IReadOnlyList<MusicStation> stations, string? playing, int step)
        {
            var place = -1;
            for (var index = 0; index < stations.Count; index++)
            {
                if (stations[index].Url == playing)
                {
                    place = index;
                }
            }

            if (stations.Count == 0 || (stations.Count == 1 && place == 0))
            {
                return null;
            }

            if (place < 0)
            {
                return step > 0 ? stations[0] : stations[^1];
            }

            return stations[(place + step + stations.Count) % stations.Count];
        }

        /// <summary>Null when the address is no web address. Without a name the station is called after its server.</summary>
        public static MusicStation? Create(string? name, string? url)
        {
            var typed = url?.Trim() ?? string.Empty;
            if (typed.Length > 0 && typed.Contains("://", StringComparison.Ordinal) == false)
            {
                typed = "http://" + typed;
            }

            if (LinkSafety.ParseWebAddress(typed) is not { } address)
            {
                return null;
            }

            var called = name?.Trim() ?? string.Empty;
            called = called.Length == 0 ? address.Host : called;
            return new MusicStation(called.Length > LongestName ? called[..LongestName] : called, address.AbsoluteUri);
        }
    }
}
