using System.Globalization;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>What the memory of the process belongs to, as Linux and Android tell it (/proc/self/smaps). Only the app itself may ask on a phone.</summary>
    internal static class MemoryMaps
    {
        internal sealed record Mapping(string Name, string Access, long Kilobytes, long ProportionalKilobytes, long DirtyKilobytes);

        internal static object? Capture(int top)
        {
            if (OperatingSystem.IsLinux() == false && OperatingSystem.IsAndroid() == false)
            {
                return null;
            }

            var mappings = Parse(File.ReadLines("/proc/self/smaps"));
            return new
            {
                byName = mappings
                    .GroupBy(static mapping => (mapping.Name, mapping.Access))
                    .Select(static group => new
                    {
                        name = group.Key.Name,
                        access = group.Key.Access,
                        count = group.Count(),
                        proportionalKilobytes = group.Sum(static mapping => mapping.ProportionalKilobytes),
                        dirtyKilobytes = group.Sum(static mapping => mapping.DirtyKilobytes),
                    })
                    .OrderByDescending(static group => group.proportionalKilobytes)
                    .Take(top),
                largest = mappings.OrderByDescending(static mapping => mapping.ProportionalKilobytes).Take(top),
            };
        }

        internal static List<Mapping> Parse(IEnumerable<string> lines)
        {
            var mappings = new List<Mapping>();
            foreach (var line in lines)
            {
                var parts = line.Split(' ', 6, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                {
                    continue;
                }

                if (parts[0].EndsWith(':') == false)
                {
                    mappings.Add(new Mapping(parts.Length == 6 ? parts[5].Trim() : "(no name)", parts[1], 0, 0, 0));
                    continue;
                }

                if (mappings.Count == 0 || long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var kilobytes) == false)
                {
                    continue;
                }

                var mapping = mappings[^1];
                mappings[^1] = parts[0] switch
                {
                    "Size:" => mapping with { Kilobytes = kilobytes },
                    "Pss:" => mapping with { ProportionalKilobytes = kilobytes },
                    "Private_Dirty:" => mapping with { DirtyKilobytes = kilobytes },
                    _ => mapping,
                };
            }

            return mappings;
        }
    }
}
