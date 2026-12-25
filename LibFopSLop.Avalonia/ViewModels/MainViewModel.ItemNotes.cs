using System.Text.Json;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The user's own notes on inventory items, in the account's folder.</summary>
    public sealed partial class MainViewModel
    {
        private readonly ItemNotes _itemNotes = new();
        private string? _itemNotesPath;

        /// <summary>Raised on the UI thread when a note on an item came, went or changed.</summary>
        public event EventHandler? ItemNotesChanged;

        public string? ItemNote(Guid item) => _itemNotes.Find(item);

        /// <summary>Keeps a note; an empty one is taken away. Returns what went wrong, or null.</summary>
        public string? SetItemNote(Guid item, string text)
        {
            if (_itemNotesPath is not { } path)
            {
                return "Sign in to Second Life first.";
            }

            if (_itemNotes.Set(item, text) == false)
            {
                return null;
            }

            ItemNotesChanged?.Invoke(this, EventArgs.Empty);
            try
            {
                _itemNotes.Save(path);
                DiagnosticsHub.Record("item-notes", "Saved.", new { item, count = _itemNotes.Count, isRemoved = _itemNotes.Find(item) is null });
                return null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                DiagnosticsHub.Record("item-notes", "Not saved.", new { error = exception.Message });
                return $"The note could not be saved: {exception.Message}";
            }
        }

        private void LoadItemNotes()
        {
            var path = Path.Combine(ViewerPaths.AccountDirectory(_settings.PathAccountName), ItemNotes.FileName);
            try
            {
                _itemNotes.Load(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                DiagnosticsHub.Record("item-notes", "Not read.", new { error = exception.Message });
                TryPutAside(path);
            }

            _itemNotesPath = path;
        }

        private void ForgetItemNotes()
        {
            _itemNotesPath = null;
            _itemNotes.Clear();
        }
    }
}
