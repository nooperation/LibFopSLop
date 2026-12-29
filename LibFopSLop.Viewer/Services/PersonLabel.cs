using System.Globalization;
using System.Text.Json.Serialization;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A private name and colour the user gave a resident. Kept on this computer; nobody else sees it.</summary>
    public sealed record PersonLabel(string Name, string Color)
    {
        /// <summary>Colours that read on light and dark chat and on the dark name tag bubble; the first means none.</summary>
        public static IReadOnlyList<(string Name, string Hex)> Colors { get; } =
        [
            ("No color", ""),
            ("Red", "#E05252"),
            ("Orange", "#D9822B"),
            ("Yellow", "#C9A227"),
            ("Green", "#3FA35A"),
            ("Teal", "#2B9C9C"),
            ("Blue", "#4A8FE0"),
            ("Purple", "#9A6BD8"),
            ("Pink", "#D65FA3"),
        ];

        [JsonIgnore]
        public bool IsEmpty => string.IsNullOrWhiteSpace(Name) && Rgb is null;

        /// <summary>The colour as 0xRRGGBB, or null when there is none or the stored text is not one.</summary>
        [JsonIgnore]
        public uint? Rgb => Color is { Length: 7 } && Color[0] == '#'
            && uint.TryParse(Color.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb) ? rgb : null;

        /// <summary>The label with the account name behind it, so a label never hides who someone is.</summary>
        public string Decorate(string formattedName, string? username, string legacyName)
        {
            if (string.IsNullOrWhiteSpace(Name))
            {
                return formattedName;
            }

            var account = string.IsNullOrWhiteSpace(username) ? WithoutDefaultLastName(legacyName) : username;
            return string.IsNullOrWhiteSpace(account) ? Name : $"{Name} ({account})";
        }

        private static string WithoutDefaultLastName(string legacyName)
        {
            const string DefaultLastName = " Resident";
            return legacyName.EndsWith(DefaultLastName, StringComparison.Ordinal) ? legacyName[..^DefaultLastName.Length] : legacyName;
        }
    }
}
