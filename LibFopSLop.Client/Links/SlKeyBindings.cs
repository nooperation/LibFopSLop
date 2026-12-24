namespace LibFopSLop.Client
{
    /// <summary>
    /// The default key bindings as the official viewer reports them for keybinding and game-controller links
    /// (<c>LLViewerInput::getKeyBindingAsString</c>, llviewerinput.cpp:2286-2329): the bindings of one input mode in the
    /// order the label lists them, joined by " | ", from the shipped <c>key_bindings.xml</c>, and the control names and
    /// tooltips of the Controls preferences (<c>LLUrlEntryKeybinding::initLocalization</c>, llurlentry.cpp:1747-1788).
    /// </summary>
    internal static partial class SlKeyBindings
    {
        /// <summary>The input mode a label uses when the link names none and the viewer reports none.</summary>
        public const string DefaultMode = "third_person";

        /// <summary>"Move Forward: Up | W" (<c>LLUrlEntryKeybinding::getLabel</c>, llurlentry.cpp:1685-1703).</summary>
        public static string KeybindingLabel(string url, string currentMode)
        {
            var control = SlUrlMatcher.ControlName(url, "/keybinding/");
            var binding = BindingText(ModeOrCurrent(url, currentMode), control);
            return Localizations.TryGetValue(control, out var localization) == true
                ? localization.Label + ": " + binding
                : control + ": " + binding;
        }

        /// <summary>
        /// <c>LLUrlEntryGameController::getLabel</c> (llurlentry.cpp:1803-1840) without a game controller device: the
        /// keyboard binding of <c>game_control_&lt;control&gt;</c>, or "Unbound Control: &lt;control&gt;".
        /// </summary>
        public static string GameControllerLabel(string url, string currentMode)
        {
            var control = SlUrlMatcher.ControlName(url, "/gamecontroller/").ToLowerInvariant();
            var binding = BindingText(ModeOrCurrent(url, currentMode), "game_control_" + control);
            return binding.Length > 0 ? binding + " (Key Binding)" : "Unbound Control: " + control;
        }

        /// <summary>The localized tooltip of the control, or the URL when the control is unknown.</summary>
        public static string Tooltip(string url, string token)
        {
            var control = SlUrlMatcher.ControlName(url, token);
            return Localizations.TryGetValue(control, out var localization) == true ? localization.Tooltip : url;
        }

        /// <summary>The bindings of <paramref name="control"/> in an input mode, or empty when it has none.</summary>
        public static string BindingText(string mode, string control)
        {
            if (DefaultBindings.TryGetValue(mode.ToLowerInvariant(), out var bindings) == false)
            {
                return string.Empty;
            }

            return bindings.TryGetValue(control, out var text) == true ? text : string.Empty;
        }

        // LLViewerInput::modeFromString (llviewerinput.cpp:1184-1225): an unknown "?mode=" falls back to the current mode.
        private static string ModeOrCurrent(string url, string currentMode)
        {
            var mode = SlUrlMatcher.ControlMode(url).ToLowerInvariant();
            return DefaultBindings.ContainsKey(mode) == true ? mode : currentMode;
        }
    }
}
