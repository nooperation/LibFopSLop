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
        private readonly Dictionary<string, (double X, double Y)> _noteRegions = new(StringComparer.OrdinalIgnoreCase);
        private bool _isLocatingNotes;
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

            return AddNote(text, place);
        }

        /// <summary>Makes a note about any place, or about none.</summary>
        internal Note AddNote(string text, NotePlace? place)
        {
            var note = _notes.Add(text, place, TrueTime.UtcNow);
            SaveNotes();
            NotesChanged?.Invoke(this, EventArgs.Empty);
            return note;
        }

        /// <summary>Where the region of a note is on the grid, in regions, or null when that is not known yet.</summary>
        internal (double X, double Y)? NoteRegionCorner(string region) => _noteRegions.TryGetValue(region, out var corner) ? corner : null;

        /// <summary>
        /// Asks the grid where the regions of the notes are, one after the other. Notes hold only the name, since a region can move.
        /// Returns true when a place became known; what the grid did not name is asked for again when the map is next opened.
        /// </summary>
        internal async Task<bool> LocateNoteRegionsAsync()
        {
            if (_isLocatingNotes || RlvHidesLocation || _session.Client is not { } client)
            {
                return false;
            }

            _isLocatingNotes = true;
            var found = 0;
            var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                // Looked for anew each time: notes can come while the grid is asked
                while (_notes.Find(null).Select(static note => note.Place?.Region).OfType<string>()
                    .FirstOrDefault(name => _noteRegions.ContainsKey(name) == false && missing.Contains(name) == false) is { } name)
                {
                    try
                    {
                        var region = await client.Map.GetRegionAsync(name, _sessionLifetime.Token).ConfigureAwait(true);
                        _noteRegions[name] = (region.X, region.Y);
                        found++;
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        missing.Add(name);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Signed out meanwhile
            }
            finally
            {
                _isLocatingNotes = false;
            }

            if (found + missing.Count > 0)
            {
                DiagnosticsHub.Record("notes", "Looked up the regions of notes for the map.", new { found, missing = missing.Count });
            }

            return found > 0;
        }

        /// <summary>Takes what was typed. It is written to the file by <see cref="SaveNotes"/>.</summary>
        public void ChangeNote(Guid id, string text) => _notes.Change(id, text, TrueTime.UtcNow);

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
            _noteRegions.Clear();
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
