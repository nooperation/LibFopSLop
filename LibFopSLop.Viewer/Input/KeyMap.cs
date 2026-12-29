using Avalonia.Input;

namespace LibFopSLop.Avalonia.Input
{
    public enum KeyMeaning
    {
        /// <summary>The key does what it usually does.</summary>
        Usual,

        /// <summary>The key stands for another one.</summary>
        Moved,

        /// <summary>The key runs a command that has no usual key.</summary>
        Command,

        /// <summary>What the key usually does was given to another key.</summary>
        Nothing,
    }

    public readonly record struct KeyResult(KeyMeaning Meaning, KeyChord Chord, KeyAction? Action);

    /// <summary>
    /// The user's own keys. A changed key is turned into the usual one before the window looks at it, so every handler keeps
    /// asking for the usual key. The official viewer lets each action take other keys in Preferences, Controls
    /// (llfloaterpreference.cpp LLPanelPreferenceControls, key_bindings.xml).
    /// </summary>
    public sealed class KeyMap
    {
        private readonly Dictionary<string, KeyChord?> _choices = new(StringComparer.Ordinal);

        public bool IsEmpty => _choices.Count == 0;

        /// <summary>Reads the saved keys; what cannot be read keeps its usual key.</summary>
        public static KeyMap FromSettings(IReadOnlyDictionary<string, string>? saved)
        {
            var map = new KeyMap();
            foreach (var (id, text) in saved ?? new Dictionary<string, string>())
            {
                if (IsKnown(id) == false)
                {
                    continue;
                }

                if (string.IsNullOrEmpty(text))
                {
                    map.Set(id, null);
                }
                else if (KeyChord.TryParse(text, out var chord) && IsAllowed(chord, IsHeld(id)) is null)
                {
                    map.Set(id, chord);
                }
            }

            return map;
        }

        public Dictionary<string, string> ToSettings()
        {
            return _choices.ToDictionary(static pair => pair.Key, static pair => pair.Value?.ToString() ?? string.Empty, StringComparer.Ordinal);
        }

        public bool IsChanged(string id) => _choices.ContainsKey(id);

        /// <summary>The key an action has now; null for none.</summary>
        public KeyChord? ChordOf(string id) => _choices.TryGetValue(id, out var chord) ? chord : UsualOf(id);

        /// <summary>Why a key cannot be chosen, or null when it can.</summary>
        public static string? IsAllowed(KeyChord chord, bool isHeld)
        {
            if (KeyChord.IsModifier(chord.Key) || chord.Key is Key.None or Key.ImeProcessed or Key.DeadCharProcessed or Key.System)
            {
                return "This key cannot be used.";
            }

            if ((chord.Modifiers & KeyModifiers.Meta) != 0)
            {
                return "Keys with the Windows key belong to Windows.";
            }

            if (isHeld)
            {
                return chord.Modifiers != KeyModifiers.None ? "Choose one key without Ctrl, Alt or Shift."
                    : IsFixed(chord.Key) ? $"{chord} always keeps its usual use."
                    : null;
            }

            // Tab goes through the controls and Alt+Tab through the windows; with Ctrl it is free
            var isFreeTab = chord.Key == Key.Tab && (chord.Modifiers & ~KeyModifiers.Shift) == KeyModifiers.Control;
            if (IsFixed(chord.Key) && isFreeTab == false)
            {
                return $"{chord} always keeps its usual use.";
            }

            // Editing text, and undoing and duplicating in the world
            return chord.Modifiers == KeyModifiers.Control && chord.Key is Key.A or Key.C or Key.V or Key.X or Key.Y or Key.Z or Key.D or Key.OemComma or Key.OemPeriod or Key.Insert or Key.Delete
                || chord is { Key: Key.F4, Modifiers: KeyModifiers.Alt }
                ? $"{chord} always keeps its usual use."
                : null;
        }

        /// <summary>Gives an action a key, or none. The actions that had the key are left without one and returned.</summary>
        public IReadOnlyList<string> Assign(string id, KeyChord? chord, IEnumerable<string> others)
        {
            var losers = new List<string>();
            if (chord is { } wanted)
            {
                losers.AddRange(others.Where(other => other != id && ChordOf(other) == wanted));
                foreach (var loser in losers)
                {
                    Set(loser, null);
                }
            }

            Set(id, chord);
            return losers;
        }

        public void Reset() => _choices.Clear();

        /// <summary>What a pressed key means.</summary>
        public KeyResult Read(KeyChord pressed)
        {
            if (IsEmpty)
            {
                return new KeyResult(KeyMeaning.Usual, pressed, null);
            }

            foreach (var action in KeyActions.All)
            {
                if (action.IsHeld == false && ChordOf(action.Id) == pressed)
                {
                    return IsChanged(action.Id)
                        ? new KeyResult(KeyMeaning.Moved, action.Usual!.Value, action)
                        : new KeyResult(KeyMeaning.Usual, pressed, action);
                }
            }

            foreach (var (id, chord) in _choices)
            {
                if (chord == pressed && id.StartsWith(KeyActions.MenuPrefix, StringComparison.Ordinal))
                {
                    return new KeyResult(KeyMeaning.Command, pressed, new KeyAction(id, string.Empty, id[KeyActions.MenuPrefix.Length..], null));
                }
            }

            var isHeldChord = pressed.Modifiers is KeyModifiers.None or KeyModifiers.Shift or KeyModifiers.Alt
                or (KeyModifiers.Control | KeyModifiers.Alt) or (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift);
            if (isHeldChord)
            {
                foreach (var action in KeyActions.All)
                {
                    if (action.IsHeld && ChordOf(action.Id)?.Key == pressed.Key)
                    {
                        return IsChanged(action.Id)
                            ? new KeyResult(KeyMeaning.Moved, pressed with { Key = action.Usual!.Value.Key }, action)
                            : new KeyResult(KeyMeaning.Usual, pressed, action);
                    }
                }
            }

            foreach (var action in KeyActions.All)
            {
                if (IsChanged(action.Id) && (action.IsHeld ? isHeldChord && action.Usual!.Value.Key == pressed.Key : action.Usual == pressed))
                {
                    return new KeyResult(KeyMeaning.Nothing, pressed, action);
                }
            }

            return new KeyResult(KeyMeaning.Usual, pressed, null);
        }

        private static bool IsKnown(string id) => (id.StartsWith(KeyActions.MenuPrefix, StringComparison.Ordinal) && id.Length > KeyActions.MenuPrefix.Length) || KeyActions.All.Any(action => action.Id == id);

        private static bool IsHeld(string id) => KeyActions.All.Any(action => action.Id == id && action.IsHeld);

        private static KeyChord? UsualOf(string id) => KeyActions.All.FirstOrDefault(action => action.Id == id)?.Usual;

        private static bool IsFixed(Key key)
        {
            return key is Key.Escape or Key.Return or Key.Tab or Key.Back or Key.Delete or Key.Up or Key.Down or Key.Left or Key.Right or Key.PageUp or Key.PageDown or Key.Home or Key.End;
        }

        // The usual key is no choice, so a later version can give the action another one
        private void Set(string id, KeyChord? chord)
        {
            if (chord == UsualOf(id))
            {
                _choices.Remove(id);
            }
            else
            {
                _choices[id] = chord;
            }
        }
    }
}
