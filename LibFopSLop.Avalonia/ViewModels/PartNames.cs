namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Names for several parts at once: "Leaf #" becomes "Leaf 1", "Leaf 2"; "##" counts 01, 02.</summary>
    public static class PartNames
    {
        /// <summary>The name of the part with this number, counted from 1. Only the first run of # is replaced.</summary>
        public static string For(string pattern, int number)
        {
            var start = pattern.IndexOf('#');
            if (start < 0)
            {
                return pattern;
            }

            var end = start;
            while (end < pattern.Length && pattern[end] == '#')
            {
                end++;
            }

            return $"{pattern[..start]}{number.ToString().PadLeft(end - start, '0')}{pattern[end..]}";
        }
    }
}
