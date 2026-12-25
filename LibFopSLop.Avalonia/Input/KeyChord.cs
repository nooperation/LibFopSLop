using Avalonia.Input;

namespace LibFopSLop.Avalonia.Input
{
    /// <summary>A key with the modifiers held, written as "Ctrl+Shift+K".</summary>
    public readonly record struct KeyChord(Key Key, KeyModifiers Modifiers = KeyModifiers.None)
    {
        private static readonly Dictionary<Key, string> s_names = new()
        {
            [Key.Return] = "Enter",
            [Key.Back] = "Backspace",
            [Key.Prior] = "Page Up",
            [Key.Next] = "Page Down",
            [Key.OemComma] = ",",
            [Key.OemPeriod] = ".",
            [Key.OemMinus] = "-",
            [Key.OemPlus] = "=",
            [Key.OemQuestion] = "/",
            [Key.OemSemicolon] = ";",
            [Key.OemQuotes] = "'",
            [Key.OemTilde] = "`",
            [Key.OemOpenBrackets] = "[",
            [Key.OemCloseBrackets] = "]",
            [Key.OemPipe] = "\\",
            [Key.OemBackslash] = "Oem 102",
            [Key.Add] = "Num +",
            [Key.Subtract] = "Num -",
            [Key.Multiply] = "Num *",
            [Key.Divide] = "Num /",
            [Key.Decimal] = "Num .",
        };

        private static readonly Dictionary<string, Key> s_keys = BuildKeys();

        /// <summary>Whether the chord writes something, or could (AltGr arrives as Ctrl+Alt), so it stays a key of the text while one is written.</summary>
        public bool MayWrite => Key is not (>= Key.F1 and <= Key.F24) && (Modifiers & (KeyModifiers.Control | KeyModifiers.Alt)) is KeyModifiers.None or (KeyModifiers.Control | KeyModifiers.Alt);

        public static bool IsModifier(Key key)
        {
            return key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin;
        }

        public override string ToString()
        {
            var text = string.Empty;
            if ((Modifiers & KeyModifiers.Control) != 0)
            {
                text += "Ctrl+";
            }

            if ((Modifiers & KeyModifiers.Alt) != 0)
            {
                text += "Alt+";
            }

            if ((Modifiers & KeyModifiers.Shift) != 0)
            {
                text += "Shift+";
            }

            return text + NameOf(Key);
        }

        public static bool TryParse(string? text, out KeyChord chord)
        {
            chord = default;
            var rest = text?.Trim() ?? string.Empty;
            var modifiers = KeyModifiers.None;
            while (true)
            {
                if (rest.StartsWith("Ctrl+", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= KeyModifiers.Control;
                    rest = rest[5..];
                }
                else if (rest.StartsWith("Alt+", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= KeyModifiers.Alt;
                    rest = rest[4..];
                }
                else if (rest.StartsWith("Shift+", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= KeyModifiers.Shift;
                    rest = rest[6..];
                }
                else
                {
                    break;
                }
            }

            if (s_keys.TryGetValue(rest, out var key) == false)
            {
                return false;
            }

            chord = new KeyChord(key, modifiers);
            return true;
        }

        private static string NameOf(Key key)
        {
            if (s_names.TryGetValue(key, out var name))
            {
                return name;
            }

            return key switch
            {
                >= Key.D0 and <= Key.D9 => ((int)(key - Key.D0)).ToString(System.Globalization.CultureInfo.InvariantCulture),
                >= Key.NumPad0 and <= Key.NumPad9 => $"Num {(int)(key - Key.NumPad0)}",
                _ => key.ToString(),
            };
        }

        private static Dictionary<string, Key> BuildKeys()
        {
            var keys = new Dictionary<string, Key>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in Enum.GetValues<Key>())
            {
                if (key != Key.None && IsModifier(key) == false)
                {
                    keys.TryAdd(NameOf(key), key);
                }
            }

            return keys;
        }
    }
}
