using Avalonia.Controls;
using LibFopSLop.Avalonia.Models;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// The people of a chat after a typed "@" (LLFloaterChatMentionPicker, floater_chat_mention_picker.xml). Tab, Enter or a click
    /// fills in the name.
    /// </summary>
    public sealed class MentionCompletionController : CompletionListController
    {
        private readonly Func<IReadOnlyList<MentionPerson>> _people;
        private readonly Func<MentionPerson, string> _pick;
        private List<MentionPerson> _results = [];
        private int _start;

        /// <param name="people">Who is in the chat the box writes to.</param>
        /// <param name="pick">Notes who was picked and gives the name to write.</param>
        public MentionCompletionController(TextBox box, string name, Func<IReadOnlyList<MentionPerson>> people, Func<MentionPerson, string> pick)
            : base(box, name, followsCaret: true)
        {
            _people = people;
            _pick = pick;
        }

        public override int Count => _results.Count;

        public override int Total => _results.Count;

        protected override bool ConsumesEnter => true;

        protected override bool Fill(string text)
        {
            if (Mentions.TryGetQuery(text, Box.CaretIndex, out _start, out var query) == false)
            {
                return false;
            }

            _results = Mentions.Find(_people(), query);
            return _results.Count > 0;
        }

        protected override void Clear() => _results = [];

        protected override (string First, string Second) RowAt(int index)
        {
            var person = _results[index];
            return (person.Name, string.Equals(person.Name, person.Username, StringComparison.OrdinalIgnoreCase) ? string.Empty : person.Username);
        }

        protected override void Commit(int index)
        {
            var text = Box.Text ?? string.Empty;
            var caret = Math.Clamp(Box.CaretIndex, _start, text.Length);
            var written = "@" + _pick(_results[index]) + " ";
            Apply(string.Concat(text.AsSpan(0, _start), written, text.AsSpan(caret)), _start + written.Length);
        }
    }
}
