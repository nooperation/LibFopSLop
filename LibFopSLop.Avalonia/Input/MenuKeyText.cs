using Avalonia.Data.Converters;
using Avalonia.Input;

namespace LibFopSLop.Avalonia.Input
{
    /// <summary>The key beside a menu entry in the names the viewer uses everywhere: Avalonia's own text is "Ctrl+Oem3" for Ctrl+`.</summary>
    public static class MenuKeyText
    {
        public static readonly IValueConverter Converter = new FuncValueConverter<KeyGesture?, string>(static gesture => Of(gesture));

        internal static string Of(KeyGesture? gesture)
        {
            return gesture is null || gesture.Key == Key.None ? string.Empty : new KeyChord(gesture.Key, gesture.KeyModifiers).ToString();
        }
    }
}
