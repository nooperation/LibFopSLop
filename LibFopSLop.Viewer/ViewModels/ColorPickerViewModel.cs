using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// The official colour picker floater (LLFloaterColorPicker, llfloatercolorpicker.cpp): a hue/saturation square at
    /// luminance 0.5, a luminance strip, RGB (0-255), HSL (0-360 / 0-100 / 0-100) and hex entry, the original and current
    /// swatches, a 16x4 palette (the top two rows fixed, the bottom two user slots) and "Apply now". Colours are 0..1.
    /// </summary>
    public sealed class ColorPickerViewModel : ObservableObject
    {
        public const int PaletteColumns = 16;
        public const int PaletteRows = 4;
        public const int FixedPaletteEntries = 32;

        // ColorPaletteEntry01-32 (skins/default/colors.xml, references resolved); 33-64 have no entry and default to grey.
        private static readonly uint[] s_fixedPalette =
        [
            0x000000, 0x808080, 0x800000, 0x808000, 0x008000, 0x008080, 0x000080, 0x800080,
            0x808000, 0x004040, 0x0080FF, 0x004080, 0x8000FF, 0x804000, 0xFFFFFF, 0xFFFFC9,
            0xFFFFFF, 0xBFBFBF, 0xFF0000, 0xFFFF00, 0x00FF00, 0x00FFFF, 0x0000FF, 0xFF00FF,
            0xFFFF80, 0x00FF80, 0x80FFFF, 0x8080FF, 0xFF0080, 0xFF8000, 0xFFFFFF, 0xFFFFFF,
        ];

        private float _red;
        private float _green;
        private float _blue;
        private float _hue;
        private float _saturation;
        private float _luminance;
        private bool _applyImmediately;

        public ColorPickerViewModel(float red, float green, float blue, IReadOnlyList<uint>? customPalette = null, bool applyImmediately = true)
        {
            OriginalRed = Math.Clamp(red, 0, 1);
            OriginalGreen = Math.Clamp(green, 0, 1);
            OriginalBlue = Math.Clamp(blue, 0, 1);
            _applyImmediately = applyImmediately;
            for (var index = 0; index < PaletteColumns * PaletteRows; index++)
            {
                var rgb = index < FixedPaletteEntries
                    ? s_fixedPalette[index]
                    : customPalette is not null && index - FixedPaletteEntries < customPalette.Count ? customPalette[index - FixedPaletteEntries] : 0x808080u;
                Palette.Add(new ColorPaletteEntry(index, rgb));
            }

            SetRgbCore(OriginalRed, OriginalGreen, OriginalBlue);
        }

        /// <summary>Raised on every change of the current colour while "Apply now" is on (onColorSelect / apply immediately).</summary>
        public event Action<float, float, float>? ColorChanged;

        /// <summary>Raised when a user palette slot is overwritten with the current colour, with the 32 user slots.</summary>
        public event Action<IReadOnlyList<uint>>? CustomPaletteChanged;

        public float OriginalRed { get; }

        public float OriginalGreen { get; }

        public float OriginalBlue { get; }

        public float Red => _red;

        public float Green => _green;

        public float Blue => _blue;

        /// <summary>Hue 0..1 (the square's x).</summary>
        public float Hue => _hue;

        /// <summary>Saturation 0..1 (the square's y, bottom 0).</summary>
        public float Saturation => _saturation;

        /// <summary>Luminance 0..1 (the strip, bottom 0).</summary>
        public float Luminance => _luminance;

        public ObservableCollection<ColorPaletteEntry> Palette { get; } = [];

        public Color OriginalColor => ToColor(OriginalRed, OriginalGreen, OriginalBlue);

        public Color CurrentColor => ToColor(_red, _green, _blue);

        public string CurrentColorWords => Services.ColorWords.Of(CurrentColor.ToUInt32() & 0xFFFFFF);

        public bool IsChanged => _red != OriginalRed || _green != OriginalGreen || _blue != OriginalBlue;

        private bool _isPipetteActive;

        /// <summary>Raised when the pipette is switched on; the owner arms the world pick and calls <see cref="ApplyPipette"/>.</summary>
        public event Action? PipetteRequested;

        /// <summary>Raised when the pipette is switched off before it picked.</summary>
        public event Action? PipetteCancelled;

        /// <summary>The pipette toggle (LLFloaterColorPicker::onClickPipette): the next world click picks a face colour.</summary>
        public bool IsPipetteActive
        {
            get => _isPipetteActive;
            set
            {
                if (SetProperty(ref _isPipetteActive, value))
                {
                    if (value)
                    {
                        PipetteRequested?.Invoke();
                    }
                    else
                    {
                        PipetteCancelled?.Invoke();
                    }
                }
            }
        }

        /// <summary>The pipette's result (onColorSelect): a picked face colour becomes current; null (a miss) keeps it.</summary>
        public void ApplyPipette(System.Numerics.Vector4? color)
        {
            _isPipetteActive = false;
            OnPropertyChanged(nameof(IsPipetteActive));
            if (color is { } picked)
            {
                SetRgb(picked.X, picked.Y, picked.Z);
            }
        }

        /// <summary>"Apply now" (ApplyColorImmediately): every change previews on the owner.</summary>
        public bool ApplyImmediately
        {
            get => _applyImmediately;
            set
            {
                if (SetProperty(ref _applyImmediately, value) && value)
                {
                    ColorChanged?.Invoke(_red, _green, _blue);
                }
            }
        }

        public double RedValue
        {
            get => Math.Round(_red * 255);
            set => SetRgb((float)(Math.Clamp(value, 0, 255) / 255), _green, _blue);
        }

        public double GreenValue
        {
            get => Math.Round(_green * 255);
            set => SetRgb(_red, (float)(Math.Clamp(value, 0, 255) / 255), _blue);
        }

        public double BlueValue
        {
            get => Math.Round(_blue * 255);
            set => SetRgb(_red, _green, (float)(Math.Clamp(value, 0, 255) / 255));
        }

        public double HueValue
        {
            get => Math.Round(_hue * 360, 1);
            set => SetHsl((float)(Math.Clamp(value, 0, 360) / 360), _saturation, _luminance);
        }

        public double SaturationValue
        {
            get => Math.Round(_saturation * 100, 1);
            set => SetHsl(_hue, (float)(Math.Clamp(value, 0, 100) / 100), _luminance);
        }

        public double LuminanceValue
        {
            get => Math.Round(_luminance * 100, 1);
            set => SetHsl(_hue, _saturation, (float)(Math.Clamp(value, 0, 100) / 100));
        }

        /// <summary>rgbFloatToHex / isValidHexColor: six hex digits, '#' optional.</summary>
        public string Hex
        {
            get => string.Create(CultureInfo.InvariantCulture, $"{ToByte(_red):X2}{ToByte(_green):X2}{ToByte(_blue):X2}");
            set
            {
                var text = (value ?? string.Empty).Trim().TrimStart('#');
                if (text.Length == 6 && uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
                {
                    SetRgb(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f);
                }
            }
        }

        /// <summary>selectCurRgb: RGB wins; HSL is derived (LLColor3::calcHSL).</summary>
        public void SetRgb(float red, float green, float blue)
        {
            SetRgbCore(Math.Clamp(red, 0, 1), Math.Clamp(green, 0, 1), Math.Clamp(blue, 0, 1));
            Changed();
        }

        /// <summary>selectCurHsl: HSL wins; RGB is derived (hslToRgb). Keeps the hue when saturation or luminance hits an end.</summary>
        public void SetHsl(float hue, float saturation, float luminance)
        {
            _hue = Math.Clamp(hue, 0, 1);
            _saturation = Math.Clamp(saturation, 0, 1);
            _luminance = Math.Clamp(luminance, 0, 1);
            HslToRgb(_hue, _saturation, _luminance, out _red, out _green, out _blue);
            Changed();
        }

        /// <summary>A click in the palette selects that entry's colour.</summary>
        public void SelectPalette(int index)
        {
            if ((uint)index < (uint)Palette.Count)
            {
                var rgb = Palette[index].Rgb;
                SetRgb(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f);
            }
        }

        /// <summary>Dropping the current swatch on a user slot stores it (handleMouseUp over the palette, rows 3-4 here).</summary>
        public bool StorePalette(int index)
        {
            if (index < FixedPaletteEntries || index >= Palette.Count)
            {
                return false;
            }

            Palette[index].Rgb = (uint)(ToByte(_red) << 16 | ToByte(_green) << 8 | ToByte(_blue));
            CustomPaletteChanged?.Invoke(Palette.Skip(FixedPaletteEntries).Select(entry => entry.Rgb).ToArray());
            return true;
        }

        /// <summary>The "Copy as..." choices, in the official combo order (index 0 is the prompt).</summary>
        public static IReadOnlyList<string> CopyFormats { get; } = ["Copy as...", "LSL", "HEX", "RGB", "HSL", "CMYK"];

        /// <summary>
        /// LLFloaterColorPicker::onCopyColor (llfloatercolorpicker.cpp:1179-1247): LSL &lt;0.571, 0.929, 0.585&gt;, HEX #92ED95,
        /// RGB (146, 237, 149), HSL (122°, 71%, 75%), CMYK (38%, 0%, 37%, 7%); empty for the prompt.
        /// </summary>
        public string FormatColor(int format)
        {
            static string Lsl(float value) => (value < 0.001f ? 0.0 : value).ToString("G3", CultureInfo.InvariantCulture);
            static int Round(float value, float scale) => (int)((value * scale) + 0.5f);
            switch (format)
            {
                case 1:
                    return $"<{Lsl(_red)}, {Lsl(_green)}, {Lsl(_blue)}>";
                case 2:
                    return "#" + Hex;
                case 3:
                    return string.Create(CultureInfo.InvariantCulture, $"({Round(_red, 255)}, {Round(_green, 255)}, {Round(_blue, 255)})");
                case 4:
                    return string.Create(CultureInfo.InvariantCulture, $"({Round(_hue, 360)}\u00B0, {Round(_saturation, 100)}%, {Round(_luminance, 100)}%)");
                case 5:
                    var black = 1f - Math.Max(_red, Math.Max(_green, _blue));
                    float Ink(float channel) => black == 1f ? 0f : (1f - channel - black) / (1f - black);
                    return string.Create(CultureInfo.InvariantCulture, $"({Round(Ink(_red), 100)}%, {Round(Ink(_green), 100)}%, {Round(Ink(_blue), 100)}%, {Round(black, 100)}%)");
                default:
                    return string.Empty;
            }
        }

        /// <summary>hslToRgb (llfloatercolorpicker.cpp:312-337).</summary>
        public static void HslToRgb(float hue, float saturation, float luminance, out float red, out float green, out float blue)
        {
            if (saturation < 0.00001f)
            {
                red = green = blue = luminance;
                return;
            }

            var second = luminance < 0.5f ? luminance * (1f + saturation) : (luminance + saturation) - (saturation * luminance);
            var first = (2f * luminance) - second;
            red = HueToRgb(first, second, hue + (1f / 3f));
            green = HueToRgb(first, second, hue);
            blue = HueToRgb(first, second, hue - (1f / 3f));
        }

        /// <summary>LLColor3::calcHSL (v3color.cpp:111-158).</summary>
        public static void RgbToHsl(float red, float green, float blue, out float hue, out float saturation, out float luminance)
        {
            var min = Math.Min(red, Math.Min(green, blue));
            var max = Math.Max(red, Math.Max(green, blue));
            var delta = max - min;
            luminance = (max + min) / 2f;
            hue = 0;
            saturation = 0;
            if (delta == 0f)
            {
                return;
            }

            saturation = luminance < 0.5f ? delta / (max + min) : delta / (2f - max - min);
            var deltaRed = (((max - red) / 6f) + (delta / 2f)) / delta;
            var deltaGreen = (((max - green) / 6f) + (delta / 2f)) / delta;
            var deltaBlue = (((max - blue) / 6f) + (delta / 2f)) / delta;
            if (red >= max)
            {
                hue = deltaBlue - deltaGreen;
            }
            else if (green >= max)
            {
                hue = (1f / 3f) + deltaRed - deltaBlue;
            }
            else
            {
                hue = (2f / 3f) + deltaGreen - deltaRed;
            }

            if (hue < 0f)
            {
                hue += 1f;
            }

            if (hue > 1f)
            {
                hue -= 1f;
            }
        }

        private static float HueToRgb(float first, float second, float hue)
        {
            if (hue < 0f)
            {
                hue += 1f;
            }

            if (hue > 1f)
            {
                hue -= 1f;
            }

            if (6f * hue < 1f)
            {
                return first + ((second - first) * 6f * hue);
            }

            if (2f * hue < 1f)
            {
                return second;
            }

            if (3f * hue < 2f)
            {
                return first + ((second - first) * ((2f / 3f) - hue) * 6f);
            }

            return first;
        }

        private void SetRgbCore(float red, float green, float blue)
        {
            _red = red;
            _green = green;
            _blue = blue;
            RgbToHsl(red, green, blue, out var hue, out var saturation, out var luminance);
            // A grey has no hue: keep the square's marker where it was instead of jumping to red.
            if (saturation > 0f)
            {
                _hue = hue;
            }

            _saturation = saturation;
            _luminance = luminance;
        }

        private void Changed()
        {
            OnPropertyChanged(nameof(Red));
            OnPropertyChanged(nameof(Green));
            OnPropertyChanged(nameof(Blue));
            OnPropertyChanged(nameof(Hue));
            OnPropertyChanged(nameof(Saturation));
            OnPropertyChanged(nameof(Luminance));
            OnPropertyChanged(nameof(RedValue));
            OnPropertyChanged(nameof(GreenValue));
            OnPropertyChanged(nameof(BlueValue));
            OnPropertyChanged(nameof(HueValue));
            OnPropertyChanged(nameof(SaturationValue));
            OnPropertyChanged(nameof(LuminanceValue));
            OnPropertyChanged(nameof(Hex));
            OnPropertyChanged(nameof(CurrentColor));
            OnPropertyChanged(nameof(CurrentColorWords));
            OnPropertyChanged(nameof(IsChanged));
            if (_applyImmediately)
            {
                ColorChanged?.Invoke(_red, _green, _blue);
            }
        }

        private static int ToByte(float value) => (int)MathF.Round(Math.Clamp(value, 0, 1) * 255);

        private static Color ToColor(float red, float green, float blue) => Color.FromRgb((byte)ToByte(red), (byte)ToByte(green), (byte)ToByte(blue));
    }

    /// <summary>One palette cell; the brush is built in XAML from <see cref="Color"/>.</summary>
    public sealed class ColorPaletteEntry : ObservableObject
    {
        private uint _rgb;

        public ColorPaletteEntry(int index, uint rgb)
        {
            Index = index;
            _rgb = rgb;
        }

        public int Index { get; }

        public bool IsCustom => Index >= ColorPickerViewModel.FixedPaletteEntries;

        public string AccessibleName => $"{Services.ColorWords.Of(_rgb)}, {_rgb:X6}{(IsCustom ? ", your own" : string.Empty)}";

        public string Tip => IsCustom ? "Click to use this colour. Right-click, or press Shift+F10, to keep the current colour here." : "Click to use this colour.";

        public uint Rgb
        {
            get => _rgb;
            set
            {
                if (SetProperty(ref _rgb, value))
                {
                    OnPropertyChanged(nameof(Color));
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public Color Color => Color.FromUInt32(0xFF000000 | _rgb);
    }
}
