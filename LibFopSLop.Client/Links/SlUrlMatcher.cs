using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace LibFopSLop.Client
{
    /// <summary>
    /// Finds links in text the way the official viewer's text controls do (<c>LLUrlRegistry::findUrl</c>,
    /// llui/llurlregistry.cpp:229-322, with the entries of llui/llurlentry.cpp): every entry is tried, the earliest match
    /// wins and ties go to the entry registered first. Patterns run in ECMAScript mode so <c>\w</c>, <c>\d</c> and
    /// <c>\s</c> are the ASCII classes Boost uses on the viewer's UTF-8 text.
    /// </summary>
    public static class SlUrlMatcher
    {
        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.ECMAScript;

        // APP_HEADER_REGEX, llui/llurlentry.h:46.
        private const string AppHeader = "((x-grid-location-info://[-\\w\\.]+/app)|(secondlife:///app))";

        private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(100);

        // Anyone can send text built to make the patterns backtrack, and it is scanned on the UI thread, so one text gets
        // this much time in all; links found by then are kept.
        private static readonly TimeSpan ScanBudget = TimeSpan.FromMilliseconds(200);

        private static readonly Entry[] Entries =
        [
            new(SlUrlKind.NoLink, "<nolink>.*?</nolink>"),
            new(SlUrlKind.Icon, "<icon\\s*>\\s*([^<]*)?\\s*</icon\\s*>"),
            new(SlUrlKind.InvalidSlurl, "(https?://(maps.secondlife.com|slurl.com)/secondlife/|secondlife://(/app/(worldmap|teleport)/)?)[^ /]+(/-?[0-9]+){1,3}(/?(\\?title|\\?img|\\?msg)=\\S*)?/?"),
            new(SlUrlKind.Slurl, "https?://(maps.secondlife.com|slurl.com)/secondlife/[^ /]+(/\\d+){0,3}(/?(\\?title|\\?img|\\?msg)=\\S*)?/?"),
            new(SlUrlKind.SecondlifeUrl, "((http://([-\\w\\.]*\\.)?(secondlife|lindenlab|tilia-inc)\\.com)"
                + "|(http://([-\\w\\.]*\\.)?secondlifegrid\\.net)"
                + "|(https://([-\\w\\.]*\\.)?(secondlife|lindenlab|tilia-inc)\\.com(:\\d{1,5})?)"
                + "|(https://([-\\w\\.]*\\.)?secondlifegrid\\.net(:\\d{1,5})?)"
                + "|(https?://([-\\w\\.]*\\.)?secondlife\\.io(:\\d{1,5})?))"
                + "\\/\\S*"),
            new(SlUrlKind.SimpleSecondlifeUrl, "https?://([-\\w\\.]*\\.)?(secondlife|lindenlab|tilia-inc)\\.com(?!\\S)"
                + "|https?://([-\\w\\.]*\\.)?secondlifegrid\\.net(?!\\S)"),

            // The official host part is ([^\s/?\.#]+\.?)+\.\w+; this form matches the same text without its exponential
            // backtracking on a long host that never reaches a dot.
            new(SlUrlKind.Http, "https?://(?:[^\\s/?\\.#]+\\.)+\\w+(:\\d+)?(/\\S*)?"),
            new(SlUrlKind.HttpLabel, "\\[https?://\\S+[ \\t]+[^\\]]+\\]"),
            new(SlUrlKind.AgentCompleteName, AppHeader + "/agent/[\\da-f-]+/completename"),
            new(SlUrlKind.AgentLegacyName, AppHeader + "/agent/[\\da-f-]+/legacyname"),
            new(SlUrlKind.AgentDisplayName, AppHeader + "/agent/[\\da-f-]+/displayname"),
            new(SlUrlKind.AgentUserName, AppHeader + "/agent/[\\da-f-]+/username"),
            new(SlUrlKind.AgentMention, AppHeader + "/agent/[\\da-f-]+/mention"),
            new(SlUrlKind.Agent, AppHeader + "/agent/[\\da-f-]+/\\w+"),
            new(SlUrlKind.Chat, "secondlife:///app/chat/\\d+/\\S+"),
            new(SlUrlKind.Group, AppHeader + "/group/[\\da-f-]+/\\w+"),
            new(SlUrlKind.Parcel, AppHeader + "/parcel/[\\da-f-]+/about"),
            new(SlUrlKind.Teleport, AppHeader + "/teleport/\\S+(/\\d+)?(/\\d+)?(/\\d+)?/?\\S*"),
            new(SlUrlKind.Region, "secondlife:///app/region/[A-Za-z0-9()_%]+(/\\d+)?(/\\d+)?(/\\d+)?/?"),
            new(SlUrlKind.WorldMap, AppHeader + "/worldmap/\\S+/?(\\d+)?/?(\\d+)?/?(\\d+)?/?\\S*"),

            // The official C++ literal is "[\\da-f-]+\?\\S*\\w": "\?" is a plain '?', so the id quantifier is lazy.
            new(SlUrlKind.ObjectIm, "secondlife:///app/objectim/[\\da-f-]+?\\S*\\w"),
            new(SlUrlKind.Place, "((x-grid-location-info://[-\\w\\.]+/region/)|(secondlife://))\\S+/?(\\d+/\\d+/\\d+|\\d+/\\d+)/?"),
            new(SlUrlKind.Inventory, AppHeader + "/inventory/[\\da-f-]+/\\w+\\S*"),
            new(SlUrlKind.ExperienceProfile, AppHeader + "/experience/[\\da-f-]+/profile"),

            // Boost's '$' also matches before a line break.
            new(SlUrlKind.Keybinding, AppHeader + "/keybinding/\\w+(\\?mode=\\w+)?$", RegexOptions.Multiline),
            new(SlUrlKind.GameController, AppHeader + "/gamecontroller/[\\w+-]+(\\?mode=\\w+)?$", RegexOptions.Multiline),
            new(SlUrlKind.SlApp, "secondlife://(\\w+)?(:\\d+)?/\\S+"),
            new(SlUrlKind.SlAppLabel, "\\[secondlife://\\S+[ \\t]+[^\\]]+\\]"),
            new(SlUrlKind.Email, "(mailto:)?[\\w\\.\\-]+@[\\w\\.\\-]+\\.[a-z]{2,63}"),

            // The official host part is ([a-f0-9:]+:+)+[a-f0-9]+; this form matches the same text without its exponential
            // backtracking on a run of colons.
            new(SlUrlKind.IPv6, "https?://\\[[a-f0-9:]+:[a-f0-9]+](:\\d{1,5})?(/\\S*)?"),
        ];

        private static readonly Regex IPv6Host = new("https?://\\[[a-f0-9:]+:[a-f0-9]+]", Options, Timeout);

        /// <summary>
        /// The first scan compiles code, which took nearly the whole <see cref="ScanBudget"/> on a busy computer: the links of
        /// the first text could be missed. So one is made here, without a budget: it begins an hour from now.
        /// </summary>
        static SlUrlMatcher()
        {
            const string sample = "see [https://example.com/a?b=c an example] or https://maps.secondlife.com/secondlife/Ahern/1/2/3 here";
            var scan = new Scan(sample, trusted: false, Stopwatch.GetTimestamp() + (Stopwatch.Frequency * 3600));
            for (var link = scan.Next(0); link is not null; link = scan.Next(link.End))
            {
                _ = ResolveLabel(link, names: null);
            }
        }

        // Characters escapeUrl leaves alone (LLUrlEntryBase::escapeUrl, llurlentry.cpp:97-113).
        private const string NoEscapeCharacters =
            "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~!$?&()*+,@:;=/%#";

        /// <summary>Every link in <paramref name="text"/>, scanned left to right as <c>LLTextBase::appendTextImpl</c> does.</summary>
        /// <param name="trusted">Trusted text also recognises <c>&lt;icon&gt;</c> tags; chat is untrusted (llchathistory.cpp:1190).</param>
        public static IReadOnlyList<SlUrlMatch> FindAll(string? text, bool trusted = false)
        {
            var result = new List<SlUrlMatch>();
            if (string.IsNullOrEmpty(text) == true)
            {
                return result;
            }

            var scan = new Scan(text, trusted, Stopwatch.GetTimestamp());
            var offset = 0;
            while (offset < text.Length && scan.Next(offset) is { } match)
            {
                result.Add(match);
                offset = match.End;
            }

            return result;
        }

        /// <summary>True when the text holds any link (<c>LLUrlRegistry::hasUrl</c>).</summary>
        public static bool HasUrl(string? text)
        {
            return string.IsNullOrEmpty(text) == false && FindFirst(text, trusted: false) is not null;
        }

        /// <summary>True when the whole text is one link (<c>LLUrlRegistry::isUrl</c>).</summary>
        public static bool IsUrl(string? text)
        {
            return string.IsNullOrEmpty(text) == false
                && FindFirst(text, trusted: false) is { Start: 0 } match
                && match.End >= text.Length;
        }

        /// <summary>
        /// True when the text mentions <paramref name="agentId"/> through a mention link
        /// (<c>LLUrlRegistry::containsAgentMention</c>, llurlregistry.cpp:405-431).
        /// </summary>
        public static bool ContainsAgentMention(string? text, Guid agentId)
        {
            if (string.IsNullOrEmpty(text) == true || agentId == Guid.Empty || StringHasUrl(text) == false)
            {
                return false;
            }

            var mention = Entries.First(entry => entry.Kind == SlUrlKind.AgentMention);
            try
            {
                foreach (Match found in mention.Pattern.Matches(text))
                {
                    if (IdFromAppUrl(found.Value) == agentId)
                    {
                        return true;
                    }
                }
            }
            catch (RegexMatchTimeoutException)
            {
            }

            return false;
        }

        /// <summary>The first link in <paramref name="text"/>, or null.</summary>
        public static SlUrlMatch? FindFirst(string text, bool trusted = false)
        {
            return FindFirst(text, trusted, Stopwatch.GetTimestamp());
        }

        private static SlUrlMatch? FindFirst(string text, bool trusted, long started)
        {
            return new Scan(text, trusted, started).Next(0);
        }

        /// <summary>
        /// One left-to-right scan of a text. The official code runs every pattern again on the rest of the text after each
        /// link; a pattern's next match does not depend on what was before it, so each one runs again only after its last
        /// match has been passed.
        /// </summary>
        private sealed class Scan
        {
            private readonly string _text;
            private readonly bool _trusted;
            private readonly long _started;
            private readonly Candidate?[] _candidates = new Candidate?[Entries.Length];

            /// <param name="started">When the outermost scan began: scans of a link's label share its time budget.</param>
            public Scan(string text, bool trusted, long started)
            {
                _text = text;
                _trusted = trusted;
                _started = started;
            }

            /// <summary>The first link at or after <paramref name="offset"/>, which never goes back, or null.</summary>
            public SlUrlMatch? Next(int offset)
            {
                if (StringHasUrl(_text.AsSpan(offset)) == false)
                {
                    return null;
                }

                Candidate? winner = null;
                var winnerKind = SlUrlKind.Http;
                for (var index = 0; index < Entries.Length; index++)
                {
                    var entry = Entries[index];
                    if (entry.Kind == SlUrlKind.Icon && (_trusted == false || _text.AsSpan(offset).Contains("Hand", StringComparison.Ordinal) == true))
                    {
                        continue;
                    }

                    var candidate = _candidates[index];
                    if (candidate is null || candidate.Start < offset)
                    {
                        if (Stopwatch.GetElapsedTime(_started) > ScanBudget)
                        {
                            // Half a round could pick a later entry over the right one, so the scan ends here.
                            return null;
                        }

                        candidate = TryMatch(_text, offset, entry.Pattern, out var start, out var end) == true
                            ? new Candidate(start, end)
                            : Candidate.None;
                        _candidates[index] = candidate;
                    }

                    if (ReferenceEquals(candidate, Candidate.None) == true
                        || (winner is not null && candidate.Start >= winner.Start)
                        || IsAccepted(entry.Kind, candidate) == false)
                    {
                        continue;
                    }

                    winner = candidate;
                    winnerKind = entry.Kind;
                }

                // An e-mail address with an empty user name ends the scan (MAINT-5371).
                if (winner is null || (winner.Start > offset && _text[winner.Start - 1] == '@'))
                {
                    return null;
                }

                return Describe(winnerKind, _text[winner.Start..(winner.End + 1)], winner.Start, _started);
            }

            private bool IsAccepted(SlUrlKind kind, Candidate candidate)
            {
                if (candidate.Accepted is { } known)
                {
                    return known;
                }

                var accepted = kind switch
                {
                    SlUrlKind.InvalidSlurl => IsSlurlValid(_text[candidate.Start..(candidate.End + 1)]) == false,
                    SlUrlKind.HttpLabel or SlUrlKind.SlAppLabel => IsWikiLinkCorrect(_text[candidate.Start..(candidate.End + 1)], _started),
                    _ => true,
                };
                candidate.Accepted = accepted;
                return accepted;
            }

            /// <summary>An entry's next match; <see cref="End"/> is inclusive.</summary>
            private sealed class Candidate(int start, int end)
            {
                /// <summary>The entry matches nowhere in the rest of the text, or took too long to say.</summary>
                public static readonly Candidate None = new(int.MaxValue, int.MaxValue);

                public int Start { get; } = start;

                public int End { get; } = end;

                /// <summary>Whether the text passed the entry's own check, once it has been asked.</summary>
                public bool? Accepted { get; set; }
            }
        }

        /// <summary>
        /// The label to show for <paramref name="match"/>, filling a name lookup from <paramref name="names"/>
        /// ("Loading..." while the name is not known, as the official entries show).
        /// </summary>
        public static string ResolveLabel(SlUrlMatch match, ISlUrlNameSource? names)
        {
            ArgumentNullException.ThrowIfNull(match);
            if (match.LabelLookup == SlUrlLabelLookup.None)
            {
                return match.Label;
            }

            if (match.LabelLookup == SlUrlLabelLookup.KeyBinding)
            {
                // The label shows the bindings of the mode the viewer is in now (LLViewerInput::getMode).
                var mode = names?.KeyboardMode ?? SlKeyBindings.DefaultMode;
                return match.Kind == SlUrlKind.GameController
                    ? SlKeyBindings.GameControllerLabel(match.Url, mode)
                    : SlKeyBindings.KeybindingLabel(match.Url, mode);
            }

            if (match.Id == Guid.Empty)
            {
                return match.LabelLookup switch
                {
                    SlUrlLabelLookup.Group => "(none)",
                    SlUrlLabelLookup.Experience => "(no experience)",
                    SlUrlLabelLookup.Parcel => match.Label,
                    _ => "(nobody)",
                };
            }

            switch (match.LabelLookup)
            {
                case SlUrlLabelLookup.Group:
                    return names?.FindGroupName(match.Id) ?? LoadingLabel;
                case SlUrlLabelLookup.Experience:
                    var experience = names?.FindExperienceName(match.Id);
                    if (experience is null)
                    {
                        return LoadingLabel;
                    }

                    return experience.Length == 0 ? "(untitled experience)" : experience;
                case SlUrlLabelLookup.Parcel:
                    var parcel = names?.FindParcelLabel(match.Id);
                    if (parcel is null)
                    {
                        return match.Label;
                    }

                    return parcel.Length == 0 ? "error" : parcel;
                case SlUrlLabelLookup.Agent:
                    var name = names?.FindAgentName(match.Id, SlUrlLabelLookup.Agent);
                    return name is null ? LoadingLabel : LocalizeAgentLabel(match.Url, name);
                default:
                    return names?.FindAgentName(match.Id, match.LabelLookup) ?? LoadingLabel;
            }
        }

        /// <summary>The label a name link shows until its name arrives (<c>LoadingData</c>).</summary>
        public const string LoadingLabel = "Loading...";

        /// <summary>Prefixes a resident's name by the agent link's verb (<c>localize_slapp_label</c>, llurlentry.cpp:732-768).</summary>
        public static string LocalizeAgentLabel(string url, string fullName)
        {
            if (url.EndsWith("/mute", StringComparison.Ordinal) == true)
            {
                return "Mute " + fullName;
            }

            if (url.EndsWith("/unmute", StringComparison.Ordinal) == true)
            {
                return "Unmute " + fullName;
            }

            if (url.EndsWith("/im", StringComparison.Ordinal) == true)
            {
                return "IM " + fullName;
            }

            if (url.EndsWith("/pay", StringComparison.Ordinal) == true)
            {
                return "Pay " + fullName;
            }

            if (url.EndsWith("/offerteleport", StringComparison.Ordinal) == true)
            {
                return "Offer Teleport to " + fullName;
            }

            if (url.EndsWith("/requestfriend", StringComparison.Ordinal) == true)
            {
                return "Friend Request " + fullName;
            }

            if (url.EndsWith("/removefriend", StringComparison.Ordinal) == true)
            {
                return "Friend Removal " + fullName;
            }

            if (url.EndsWith("/mention", StringComparison.Ordinal) == true)
            {
                return "@" + fullName;
            }

            return fullName;
        }

        /// <summary>
        /// The fast pre-check before any pattern runs (<c>stringHasUrl</c>, llurlregistry.cpp:141-227); it must
        /// stay in step with the entries.
        /// </summary>
        public static bool StringHasUrl(ReadOnlySpan<char> text)
        {
            if (text.Length < 3)
            {
                return false;
            }

            for (var index = 0; index < text.Length; index++)
            {
                var character = text[index];
                if (character == '@')
                {
                    return true;
                }

                if (index + 3 >= text.Length)
                {
                    return false;
                }

                if (character == ':' && text[index + 1] == '/' && text[index + 2] == '/')
                {
                    return true;
                }

                if (character == 'w' && text[index + 1] == 'w' && text[index + 2] == 'w' && text[index + 3] == '.')
                {
                    return true;
                }

                if (character == '.')
                {
                    var suffix = text.Slice(index + 1, 3);
                    if (suffix.SequenceEqual("com") == true
                        || suffix.SequenceEqual("net") == true
                        || suffix.SequenceEqual("org") == true
                        || suffix.SequenceEqual("edu") == true)
                    {
                        return true;
                    }
                }

                if (character == '<')
                {
                    if (index + 7 < text.Length && text[(index + 1)..].StartsWith("nolink", StringComparison.Ordinal) == true)
                    {
                        return true;
                    }

                    if (index + 4 < text.Length && text[(index + 1)..].StartsWith("icon", StringComparison.Ordinal) == true)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        // matchRegex, llurlregistry.cpp:109-139: a trailing '.' or ',' ends a link without being part of it, as does a
        // ')' or ']' with no opening partner inside the link. 'end' is inclusive.
        private static bool TryMatch(string text, int offset, Regex pattern, out int start, out int end)
        {
            start = 0;
            end = 0;
            Match found;
            try
            {
                found = pattern.Match(text, offset);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }

            if (found.Success == false || found.Length == 0)
            {
                return false;
            }

            start = found.Index;
            end = found.Index + found.Length - 1;
            var inner = text.AsSpan(start, end - start);
            if (text[end] == '.' || text[end] == ',')
            {
                end--;
            }
            else if (text[end] == ')' && inner.Contains('(') == false)
            {
                end--;
            }
            else if (text[end] == ']' && inner.Contains('[') == false)
            {
                end--;
            }

            return end >= start;
        }

        private static SlUrlMatch Describe(SlUrlKind kind, string url, int start, long started)
        {
            var link = new SlUrlMatch(
                start,
                url.Length,
                kind,
                EscapeUrl(url),
                Unescape(url),
                string.Empty,
                string.Empty,
                string.Empty,
                Guid.Empty,
                SlUrlUnderline.Always,
                true,
                SlUrlLabelLookup.None);
            switch (kind)
            {
                case SlUrlKind.NoLink:
                    var inner = url.Substring(8, url.Length - 8 - 9);
                    return link with { Url = inner, Label = inner, IsLink = false };
                case SlUrlKind.Icon:
                    return link with { Url = string.Empty, Label = string.Empty, IsLink = false };
                case SlUrlKind.InvalidSlurl:
                    return link with { Label = EscapeUrl(url), Tooltip = Unescape(url) };
                case SlUrlKind.Slurl:
                    return link with
                    {
                        Label = SlurlLabel(url),
                        Tooltip = "Click to view this location's information",
                        Location = AfterToken(url, "/secondlife", skipOne: true),
                    };
                case SlUrlKind.SecondlifeUrl:
                case SlUrlKind.SimpleSecondlifeUrl:
                case SlUrlKind.Http:
                    SplitWebLabel(url, out var label, out var query);
                    return link with
                    {
                        Url = url.Contains("://", StringComparison.Ordinal) == true ? EscapeUrl(url) : "https://" + EscapeUrl(url),
                        Label = label,
                        Query = query,
                        Tooltip = kind == SlUrlKind.Http ? Unescape(url) : kind == SlUrlKind.SecondlifeUrl ? url : string.Empty,
                    };
                case SlUrlKind.HttpLabel:
                case SlUrlKind.SlAppLabel:
                    var target = UrlFromWikiLink(url);
                    var wikiLabel = LabelFromWikiLink(url);
                    var labelled = link with
                    {
                        Url = target,
                        Label = FindFirst(wikiLabel, trusted: false, started) is null ? wikiLabel : target,
                    };
                    if (kind == SlUrlKind.HttpLabel)
                    {
                        return labelled with { Tooltip = target };
                    }

                    // The label hides the target, so the tooltip and underline come from the target's own entry (EXT-4574).
                    var inside = FindFirst(target, trusted: false, started);
                    return labelled with
                    {
                        Tooltip = inside?.Tooltip ?? "Click to run the secondlife:// command",
                        Underline = inside?.Underline ?? SlUrlUnderline.Always,
                        Id = inside?.Id ?? Guid.Empty,
                    };
                case SlUrlKind.AgentCompleteName:
                case SlUrlKind.AgentLegacyName:
                case SlUrlKind.AgentDisplayName:
                case SlUrlKind.AgentUserName:
                    return link with
                    {
                        Id = IdFromAppUrl(url),
                        IsLink = false,
                        LabelLookup = kind switch
                        {
                            SlUrlKind.AgentCompleteName => SlUrlLabelLookup.AgentCompleteName,
                            SlUrlKind.AgentLegacyName => SlUrlLabelLookup.AgentLegacyName,
                            SlUrlKind.AgentDisplayName => SlUrlLabelLookup.AgentDisplayName,
                            _ => SlUrlLabelLookup.AgentUserName,
                        },
                    };
                case SlUrlKind.AgentMention:
                    return link with
                    {
                        Id = IdFromAppUrl(url),
                        Tooltip = AgentTooltip(url),
                        Underline = SlUrlUnderline.Never,
                        LabelLookup = SlUrlLabelLookup.Agent,
                    };
                case SlUrlKind.Agent:
                    return link with
                    {
                        Id = IdFromAppUrl(url),
                        Tooltip = AgentTooltip(url),
                        Underline = url.EndsWith("/about", StringComparison.Ordinal) == true || url.EndsWith("/inspect", StringComparison.Ordinal) == true
                            ? SlUrlUnderline.OnHover
                            : SlUrlUnderline.Always,
                        LabelLookup = SlUrlLabelLookup.Agent,
                    };
                case SlUrlKind.Chat:
                case SlUrlKind.SlApp:
                    return link with { Tooltip = "Click to run the secondlife:// command" };
                case SlUrlKind.Group:
                    return link with
                    {
                        Id = IdFromAppUrl(url),
                        Tooltip = "Click to view this group's description",
                        LabelLookup = SlUrlLabelLookup.Group,
                    };
                case SlUrlKind.Parcel:
                    var parcelPath = SlUri.Parse(url).PathArray;
                    return link with
                    {
                        Id = parcelPath.Count >= 3 && Guid.TryParse(Unescape(parcelPath[2]), out var parcelId) == true ? parcelId : Guid.Empty,
                        Tooltip = "Click to view this parcel's description",
                        LabelLookup = parcelPath.Count >= 3 ? SlUrlLabelLookup.Parcel : SlUrlLabelLookup.None,
                    };
                case SlUrlKind.Teleport:
                    return link with
                    {
                        Label = TeleportLabel(url),
                        Tooltip = "Click to teleport to this location",
                        Location = AfterToken(url, "app/teleport/", skipOne: false),
                    };
                case SlUrlKind.Region:
                    return link with
                    {
                        Label = RegionLabel(url),
                        Tooltip = "Click to view this location's information",
                        Location = SlUri.Parse(url).PathArray is { Count: >= 3 } regionPath ? Unescape(regionPath[2]) : string.Empty,
                    };
                case SlUrlKind.WorldMap:
                    return link with
                    {
                        Label = WorldMapLabel(url),
                        Tooltip = "Click to view this location on a map",
                        Location = AfterToken(url, "app/worldmap/", skipOne: false),
                    };
                case SlUrlKind.ObjectIm:
                    var objectUri = SlUri.Parse(url);
                    var objectQuery = objectUri.QueryMap;
                    return link with
                    {
                        Id = objectUri.PathArray is { Count: >= 3 } objectPath && Guid.TryParse(objectPath[2], out var objectId) == true ? objectId : Guid.Empty,
                        Label = objectQuery.TryGetValue("name", out var objectName) == true ? objectName : Unescape(url),
                        Location = objectQuery.TryGetValue("slurl", out var objectSlurl) == true ? objectSlurl : string.Empty,
                    };
                case SlUrlKind.Place:
                    return link with
                    {
                        Label = PlaceLabel(url),
                        Tooltip = "Click to view this location's information",
                        Location = AfterToken(url, "://", skipOne: false),
                    };
                case SlUrlKind.Inventory:
                    var itemName = AfterToken(url, "name=", skipOne: false);
                    return link with
                    {
                        Id = IdFromAppUrl(url, allowExtraParts: true),
                        Label = Unescape(itemName.Length == 0 ? url : itemName),
                    };
                case SlUrlKind.ExperienceProfile:
                    return link with
                    {
                        Id = IdFromAppUrl(url),
                        LabelLookup = SlUrlLabelLookup.Experience,
                    };
                case SlUrlKind.Keybinding:
                    return link with
                    {
                        Label = SlKeyBindings.KeybindingLabel(url, SlKeyBindings.DefaultMode),
                        Tooltip = SlKeyBindings.Tooltip(url, "/keybinding/"),
                        LabelLookup = SlUrlLabelLookup.KeyBinding,
                    };
                case SlUrlKind.GameController:
                    return link with
                    {
                        Label = SlKeyBindings.GameControllerLabel(url, SlKeyBindings.DefaultMode),
                        Tooltip = SlKeyBindings.Tooltip(url, "/gamecontroller/"),
                        LabelLookup = SlUrlLabelLookup.KeyBinding,
                    };
                case SlUrlKind.Email:
                    var mailto = url.IndexOf("mailto:", StringComparison.Ordinal);
                    return link with
                    {
                        Url = mailto < 0 ? "mailto:" + EscapeUrl(url) : EscapeUrl(url),
                        Label = mailto < 0 ? EscapeUrl(url) : EscapeUrl(url[(mailto + 7)..]),
                        Tooltip = "Click to compose an email",
                    };
                case SlUrlKind.IPv6:
                    Match host;
                    try
                    {
                        host = IPv6Host.Match(url);
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        host = Match.Empty;
                    }

                    return link with
                    {
                        Url = url,
                        Label = host.Success == true ? url[..host.Length] : url,
                        Query = host.Success == true ? url[host.Length..] : string.Empty,
                        Tooltip = "Click to view this web page",
                    };
                default:
                    return link;
            }
        }

        /// <summary>
        /// Runs one entry alone on <paramref name="text"/>, without the registry's trailing-punctuation rule, the way the
        /// official entry tests do (llui/tests/llurlentry_test.cpp, <c>testRegex</c>/<c>testLabel</c>/<c>testLocation</c>).
        /// </summary>
        internal static SlUrlMatch? MatchSingleEntry(SlUrlKind kind, string text)
        {
            var entry = Entries.First(candidate => candidate.Kind == kind);
            var found = entry.Pattern.Match(text);
            return found.Success == true ? Describe(kind, found.Value, found.Index, Stopwatch.GetTimestamp()) : null;
        }

        /// <summary>The keybinding or game control a link names ("push_forward"), without the "?mode=" part.</summary>
        public static string ControlName(string url, string token)
        {
            var start = url.IndexOf(token, StringComparison.Ordinal);
            if (start < 0)
            {
                return string.Empty;
            }

            start += token.Length;
            var end = url.IndexOf("?mode=", StringComparison.Ordinal);
            if (end < 0 || end < start)
            {
                end = url.Length;
            }

            return url[start..end];
        }

        /// <summary>The "?mode=" value of a keybinding link, or empty.</summary>
        public static string ControlMode(string url)
        {
            var start = url.IndexOf("?mode=", StringComparison.Ordinal);
            return start < 0 ? string.Empty : url[(start + 6)..];
        }

        private static string AgentTooltip(string url)
        {
            if (url.EndsWith("/inspect", StringComparison.Ordinal) == true)
            {
                return "Learn more about this Resident";
            }

            if (url.EndsWith("/mute", StringComparison.Ordinal) == true)
            {
                return "Click to mute this Resident";
            }

            if (url.EndsWith("/unmute", StringComparison.Ordinal) == true)
            {
                return "Click to unmute this Resident";
            }

            if (url.EndsWith("/im", StringComparison.Ordinal) == true)
            {
                return "Click to IM this Resident";
            }

            if (url.EndsWith("/pay", StringComparison.Ordinal) == true)
            {
                return "Click to Pay this Resident";
            }

            if (url.EndsWith("/offerteleport", StringComparison.Ordinal) == true)
            {
                return "Click to offer a teleport request to this Resident";
            }

            if (url.EndsWith("/requestfriend", StringComparison.Ordinal) == true)
            {
                return "Click to send a friend request to this Resident";
            }

            return "Click to view this Resident's profile";
        }

        // getIDStringFromUrl, llurlentry.cpp:80-90: the id of /app/{cmd}/{id}/{verb} when the path has exactly four parts.
        private static Guid IdFromAppUrl(string url, bool allowExtraParts = false)
        {
            var path = SlUri.Parse(url).PathArray;
            if ((path.Count == 4 || (allowExtraParts == true && path.Count >= 3)) && Guid.TryParse(path[2], out var id) == true)
            {
                return id;
            }

            return Guid.Empty;
        }

        private static string SlurlLabel(string url)
        {
            var path = SlUri.Parse(url).PathArray;
            return path.Count switch
            {
                5 => $"{Unescape(path[1])} ({path[2]},{path[3]},{path[4]})",
                4 => $"{Unescape(path[1])} ({path[2]},{path[3]})",
                3 => $"{Unescape(path[1])} ({path[2]})",
                2 => Unescape(path[1]),
                _ => url,
            };
        }

        private static string PlaceLabel(string url)
        {
            var uri = SlUri.Parse(url);
            var location = Unescape(uri.HostName);
            var path = uri.PathArray;
            return path.Count switch
            {
                3 => $"{location} ({path[0]},{path[1]},{path[2]})",
                2 => $"{location} ({path[0]},{path[1]})",
                _ => url,
            };
        }

        private static string RegionLabel(string url)
        {
            var path = SlUri.Parse(url).PathArray;
            if (path.Count < 3)
            {
                return url;
            }

            var label = Unescape(path[2]);
            if (path.Count > 3)
            {
                label += " (" + path[3];
                if (path.Count > 4)
                {
                    label += "," + path[4];
                    if (path.Count > 5)
                    {
                        label += "," + path[5];
                    }
                }

                label += ")";
            }

            return label;
        }

        private static string TeleportLabel(string url)
        {
            var uri = SlUri.Parse(url);
            var path = uri.PathArray;
            var host = uri.HostName;
            var label = "Teleport to";
            if (host.Length > 0)
            {
                label += " " + host;
            }

            return path.Count switch
            {
                6 => $"{label} {Unescape(path[2])} ({path[3]},{path[4]},{path[5]})",
                5 => $"{label} {Unescape(path[2])} ({path[3]},{path[4]})",
                4 => $"{label} {Unescape(path[2])} ({path[3]})",
                3 => $"{label} {Unescape(path[2])}",
                _ => url,
            };
        }

        private static string WorldMapLabel(string url)
        {
            var path = SlUri.Parse(url).PathArray;
            if (path.Count < 3)
            {
                return url;
            }

            var x = path.Count > 3 ? path[3] : "128";
            var y = path.Count > 4 ? path[4] : "128";
            var z = path.Count > 5 ? path[5] : "0";
            return $"Show Map for {Unescape(path[2])} ({x},{y},{z})";
        }

        // urlToLabelWithGreyQuery / urlToGreyQuery, llurlentry.cpp:244-278: the label is "scheme://host" with the
        // scheme and host lower-cased, and the port, path, query and fragment follow it in grey.
        private static void SplitWebLabel(string url, out string label, out string query)
        {
            var escaped = EscapeUrl(url);
            var schemeEnd = escaped.IndexOf("://", StringComparison.Ordinal);
            if (schemeEnd < 0)
            {
                label = Unescape(escaped);
                query = string.Empty;
                return;
            }

            var hostStart = schemeEnd + 3;
            var hostEnd = hostStart;
            while (hostEnd < escaped.Length && escaped[hostEnd] is not ('/' or '?' or '#' or ':'))
            {
                hostEnd++;
            }

            var at = escaped.IndexOf('@', hostStart, hostEnd - hostStart);
            var host = escaped[(at < 0 ? hostStart : at + 1)..hostEnd];
            label = Unescape(escaped[..schemeEnd].ToLowerInvariant() + "://" + host.ToLowerInvariant());
            query = Unescape(escaped[hostEnd..]);
        }

        private static string UrlFromWikiLink(string text)
        {
            var end = 0;
            while (end < text.Length && char.IsWhiteSpace(text[end]) == false)
            {
                end++;
            }

            return EscapeUrl(text[1..end]);
        }

        private static string LabelFromWikiLink(string text)
        {
            var start = 0;
            while (start < text.Length && char.IsWhiteSpace(text[start]) == false)
            {
                start++;
            }

            while (start < text.Length && (text[start] == ' ' || text[start] == '\t'))
            {
                start++;
            }

            return Unescape(text.Substring(start, Math.Max(0, text.Length - start - 1)));
        }

        // isWikiLinkCorrect, llurlentry.cpp:186-242: a [url label] link is refused when its label is itself a link, after
        // folding look-alike dots, colons, slashes and 'h's, so a label cannot pose as a different address (SL-15243).
        private static bool IsWikiLinkCorrect(string labelledUrl, long started)
        {
            var folded = LabelFromWikiLink(labelledUrl)
                .Replace("\u200B", string.Empty, StringComparison.Ordinal)
                .Select(character => character switch
                {
                    '\u2024' or '\uFE52' or '\uFF0E' or '\u05C5' => '.',
                    '\u02D0' or '\uFF1A' or '\u2236' or '\uFE55' => ':',
                    '\uFF0F' => '/',
                    '\u04BA' or '\u04BB' => 'h',
                    _ => character,
                })
                .ToArray();
            var label = new string(folded);
            if ((label.Contains(".com", StringComparison.Ordinal) == true || label.Contains("www.", StringComparison.Ordinal) == true)
                && label.Contains("://", StringComparison.Ordinal) == false)
            {
                label = "https://" + label;
            }

            // Out of time counts as a link: the brackets are then shown as written, which hides nothing.
            return FindFirst(label, trusted: false, started) is null && Stopwatch.GetElapsedTime(started) <= ScanBudget;
        }

        // isSLURLvalid, llurlentry.cpp:382-439.
        private static bool IsSlurlValid(string url)
        {
            int expectedParts;
            if (url.Contains(".com/secondlife/", StringComparison.Ordinal) == true)
            {
                expectedParts = 5;
            }
            else if (url.Contains("/app/", StringComparison.Ordinal) == true)
            {
                expectedParts = 6;
            }
            else
            {
                expectedParts = 3;
            }

            var path = SlUri.Parse(url).PathArray;
            var count = path.Count;
            if (count == expectedParts)
            {
                var x = ToInt(path[count - 3]);
                var y = ToInt(path[count - 2]);
                var z = ToInt(path[count - 1]);
                return x >= 0 && x <= 256 && y >= 0 && y <= 256 && z >= 0;
            }

            if (count == expectedParts - 1)
            {
                var x = ToInt(path[count - 2]);
                var y = ToInt(path[count - 1]);
                return x >= 0 && x <= 256 && y >= 0 && y <= 256;
            }

            if (count == expectedParts - 2)
            {
                var x = ToInt(path[count - 1]);
                return x >= 0 && x <= 256;
            }

            return false;
        }

        // LLStringUtil::convertToS32 leaves the value at 0 when the text is not a number.
        private static int ToInt(string text)
        {
            return int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) == true ? value : 0;
        }

        private static string AfterToken(string text, string token, bool skipOne)
        {
            var position = text.IndexOf(token, StringComparison.Ordinal);
            if (position < 0)
            {
                return string.Empty;
            }

            position += token.Length + (skipOne == true ? 1 : 0);
            return position >= text.Length ? string.Empty : text[position..];
        }

        private static string EscapeUrl(string url)
        {
            return SlUri.Escape(url, NoEscapeCharacters);
        }

        private static string Unescape(string url)
        {
            return SlUri.Unescape(url);
        }

        private sealed class Entry
        {
            public Entry(SlUrlKind kind, string pattern, RegexOptions extra = RegexOptions.None)
            {
                Kind = kind;
                Pattern = new Regex(pattern, Options | extra, Timeout);
            }

            public SlUrlKind Kind { get; }

            public Regex Pattern { get; }
        }
    }
}
