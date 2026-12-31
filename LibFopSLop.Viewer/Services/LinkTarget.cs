using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// What a Second Life link from another app is about: a place, a person or a group. Only that is taken from it; what else
    /// it asks for (pay, befriend, teleport somebody) is left to the user, who sees it on the page of the person.
    /// </summary>
    /// <param name="Place">Null for a person or a group.</param>
    /// <param name="Id">Of the person or the group.</param>
    public sealed record LinkTarget(LinkedPlace? Place, Guid Id, bool IsGroup)
    {
        /// <summary>Null when the link is about none of them, or not a link of Second Life.</summary>
        public static LinkTarget? Of(string? text)
        {
            if (string.IsNullOrEmpty(text) || OutsideLinks.IsLink(text) == false)
            {
                return null;
            }

            if (LinkedPlace.Of(text) is { } place)
            {
                return new LinkTarget(place, Guid.Empty, false);
            }

            var link = SlUrl.Parse(text);
            if (link.Type != SlUrlType.App || link.AppPath.Count == 0 || Guid.TryParse(link.AppPath[0], out var id) == false || id == Guid.Empty)
            {
                return null;
            }

            return link.AppCommand.ToLowerInvariant() switch
            {
                "agent" => new LinkTarget(null, id, false),
                "group" => new LinkTarget(null, id, true),
                _ => null,
            };
        }
    }
}
