using System.Text.Json;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The user's own notes, in the account's folder. Whoever arrives where one was made is told about it.</summary>
    public sealed partial class MainViewModel
    {
        private const int MostNotesTold = 3;
        private readonly NoteList _notes = new();
        private string? _notesPath;

        /// <summary>Raised on the UI thread when notes came, went or were loaded, not for each letter typed.</summary>
        public event EventHandler? NotesChanged;

        public int NoteCount => _notes.Count;

        public IReadOnlyList<Note> FindNotes(string? search) => _notes.Find(search);

        /// <summary>Makes a note, about the place the avatar is at when wanted. Null when a restriction hides that place.</summary>
        public Note? AddNote(string text, bool isAboutHere)
        {
            NotePlace? place = null;
            if (isAboutHere)
            {
                if (RlvHidesLocation || _session.Client is not { } client || client.Regions.Current is not { } region || client.Avatar.Location is not { } location)
                {
                    return null;
                }

                place = new NotePlace(region.Name, location.Position.X, location.Position.Y, location.Position.Z);
            }

            var note = _notes.Add(text, place, DateTimeOffset.UtcNow);
            SaveNotes();
            NotesChanged?.Invoke(this, EventArgs.Empty);
            return note;
        }

        /// <summary>Takes what was typed. It is written to the file by <see cref="SaveNotes"/>.</summary>
        public void ChangeNote(Guid id, string text) => _notes.Change(id, text, DateTimeOffset.UtcNow);

        public void RemoveNote(Guid id)
        {
            if (_notes.Remove(id))
            {
                SaveNotes();
                NotesChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>Writes the notes when they changed. Returns what went wrong, or null.</summary>
        public string? SaveNotes()
        {
            if (_notes.IsChanged == false || _notesPath is not { } path)
            {
                return null;
            }

            try
            {
                _notes.Save(path);
                DiagnosticsHub.Record("notes", "Notes saved.", new { count = _notes.Count });
                return null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                DiagnosticsHub.Record("notes", "The notes could not be saved.", new { error = exception.Message });
                return $"The notes could not be saved: {exception.Message}";
            }
        }

        private void LoadNotes()
        {
            var path = Path.Combine(ViewerPaths.AccountDirectory(_settings.PathAccountName), NoteList.FileName);
            try
            {
                _notes.Load(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                DiagnosticsHub.Record("notes", "The notes could not be read.", new { error = exception.Message });
                TryPutAside(path);
            }

            _notesPath = path;
            NotesChanged?.Invoke(this, EventArgs.Empty);
        }

        private void ForgetNotes()
        {
            SaveNotes();
            _notesPath = null;
            _notes.Clear();
            NotesChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>After signing in and after a teleport, not when walking over a border.</summary>
        private void TellNotesAboutRegion(string regionName)
        {
            if (RlvHidesLocation)
            {
                return;
            }

            var notes = _notes.InRegion(regionName);
            foreach (var note in notes.Take(MostNotesTold))
            {
                AddSystemMessage($"Your note about {regionName}: {note.Title}", ChatMessageKind.System);
            }

            if (notes.Count > MostNotesTold)
            {
                AddSystemMessage($"{notes.Count - MostNotesTold} more notes about {regionName} are in View, Notes.", ChatMessageKind.System);
            }

            if (notes.Count > 0)
            {
                DiagnosticsHub.Record("notes", "Told about the notes of a region.", new { regionName, notes.Count });
            }
        }
    }
}
