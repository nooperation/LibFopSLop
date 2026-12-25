namespace LibFopSLop.Avalonia.Services
{
    public enum LineChange
    {
        Same,
        Removed,
        Added,

        /// <summary>Stands for lines that are the same in both and are not shown.</summary>
        Skipped,
    }

    /// <summary>A line of a comparison with its number in the old and the new text, 0 where it is not in that text.</summary>
    public sealed record ComparedLine(LineChange Change, int OldNumber, int NewNumber, string Text);

    /// <summary>Compares two texts line by line.</summary>
    public static class TextComparison
    {
        /// <summary>Above this many pairs of lines the changed part is shown as replaced altogether.</summary>
        private const long MostPairs = 16_000_000;

        public static IReadOnlyList<ComparedLine> Compare(string before, string after)
        {
            var old = Lines(before);
            var now = Lines(after);
            var start = 0;
            while (start < old.Length && start < now.Length && old[start] == now[start])
            {
                start++;
            }

            var end = 0;
            while (end < old.Length - start && end < now.Length - start && old[^(end + 1)] == now[^(end + 1)])
            {
                end++;
            }

            var result = new List<ComparedLine>(Math.Max(old.Length, now.Length));
            for (var line = 0; line < start; line++)
            {
                result.Add(new ComparedLine(LineChange.Same, line + 1, line + 1, old[line]));
            }

            CompareMiddle(old, now, start, old.Length - end, now.Length - end, result);
            for (var line = end; line > 0; line--)
            {
                result.Add(new ComparedLine(LineChange.Same, old.Length - line + 1, now.Length - line + 1, old[^line]));
            }

            return result;
        }

        /// <summary>Leaves out the lines that are far from any change.</summary>
        public static IReadOnlyList<ComparedLine> Fold(IReadOnlyList<ComparedLine> lines, int around = 3)
        {
            var near = new bool[lines.Count];
            for (var index = 0; index < lines.Count; index++)
            {
                if (lines[index].Change != LineChange.Same)
                {
                    Array.Fill(near, true, Math.Max(0, index - around), Math.Min(lines.Count - 1, index + around) - Math.Max(0, index - around) + 1);
                }
            }

            var result = new List<ComparedLine>();
            for (var index = 0; index < lines.Count;)
            {
                if (near[index])
                {
                    result.Add(lines[index++]);
                    continue;
                }

                var first = index;
                while (index < lines.Count && near[index] == false)
                {
                    index++;
                }

                result.Add(index - first == 1
                    ? lines[first]
                    : new ComparedLine(LineChange.Skipped, 0, 0, $"{index - first} lines are the same"));
            }

            return result;
        }

        private static string[] Lines(string text) => text.Length == 0 ? [] : text.ReplaceLineEndings("\n").Split('\n');

        /// <summary>The longest common subsequence of the lines between the equal beginning and end.</summary>
        private static void CompareMiddle(string[] old, string[] now, int start, int oldEnd, int newEnd, List<ComparedLine> result)
        {
            var rows = oldEnd - start;
            var columns = newEnd - start;
            var common = (long)rows * columns <= MostPairs ? new int[rows + 1, columns + 1] : null;
            for (var row = rows - 1; common is not null && row >= 0; row--)
            {
                for (var column = columns - 1; column >= 0; column--)
                {
                    common[row, column] = old[start + row] == now[start + column]
                        ? common[row + 1, column + 1] + 1
                        : Math.Max(common[row + 1, column], common[row, column + 1]);
                }
            }

            var (left, right) = (0, 0);
            while (left < rows || right < columns)
            {
                if (common is not null && left < rows && right < columns && old[start + left] == now[start + right])
                {
                    result.Add(new ComparedLine(LineChange.Same, start + left + 1, start + right + 1, old[start + left]));
                    left++;
                    right++;
                }
                else if (left < rows && (common is null || right == columns || common[left + 1, right] >= common[left, right + 1]))
                {
                    result.Add(new ComparedLine(LineChange.Removed, start + left + 1, 0, old[start + left]));
                    left++;
                }
                else
                {
                    result.Add(new ComparedLine(LineChange.Added, 0, start + right + 1, now[start + right]));
                    right++;
                }
            }
        }
    }
}
