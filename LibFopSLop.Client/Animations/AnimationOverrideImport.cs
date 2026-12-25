using System.Globalization;

namespace LibFopSLop.Client.Animations
{
    /// <summary>A set read from a notecard, with what could not be used.</summary>
    public sealed record AnimationOverrideImportResult(AnimationOverrideSet Set, IReadOnlyList<string> Problems);

    /// <summary>Reads the forms in which animation overriders are passed around.</summary>
    public static class AnimationOverrideImport
    {
        /// <summary>
        /// Reads an overrider notecard: one state on a line, as <c>[ Walking ]walk 1|walk 2</c>. Names joined by commas
        /// play together, lines that start with # are remarks. The animations are found by name with
        /// <paramref name="find"/>, usually among the items next to the notecard.
        /// </summary>
        public static AnimationOverrideImportResult ReadNotecard(string name, string text, Func<string, OverrideAnimation?> find)
        {
            ArgumentNullException.ThrowIfNull(text);
            ArgumentNullException.ThrowIfNull(find);
            var set = new AnimationOverrideSet { Name = name };
            var problems = new List<string>();
            var number = 0;
            foreach (var row in text.Split('\n'))
            {
                number++;
                var line = row.Trim();
                if (line.Length == 0 || line[0] == '#')
                {
                    continue;
                }

                var end = line.IndexOf(']', StringComparison.Ordinal);
                if (line[0] != '[' || end < 0)
                {
                    problems.Add($"Line {number} does not start with a state in brackets.");
                    continue;
                }

                var stateName = line[1..end].Trim();
                if (OverrideStates.Parse(stateName) is not { } state)
                {
                    problems.Add($"Line {number}: there is no state called \"{stateName}\".");
                    continue;
                }

                foreach (var entry in line[(end + 1)..].Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    if (ReadStep(entry, find, problems) is { } step)
                    {
                        set.For(state).Steps.Add(step);
                    }
                }
            }

            return new AnimationOverrideImportResult(set, problems);
        }

        private static OverrideStep? ReadStep(string entry, Func<string, OverrideAnimation?> find, List<string> problems)
        {
            // An item name may have a comma of its own
            if (find(entry) is { } whole)
            {
                return new OverrideStep(whole);
            }

            var animations = new List<OverrideAnimation>();
            foreach (var name in entry.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (find(name) is { } animation)
                {
                    animations.Add(animation);
                }
                else
                {
                    problems.Add($"The animation \"{name}\" was not found.");
                }
            }

            return animations.Count == 0 ? null : new OverrideStep(animations);
        }

        /// <summary>Applies the options after the name of a set's folder: "Name:SO:SM:DM".</summary>
        public static AnimationOverrideSet ReadSetFolderName(string folderName)
        {
            var parts = folderName.Split(':');
            var options = parts.Skip(1).ToArray();
            return new AnimationOverrideSet
            {
                Name = parts[0].Trim(),
                ReplaceSits = options.Contains("SO"),
                YieldToSeat = options.Contains("SM"),
                NoStandsInMouselook = options.Contains("DM"),
            };
        }

        /// <summary>Applies the options after the name of a state's folder: "Standing:CY:RN:CT30". Null for an unknown state.</summary>
        public static (OverrideState State, double CycleSeconds, bool Random)? ReadStateFolderName(string folderName)
        {
            var parts = folderName.Split(':');
            if (OverrideStates.Parse(parts[0]) is not { } state)
            {
                return null;
            }

            var cycles = false;
            var random = false;
            var seconds = 0.0;
            foreach (var option in parts.Skip(1))
            {
                if (option == "CY")
                {
                    cycles = true;
                }
                else if (option == "RN")
                {
                    random = true;
                }
                else if (option.StartsWith("CT", StringComparison.Ordinal)
                    && double.TryParse(option.AsSpan(2), NumberStyles.Float, CultureInfo.InvariantCulture, out var read)
                    && double.IsFinite(read) && read > 0)
                {
                    seconds = read;
                }
            }

            return (state, cycles ? seconds : 0, cycles && random);
        }

        /// <summary>
        /// Reads a folder inside a state's folder: "Name:OR3" holds animations that play together, at that place in the
        /// list; "Name:TR" is a track, which plays next to the list.
        /// </summary>
        public static (int? Order, bool IsTrack) ReadGroupFolderName(string folderName)
        {
            int? order = null;
            var isTrack = false;
            foreach (var option in folderName.Split(':').Skip(1))
            {
                if (option == "TR")
                {
                    isTrack = true;
                }
                else if (option.StartsWith("OR", StringComparison.Ordinal)
                    && int.TryParse(option.AsSpan(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out var read))
                {
                    order = read;
                }
            }

            return (order, isTrack);
        }
    }
}
