using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// A notecard of one's own while it is written. What is not saved yet lies on the disk, in the place where the editor on a
    /// computer keeps it too, so it is there again after the app was closed.
    /// </summary>
    public sealed class NoteWriter
    {
        private const string NameOfNothing = "New note";

        private readonly ScriptDraftStore _drafts;
        private readonly IReadOnlyList<NotecardEmbeddedRow> _rows;
        private string _saved;
        private bool _isGivenUp;

        /// <param name="itemId">Empty for one that is not in the inventory yet.</param>
        /// <param name="text">As it is saved, with the tokens of the things in it.</param>
        public NoteWriter(ScriptDraftStore drafts, Guid itemId, string name, string text, IReadOnlyList<NotecardEmbeddedRow> rows)
        {
            ArgumentNullException.ThrowIfNull(drafts);
            _drafts = drafts;
            _rows = rows;
            _saved = text;
            ItemId = itemId;
            Name = name;
            Text = text;
            if (drafts.Read(itemId, Guid.Empty) is not var (kept, _))
            {
                return;
            }

            if (IsNew)
            {
                // The name is the first line then
                var end = kept.IndexOf('\n');
                Name = end < 0 ? kept : kept[..end];
                kept = end < 0 ? string.Empty : kept[(end + 1)..];
            }

            Text = kept;
            WasKept = HasChanges;
        }

        public Guid ItemId { get; private set; }

        public bool IsNew => ItemId == Guid.Empty;

        /// <summary>Of a new one only; it may be left empty.</summary>
        public string Name { get; set; }

        public string Text { get; set; }

        /// <summary>It begins with what was written earlier and not saved.</summary>
        public bool WasKept { get; }

        public bool HasChanges => IsNew ? string.IsNullOrWhiteSpace(Name) == false || string.IsNullOrWhiteSpace(Text) == false : Text != _saved;

        /// <summary>The name it gets: what was typed, else how the text begins.</summary>
        public string FinalName => string.IsNullOrWhiteSpace(Name) ? NameFrom(Text) : InventoryNames.Plain(Name.Trim());

        /// <summary>Why it cannot be saved as it is, or null.</summary>
        public string? Problem => (IsNew ? InventoryNames.Problem(FinalName) : null) ?? ItemTextSize.DescribeTooLong(Stored, isScript: false);

        /// <summary>How much room is left, once that matters.</summary>
        public string SizeText => ItemTextSize.Describe(Stored, isScript: false);

        private string Stored => NotecardEmbeddedText.ToStored(Text, _rows);

        /// <summary>A name the grid can keep, from the first line with words in it.</summary>
        public static string NameFrom(string text)
        {
            ArgumentNullException.ThrowIfNull(text);
            foreach (var line in text.Split('\n'))
            {
                var plain = string.Concat(InventoryNames.Plain(line).Where(static character => character is >= ' ' and <= '~' and not '|')).Trim();
                if (plain.Any(char.IsAsciiLetterOrDigit) == false)
                {
                    continue;
                }

                if (plain.Length <= InventoryNames.MaximumNameLength)
                {
                    return plain;
                }

                // Not in the middle of a word, unless it is a very long one
                var end = plain.LastIndexOf(' ', InventoryNames.MaximumNameLength);
                return plain[..(end > InventoryNames.MaximumNameLength / 2 ? end : InventoryNames.MaximumNameLength)].TrimEnd();
            }

            return NameOfNothing;
        }

        /// <summary>Puts what is not saved on the disk, or takes it away there when nothing is left to save.</summary>
        public void Keep()
        {
            if (_isGivenUp)
            {
                return;
            }

            if (HasChanges)
            {
                _drafts.Write(ItemId, Guid.Empty, IsNew ? $"{Name.ReplaceLineEndings(" ")}\n{Text}" : Text);
            }
            else
            {
                _drafts.Delete(ItemId, Guid.Empty);
            }
        }

        /// <summary>What was not saved is not wanted.</summary>
        public void GiveUp()
        {
            _isGivenUp = true;
            _drafts.Delete(ItemId, Guid.Empty);
        }

        /// <param name="create">Makes the empty notecard of that name.</param>
        /// <param name="store">Puts the text into it.</param>
        public async Task SaveAsync(Func<string, Task<Guid>> create, Func<Guid, string, Task> store)
        {
            ArgumentNullException.ThrowIfNull(create);
            ArgumentNullException.ThrowIfNull(store);
            Keep();
            if (IsNew)
            {
                Name = FinalName;
                var made = await create(Name).ConfigureAwait(true);
                // Should the text not get there, the next try must not make a second one
                _drafts.Delete(Guid.Empty, Guid.Empty);
                ItemId = made;
                _saved = string.Empty;
                Keep();
            }

            var text = Text;
            if (text != _saved)
            {
                await store(ItemId, Stored).ConfigureAwait(true);
                _saved = text;
            }

            Keep();
        }
    }
}
