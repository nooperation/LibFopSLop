using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>What can be set for a place. The volumes are percent, the draw distance metres.</summary>
    public enum PlaceSetting
    {
        DrawDistance,
        AllSounds,
        Music,
        Sounds,
        Ambient,
        Voice,
        People,
    }

    /// <summary>The settings that apply by themselves in a region, or on a parcel of it. They hold for all accounts, as the settings do.</summary>
    public sealed record PlaceSettings(string RegionName, string? ParcelName, Dictionary<PlaceSetting, double> Values)
    {
        public string PlaceText => ParcelName is null ? RegionName : $"{ParcelName}, {RegionName}";

        public string ValuesText => Describe(Values);

        public string AccessibleName => $"{PlaceText}: {ValuesText}";

        public override string ToString() => AccessibleName;

        public bool IsSamePlace(string region, string? parcel) => Same(RegionName, region) && Same(ParcelName, parcel);

        /// <summary>What is set for a place; the parcel goes before its region.</summary>
        public static PlaceSettings? Find(IReadOnlyList<PlaceSettings> places, string region, string parcel)
        {
            return places.FirstOrDefault(place => place.IsSamePlace(region, parcel)) ?? places.FirstOrDefault(place => place.IsSamePlace(region, null));
        }

        public static string Describe(IEnumerable<KeyValuePair<PlaceSetting, double>> values)
        {
            return string.Join(", ", values.OrderBy(static pair => pair.Key).Select(static pair => Describe(pair.Key, pair.Value)));
        }

        /// <summary>A value in its range, from a file or a slider.</summary>
        public static double Clean(PlaceSetting setting, double value)
        {
            return setting switch
            {
                PlaceSetting.DrawDistance => Math.Clamp(Math.Round(value), 32, 1024),
                PlaceSetting.People => Math.Clamp(Math.Round(value), 0, (double)ShownPeople.Nobody),
                _ => Math.Clamp(Math.Round(value), 0, 100),
            };
        }

        public static bool IsValid(PlaceSettings? place)
        {
            return place is { RegionName.Length: > 0, Values.Count: > 0 }
                && place.Values.All(static pair => Enum.IsDefined(pair.Key) && double.IsFinite(pair.Value));
        }

        private static string Describe(PlaceSetting setting, double value)
        {
            return setting switch
            {
                PlaceSetting.DrawDistance => value == 0 ? "draw distance by the quality" : $"draw distance {value:0} m",
                PlaceSetting.AllSounds => $"all sounds {value:0} %",
                PlaceSetting.Music => $"music {value:0} %",
                PlaceSetting.Sounds => $"sounds in the world {value:0} %",
                PlaceSetting.Ambient => $"wind and water {value:0} %",
                PlaceSetting.Voice => $"voice {value:0} %",
                _ => (ShownPeople)(int)value switch
                {
                    ShownPeople.Friends => "only friends drawn",
                    ShownPeople.Nobody => "nobody else drawn",
                    _ => "everybody drawn",
                },
            };
        }

        private static bool Same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A value that is in force because of a place, and the one from before, which comes back afterwards.</summary>
    public readonly record struct PlaceLoan(double Lent, double Before)
    {
        /// <summary>
        /// What happens on arriving somewhere. What the user changed meanwhile stays: then there is nothing to give back.
        /// </summary>
        /// <param name="loans">The loans so far; brought up to date.</param>
        /// <returns>The values to set now.</returns>
        public static Dictionary<PlaceSetting, double> Arrive(
            Dictionary<PlaceSetting, PlaceLoan> loans,
            IReadOnlyDictionary<PlaceSetting, double>? place,
            Func<PlaceSetting, double> current)
        {
            var changes = new Dictionary<PlaceSetting, double>();
            foreach (var setting in Enum.GetValues<PlaceSetting>())
            {
                var now = current(setting);
                PlaceLoan? loan = loans.TryGetValue(setting, out var known) && Same(known.Lent, now) ? known : null;
                loans.Remove(setting);
                if (place is not null && place.TryGetValue(setting, out var wanted))
                {
                    if (Same(wanted, now) == false)
                    {
                        changes[setting] = wanted;
                        loans[setting] = new PlaceLoan(wanted, loan?.Before ?? now);
                    }
                    else if (loan is { } kept)
                    {
                        loans[setting] = kept;
                    }
                }
                else if (loan is { } over && Same(over.Before, now) == false)
                {
                    changes[setting] = over.Before;
                }
            }

            return changes;
        }

        private static bool Same(double left, double right) => Math.Abs(left - right) < 0.5;
    }
}
