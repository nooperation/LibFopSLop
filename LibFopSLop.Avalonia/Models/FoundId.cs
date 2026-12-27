using System.Numerics;
using System.Text.RegularExpressions;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Models
{
    /// <summary>What can be done with something found by its ID.</summary>
    public enum FoundIdAction
    {
        None,
        Profile,
        Group,
        Details,
        LookAt,
        ShowItem,
        ShowFolder,
        View,
        Play,
        Place,
        Experience,
    }

    /// <summary>One thing that has an ID: what it is, its name and how it is opened.</summary>
    public sealed partial record FoundId(string Kind, string Name, FoundIdAction Action, Guid Id)
    {
        /// <summary>Where an object is that <see cref="FoundIdAction.LookAt"/> shows.</summary>
        public Vector3 Position { get; init; }

        public string ActionText => Action switch
        {
            FoundIdAction.Profile => "Profile",
            FoundIdAction.Group => "Group",
            FoundIdAction.Details => "Details",
            FoundIdAction.LookAt => "Look at",
            FoundIdAction.ShowItem or FoundIdAction.ShowFolder => "Show in inventory",
            FoundIdAction.View => "View",
            FoundIdAction.Play => "Play for me",
            FoundIdAction.Place => "Show place",
            FoundIdAction.Experience => "Experience",
            _ => "Open",
        };

        public override string ToString() => Name.Length == 0 ? Kind : $"{Kind}: {Name}";

        /// <summary>A parcel; null when the grid's answer names no region, which is how it answers for one that is gone.</summary>
        public static FoundId? OfPlace(Guid id, ParcelInfo place)
        {
            return place.SimName.Length == 0
                ? null
                : new FoundId("Place", place.Name.Length == 0 ? place.SimName : $"{place.Name}, {place.SimName}", FoundIdAction.Place, id);
        }

        /// <summary>The first ID in a text, which may be a link or a line of a script; null without one.</summary>
        public static Guid? FirstIn(string? text)
        {
            foreach (Match match in Pattern().Matches(text ?? string.Empty))
            {
                if (Guid.TryParse(match.Value, out var id) && id != Guid.Empty)
                {
                    return id;
                }
            }

            return null;
        }

        [GeneratedRegex("(?<![0-9a-zA-Z])([0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}|[0-9a-fA-F]{32})(?![0-9a-zA-Z])", RegexOptions.CultureInvariant)]
        private static partial Regex Pattern();
    }
}
