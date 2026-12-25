using System.Globalization;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Camera views as text, one a line, to send to someone or to keep: "camera 256123.4 256200.1 26.5 facing 135 up -10 angle 60
    /// after 3". The place is on the grid, so it is right in whatever region it is read.
    /// </summary>
    public static class CameraPathText
    {
        private const double Degree = Math.PI / 180;
        private static readonly string?[] s_words = ["camera", null, null, null, "facing", null, "up", null, "angle", null, "after", null];

        public static string Write(IEnumerable<CameraPathPoint> points) => string.Join(Environment.NewLine, points.Select(Write));

        public static string Write(CameraPathPoint point)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"camera {point.X:0.##} {point.Y:0.##} {point.Z:0.##} facing {point.Yaw / Degree:0.##} up {point.Pitch / Degree:0.##} angle {point.FieldOfView / Degree:0.##} after {point.Seconds:0.##}");
        }

        /// <summary>The views in a text; other lines are passed over.</summary>
        public static IReadOnlyList<CameraPathPoint> Read(string? text)
        {
            var points = new List<CameraPathPoint>();
            foreach (var line in (text ?? string.Empty).Split('\n'))
            {
                if (points.Count < Services.SavedCameraPath.MostPoints && ReadLine(line) is { } point)
                {
                    points.Add(point);
                }
            }

            return points;
        }

        private static CameraPathPoint? ReadLine(string line)
        {
            // A line copied out of a chat has a name or a time before it
            var start = line.IndexOf("camera ", StringComparison.OrdinalIgnoreCase);
            if (start < 0)
            {
                return null;
            }

            var parts = line[start..].Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length < s_words.Length)
            {
                return null;
            }

            var numbers = new List<double>();
            for (var index = 0; index < s_words.Length; index++)
            {
                if (s_words[index] is { } word)
                {
                    if (string.Equals(parts[index], word, StringComparison.OrdinalIgnoreCase) == false)
                    {
                        return null;
                    }
                }
                else if (double.TryParse(parts[index], NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                {
                    numbers.Add(number);
                }
                else
                {
                    return null;
                }
            }

            var point = new CameraPathPoint(
                numbers[0],
                numbers[1],
                numbers[2],
                numbers[3] * Degree,
                Math.Clamp(numbers[4], -90, 90) * Degree,
                numbers[5] * Degree,
                Math.Clamp(numbers[6], CameraPathPoint.ShortestSeconds, CameraPathPoint.LongestSeconds));
            return point.IsUsable() ? point : null;
        }
    }
}
