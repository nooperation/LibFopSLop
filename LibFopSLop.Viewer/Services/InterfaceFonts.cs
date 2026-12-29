using Avalonia;
using Avalonia.Media;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>The font of the interface and the chat.</summary>
    public static class InterfaceFonts
    {
        private const string ResourceName = "ContentControlThemeFontFamily";
        private static readonly string[] s_pictureFonts = ["dings", "Symbol", "Marlett", "MDL2", "Icons", "Emoji", "Barcode"];

        private static string _applied = string.Empty;

        /// <summary>The fonts of this computer that can be read, by name.</summary>
        public static IReadOnlyList<string> List()
        {
            return Readable(FontManager.Current.SystemFonts.Select(static font => font.Name));
        }

        /// <summary>Leaves out the fonts made of pictures: an interface in one could not be read to change it back.</summary>
        public static IReadOnlyList<string> Readable(IEnumerable<string> names)
        {
            return
            [
                .. names
                    .Where(static name => string.IsNullOrWhiteSpace(name) == false && name[0] != '@' && s_pictureFonts.Any(part => name.Contains(part, StringComparison.OrdinalIgnoreCase)) == false)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Order(StringComparer.CurrentCultureIgnoreCase),
            ];
        }

        public static FontFamily Family(string name) => name.Length == 0 ? FontFamily.Default : new FontFamily(name);

        /// <summary>Shows all windows in a font; an empty name is the usual one, as is the name of a font that was removed.</summary>
        public static void Apply(string name)
        {
            if (Application.Current is not { } app)
            {
                return;
            }

            if (name.Length > 0 && FontManager.Current.SystemFonts.Any(font => string.Equals(font.Name, name, StringComparison.OrdinalIgnoreCase)) == false)
            {
                name = string.Empty;
            }

            if (name == _applied)
            {
                return;
            }

            _applied = name;
            if (name.Length == 0)
            {
                app.Resources.Remove(ResourceName);
            }
            else
            {
                app.Resources[ResourceName] = Family(name);
            }
        }
    }
}
