using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>One incident or planned event of the grid. <paramref name="Page"/> is null when the feed names no page of the status site.</summary>
    public sealed record GridStatusEntry(string Title, string State, DateTimeOffset Starts, DateTimeOffset Updated, string Text, Uri? Page)
    {
        /// <summary>The site ends an incident with "Resolved" and planned work with "Completed"; a post-mortem comes after that.</summary>
        public bool IsOver => State is "Resolved" or "Completed" or "Postmortem";
    }

    /// <summary>
    /// The grid's public status page (LLFloaterGridStatus, GridStatusRSS). Read only when asked for; nothing about the
    /// resident goes along.
    /// </summary>
    public static partial class GridStatus
    {
        public static readonly Uri Page = new("https://status.secondlifegrid.net/");
        public static readonly Uri Feed = new("https://status.secondlifegrid.net/history.atom");
        private const int LargestFeed = 2 * 1024 * 1024;
        private static readonly XNamespace s_atom = "http://www.w3.org/2005/Atom";

        public static async Task<IReadOnlyList<GridStatusEntry>> ReadAsync(CancellationToken token)
        {
            using var client = new HttpClient(new SocketsHttpHandler { UseCookies = false, Proxy = NetworkProxy.Web }) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = LargestFeed };
            return Parse(await client.GetStringAsync(Feed, token).ConfigureAwait(false));
        }

        /// <summary>What is going on first, then what is planned or over, the newest first. Throws XmlException for anything but a feed.</summary>
        public static IReadOnlyList<GridStatusEntry> Parse(string feed)
        {
            using var reader = XmlReader.Create(new StringReader(feed), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var root = XDocument.Load(reader).Root;
            if (root?.Name != s_atom + "feed")
            {
                throw new XmlException("Not an Atom feed.");
            }

            return root.Elements(s_atom + "entry")
                .Select(static entry =>
                {
                    var content = entry.Element(s_atom + "content")?.Value ?? string.Empty;
                    var link = entry.Element(s_atom + "link")?.Attribute("href")?.Value;
                    return new GridStatusEntry(
                        Plain(entry.Element(s_atom + "title")?.Value ?? string.Empty),
                        LatestState().Match(content) is { Success: true } state ? Plain(state.Groups[1].Value) : string.Empty,
                        Time(entry.Element(s_atom + "published")),
                        Time(entry.Element(s_atom + "updated")),
                        Plain(content),
                        Uri.TryCreate(link, UriKind.Absolute, out var page) && page.Scheme == Uri.UriSchemeHttps && page.Host == Page.Host ? page : null);
                })
                .OrderBy(static entry => entry.IsOver)
                .ThenByDescending(static entry => entry.Updated)
                .ToArray();
        }

        private static DateTimeOffset Time(XElement? element)
        {
            return DateTimeOffset.TryParse(element?.Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time : default;
        }

        /// <summary>The words of the feed's little bit of HTML, a line for each line.</summary>
        private static string Plain(string html)
        {
            var lines = Tag().Replace(LineEnd().Replace(html, "\n"), string.Empty).Split('\n');
            return WebUtility.HtmlDecode(string.Join('\n', lines.Select(static line => Spaces().Replace(line, " ").Trim()))).Trim();
        }

        // Each update is "<small>time</small><br> <strong>State</strong> - text", the newest first
        [GeneratedRegex(@"</small>\s*<br\s*/?>\s*<strong>([^<]*)</strong>", RegexOptions.IgnoreCase)]
        private static partial Regex LatestState();

        [GeneratedRegex(@"<br\s*/?>|</p>", RegexOptions.IgnoreCase)]
        private static partial Regex LineEnd();

        [GeneratedRegex("<[^>]*>")]
        private static partial Regex Tag();

        [GeneratedRegex(@"\s+")]
        private static partial Regex Spaces();
    }
}
