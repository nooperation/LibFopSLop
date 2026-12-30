using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A message as it is read on a small screen: links by the name of what they lead to, see <see cref="LinkedPlace.ShownFor"/>.</summary>
    public static class MessageParts
    {
        public static IEnumerable<(string Text, bool IsLink)> Of(string body, IEnumerable<SlUrlMatch> links, ISlUrlNameSource? names)
        {
            ArgumentNullException.ThrowIfNull(body);
            ArgumentNullException.ThrowIfNull(links);
            var from = 0;
            foreach (var link in links.Where(static link => link.IsLink).OrderBy(static link => link.Start))
            {
                if (link.Start < from || link.Start + link.Length > body.Length)
                {
                    continue;
                }

                if (link.Start > from)
                {
                    yield return (body[from..link.Start], false);
                }

                yield return (LinkedPlace.ShownFor(link, body.Substring(link.Start, link.Length), names), true);
                from = link.Start + link.Length;
            }

            if (from < body.Length)
            {
                yield return (body[from..], false);
            }
        }

        public static string Text(string body, IEnumerable<SlUrlMatch> links, ISlUrlNameSource? names) =>
            string.Concat(Of(body, links, names).Select(static part => part.Text));
    }
}
