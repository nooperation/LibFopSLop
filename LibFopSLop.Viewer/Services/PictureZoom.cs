using System.Globalization;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>The sums behind the picture viewer: how large a picture is drawn, in what proportions, and where it stays while zooming.</summary>
    public static class PictureZoom
    {
        public const double Smallest = 0.02;
        public const double Largest = 32;

        private static readonly double[] s_steps = [0.02, 0.05, 0.1, 0.17, 0.25, 0.33, 0.5, 0.67, 0.75, 1, 1.5, 2, 3, 4, 6, 8, 12, 16, 24, 32];

        /// <summary>LLPreviewTexture::populateRatioList (llpreviewtexture.cpp:105-134); the first is the picture's own.</summary>
        public static IReadOnlyList<string> Proportions { get; } =
            ["Its own", "1:2", "9:16", "10:16", "2:3", "7:10", "3:4", "1:1", "4:3", "10:7", "3:2", "16:10", "16:9", "2:1"];

        /// <summary>Width by height, or null for the picture's own proportions.</summary>
        public static double? RatioOf(int index)
        {
            if (index <= 0 || index >= Proportions.Count)
            {
                return null;
            }

            var parts = Proportions[index].Split(':');
            return double.Parse(parts[0], CultureInfo.InvariantCulture) / double.Parse(parts[1], CultureInfo.InvariantCulture);
        }

        /// <summary>The size at 100%. Other proportions keep the longer side of the picture, so that nothing gets less detail than it has.</summary>
        public static (double Width, double Height) NaturalSize(double width, double height, double? ratio)
        {
            if (ratio is not { } wanted)
            {
                return (width, height);
            }

            var longer = Math.Max(width, height);
            return wanted >= 1 ? (longer, longer / wanted) : (longer * wanted, longer);
        }

        /// <summary>The zoom that shows the whole picture.</summary>
        public static double Fit(double viewWidth, double viewHeight, double width, double height)
        {
            if (viewWidth <= 0 || viewHeight <= 0 || width <= 0 || height <= 0)
            {
                return 1;
            }

            return Math.Clamp(Math.Min(viewWidth / width, viewHeight / height), Smallest, Largest);
        }

        /// <summary>The next step above or below the present zoom.</summary>
        public static double Step(double zoom, bool isLarger)
        {
            const double same = 0.001;
            return isLarger
                ? s_steps.FirstOrDefault(step => step > zoom + same, Largest)
                : s_steps.LastOrDefault(step => step < zoom - same, Smallest);
        }

        /// <summary>
        /// The scroll position, in one direction, that keeps the point of the picture under the pointer where it is, when
        /// the drawn picture goes from one size to another. A picture smaller than the view stands in its middle.
        /// </summary>
        public static double OffsetAfter(double offset, double pointer, double view, double before, double after)
        {
            if (before <= 0 || after <= view)
            {
                return 0;
            }

            var point = Math.Clamp((offset + pointer - Math.Max(0, (view - before) / 2)) / before, 0, 1);
            return Math.Clamp((point * after) - pointer, 0, after - view);
        }
    }
}
