using System.Globalization;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The user's notes about places as marks on the world map.</summary>
    public sealed partial class MapViewModel
    {
        private const int LongestNoteHover = 300;
        private Dictionary<MapMarker, Guid> _noteMarks = [];

        public bool ShowNotes
        {
            get => _owner.Settings.MapShowNotes;
            set
            {
                if (_owner.Settings.MapShowNotes != value)
                {
                    _owner.Settings.MapShowNotes = value;
                    _owner.Settings.Save();
                    OnPropertyChanged();
                    _ = PlaceNotesAsync();
                }
            }
        }

        /// <summary>The note a mark stands for, as it reads now.</summary>
        internal Note? NoteAt(MapMarker marker)
        {
            return _noteMarks.TryGetValue(marker, out var id) ? _owner.FindNotes(null).FirstOrDefault(note => note.Id == id) : null;
        }

        /// <summary>The words of a note for the pointer: not the whole of a long one.</summary>
        internal static string NoteHover(Note note)
        {
            var text = note.Text.Trim();
            text = text.Length == 0 ? note.Title : text.Length > LongestNoteHover ? text[..LongestNoteHover] + "…" : text;
            return $"{text}\n{note.Place?.Region}, {note.Changed.LocalDateTime.ToString("d", CultureInfo.CurrentCulture)}";
        }

        /// <summary>Makes a note about the chosen point. Null with the reason in the status when that is not possible.</summary>
        internal async Task<Note?> AddNoteAtSelectionAsync()
        {
            return await SelectedAddressAsync().ConfigureAwait(true) is not null && await SelectedPlaceAsync().ConfigureAwait(true) is { } place
                ? _owner.AddNote(string.Empty, new NotePlace(place.RegionName, place.LocalX, place.LocalY, place.LocalZ))
                : null;
        }

        private void OnNotesChanged(object? sender, EventArgs e) => _ = PlaceNotesAsync();

        /// <summary>Marks the notes whose regions are known, then asks the grid for the others.</summary>
        private async Task PlaceNotesAsync()
        {
            MarkNotes();
            if (ShowNotes && await _owner.LocateNoteRegionsAsync().ConfigureAwait(true))
            {
                MarkNotes();
            }
        }

        private void MarkNotes()
        {
            var marks = new Dictionary<MapMarker, Guid>();
            if (ShowNotes)
            {
                foreach (var note in _owner.FindNotes(null))
                {
                    if (note.Place is { } place && _owner.NoteRegionCorner(place.Region) is { } corner)
                    {
                        marks[new MapMarker(corner.X + (place.X / RegionWidth), corner.Y + (place.Y / RegionWidth), note.Title, MapMarkerKind.Note)] = note.Id;
                    }
                }
            }

            _noteMarks = marks;
            OnPropertyChanged(nameof(MapMarkers));
        }
    }
}
