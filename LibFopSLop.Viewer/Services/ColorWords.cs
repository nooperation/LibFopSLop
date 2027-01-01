namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A colour in words, for those who cannot see it or cannot tell it from others.</summary>
    public static class ColorWords
    {
        /// <param name="rgb">0xRRGGBB.</param>
        public static string Of(uint rgb)
        {
            var (red, green, blue) = (((rgb >> 16) & 0xFF) / 255d, ((rgb >> 8) & 0xFF) / 255d, (rgb & 0xFF) / 255d);
            var (most, least) = (Math.Max(red, Math.Max(green, blue)), Math.Min(red, Math.Min(green, blue)));
            var (light, spread) = ((most + least) / 2, most - least);
            if (light < 0.06)
            {
                return "black";
            }

            if (light > 0.96)
            {
                return "white";
            }

            var depth = light switch { < 0.3 => "dark ", > 0.7 => "light ", _ => string.Empty };
            if (spread < 0.08)
            {
                return depth + "grey";
            }

            var hue = 60 * (most == red ? (green - blue) / spread : most == green ? ((blue - red) / spread) + 2 : ((red - green) / spread) + 4);
            hue = hue < 0 ? hue + 360 : hue;
            var name = hue switch
            {
                < 15 => "red",
                < 45 => light < 0.35 ? "brown" : "orange",
                < 70 => light < 0.3 ? "olive" : "yellow",
                < 160 => "green",
                < 200 => "turquoise",
                < 255 => "blue",
                < 290 => "violet",
                < 345 => "pink",
                _ => "red",
            };
            if (name is "brown" or "olive")
            {
                return name;
            }

            return depth + (spread < 0.25 && depth.Length == 0 ? "greyish " : string.Empty) + name;
        }
    }
}
