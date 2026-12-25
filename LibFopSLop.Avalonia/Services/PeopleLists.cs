namespace LibFopSLop.Avalonia.Services
{
    /// <summary>The user's own lists of people, such as "Builders". A person can be on several. Kept on this computer only.</summary>
    public static class PeopleLists
    {
        public const int MostNameLength = 40;

        public static string CleanName(string? name)
        {
            var clean = string.Concat((name ?? string.Empty).Where(static letter => char.IsControl(letter) == false)).Trim();
            return clean.Length > MostNameLength ? clean[..MostNameLength].TrimEnd() : clean;
        }

        public static IReadOnlyList<string> Names(Dictionary<string, List<Guid>> lists)
            => lists.Keys.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();

        /// <summary>The stored name of a list, however its letters are typed; null when there is none.</summary>
        public static string? Find(Dictionary<string, List<Guid>> lists, string? name)
        {
            var clean = CleanName(name);
            return lists.Keys.FirstOrDefault(known => string.Equals(known, clean, StringComparison.CurrentCultureIgnoreCase));
        }

        /// <summary>Puts people on a list, which is made when it is not there yet; the name it has, or null for an empty name.</summary>
        public static string? Add(Dictionary<string, List<Guid>> lists, string? name, IEnumerable<Guid> people)
        {
            var known = Find(lists, name) ?? CleanName(name);
            if (known.Length == 0)
            {
                return null;
            }

            if (lists.TryGetValue(known, out var members) == false)
            {
                lists[known] = members = [];
            }

            members.AddRange(people.Where(person => person != Guid.Empty).Distinct().Except(members).ToArray());
            return known;
        }

        public static void Remove(Dictionary<string, List<Guid>> lists, string name, IEnumerable<Guid> people)
        {
            if (Find(lists, name) is { } known)
            {
                var gone = people.ToHashSet();
                lists[known].RemoveAll(gone.Contains);
            }
        }

        /// <summary>Whether someone's coming and going is told: with a list chosen only for those on it. A list that is gone chooses nobody out.</summary>
        public static bool IsWatched(Dictionary<string, List<Guid>> lists, string? watched, Guid person)
            => string.IsNullOrEmpty(watched) || lists.TryGetValue(watched, out var members) == false || members.Contains(person);

        /// <summary>The colour of everyone who is on a list with one, as 0xRRGGBB. On several, the first list by name decides.</summary>
        public static Dictionary<Guid, uint> ColorsOfPeople(Dictionary<string, List<Guid>> lists, Dictionary<string, string> colors)
        {
            var people = new Dictionary<Guid, uint>();
            foreach (var name in Names(lists))
            {
                if (colors.TryGetValue(name, out var color) == false || new PersonLabel(string.Empty, color).Rgb is not { } rgb)
                {
                    continue;
                }

                foreach (var person in lists[name])
                {
                    people.TryAdd(person, rgb);
                }
            }

            return people;
        }

        /// <summary>False when the new name is empty or belongs to another list.</summary>
        public static bool Rename(Dictionary<string, List<Guid>> lists, string name, string? newName)
        {
            var clean = CleanName(newName);
            if (Find(lists, name) is not { } known || clean.Length == 0 || (Find(lists, clean) is { } taken && taken != known))
            {
                return false;
            }

            var members = lists[known];
            lists.Remove(known);
            lists[clean] = members;
            return true;
        }

        /// <summary>Settings written by hand can hold anything.</summary>
        public static Dictionary<string, List<Guid>> Repair(Dictionary<string, List<Guid>>? lists)
        {
            var repaired = new Dictionary<string, List<Guid>>();
            foreach (var (name, members) in lists ?? [])
            {
                Add(repaired, name, members ?? []);
            }

            return repaired;
        }
    }
}
