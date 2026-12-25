using Avalonia.Controls;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// Nearby-chat gesture autocomplete (LLGestureAutocompleteHelper + LLFloaterGestureAutocompletePicker,
    /// llfloatergestureautocompletepicker.cpp; floater_gesture_autocomplete_picker.xml: trigger column 128 wide, then
    /// the gesture name). A line that starts with '/' and has one more character and no space lists the matching active
    /// gesture triggers above the box (llfloaterimnearbychat.cpp:566-591). Tab fills in the trigger, Enter fills it in and
    /// lets the same keypress send the line.
    /// </summary>
    public sealed class GestureCompletionController : CompletionListController
    {
        private readonly Func<IReadOnlyList<ActiveGesture>?> _active;
        private readonly Func<bool> _enabled;
        private readonly List<GestureAutocompleteRow> _results = new(GestureClient.MaxAutocompleteRows);
        private int _total;

        public GestureCompletionController(TextBox box, string name, Func<IReadOnlyList<ActiveGesture>?> active, Func<bool> enabled)
            : base(box, name, followsCaret: false)
        {
            _active = active;
            _enabled = enabled;
        }

        /// <summary>Raised after a trigger was filled in, with the trigger.</summary>
        public event Action<string>? Committed;

        public override int Count => _results.Count;

        public override int Total => _total;

        protected override bool ConsumesEnter => false;

        /// <summary>Evaluates the whole line (LLFloaterIMNearbyChat::onChatBoxKeystroke).</summary>
        protected override bool Fill(string text) =>
            text[0] == '/'
            && _enabled()
            && _active() is { } active
            && GestureClient.BuildAutocompleteRows(active, text, _results, out _total);

        protected override void Clear()
        {
            _results.Clear();
            _total = 0;
        }

        protected override (string First, string Second) RowAt(int index) => (_results[index].Trigger, _results[index].Name);

        protected override void Commit(int index)
        {
            var trigger = _results[index].Trigger;
            Apply(trigger + " ", trigger.Length + 1);
            Committed?.Invoke(trigger);
        }
    }
}
