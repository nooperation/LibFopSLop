using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public sealed record NoteRow(Note Note)
    {
        public string Detail => Note.Place is { } place
            ? $"{place.Region}, {Note.Changed.LocalDateTime.ToString("d", CultureInfo.CurrentCulture)}"
            : Note.Changed.LocalDateTime.ToString("g", CultureInfo.CurrentCulture);

        public string AccessibleName => $"{Note.Title}, {Detail}";
    }

    /// <summary>The user's own notes, some of them about a place. What is typed is kept without asking.</summary>
    public partial class NotesWindow : Window
    {
        private readonly DispatcherTimer _pause = new() { Interval = TimeSpan.FromSeconds(1) };
        private readonly MainViewModel? _owner;
        private Guid _shown;
        private bool _isFilling;

        public NotesWindow()
        {
            InitializeComponent();
        }

        public NotesWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            _pause.Tick += (_, _) => Keep();
            owner.NotesChanged += OnNotesChanged;
            Closed += (_, _) =>
            {
                owner.NotesChanged -= OnNotesChanged;
                Keep();
                foreach (var empty in owner.FindNotes(null).Where(static note => string.IsNullOrWhiteSpace(note.Text)).ToArray())
                {
                    owner.RemoveNote(empty.Id);
                }
            };
            Fill(owner.FindNotes(null).FirstOrDefault()?.Id ?? Guid.Empty);
        }

        /// <summary>Shows one note, whatever the filter says.</summary>
        internal void ShowNote(Guid id)
        {
            FilterBox.Text = string.Empty;
            Fill(id);
            NoteBox.Focus();
        }

        private void OnNotesChanged(object? sender, EventArgs e) => Fill(_shown, keepsShown: true);

        private void OnFilterChanged(object? sender, TextChangedEventArgs e) => Fill(_shown);

        /// <param name="selected">The note to select.</param>
        /// <param name="keepsShown">Keep that note in the list although the filter does not find it: it is being written.</param>
        private void Fill(Guid selected, bool keepsShown = false)
        {
            if (_owner is not { } owner)
            {
                return;
            }

            var found = owner.FindNotes(FilterBox.Text).Select(static note => note.Id).ToHashSet();
            if (keepsShown)
            {
                found.Add(selected);
            }

            var rows = owner.FindNotes(null).Where(note => found.Contains(note.Id)).Select(static note => new NoteRow(note)).ToArray();
            _isFilling = true;
            NoteRows.ItemsSource = rows;
            NoteRows.SelectedItem = Array.Find(rows, row => row.Note.Id == selected);
            _isFilling = false;
            ShowNote();
            StatusText.Text = owner.NoteCount == 0 ? "Nothing written down yet."
                : rows.Length == owner.NoteCount ? $"{rows.Length} {(rows.Length == 1 ? "note" : "notes")}"
                : $"{rows.Length} of {owner.NoteCount} notes";
        }

        private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_isFilling == false)
            {
                ShowNote();
            }
        }

        private void ShowNote()
        {
            var note = (NoteRows.SelectedItem as NoteRow)?.Note;
            var isOther = (note?.Id ?? Guid.Empty) != _shown;
            _shown = note?.Id ?? Guid.Empty;
            if (isOther || note is null)
            {
                // The row is older than what was typed since
                _isFilling = true;
                NoteBox.Text = note is null ? string.Empty : _owner?.FindNotes(null).FirstOrDefault(other => other.Id == note.Id)?.Text ?? note.Text;
                _isFilling = false;
            }

            NoteBox.IsEnabled = note is not null;
            DeleteButton.IsEnabled = note is not null;
            TeleportButton.IsEnabled = note?.Place is not null && _owner?.IsConnected == true;
            MapButton.IsEnabled = TeleportButton.IsEnabled;
            HereButton.IsEnabled = _owner is { IsConnected: true, RlvHidesLocation: false };
        }

        private void OnTextChanged(object? sender, TextChangedEventArgs e)
        {
            if (_isFilling || _shown == Guid.Empty || _owner is null)
            {
                return;
            }

            _owner.ChangeNote(_shown, NoteBox.Text ?? string.Empty);
            _pause.Stop();
            _pause.Start();
        }

        /// <summary>Writes the file and gives the row its new first line.</summary>
        private void Keep()
        {
            _pause.Stop();
            if (_owner is { } owner)
            {
                var problem = owner.SaveNotes();
                Fill(_shown, keepsShown: true);
                StatusText.Text = problem ?? StatusText.Text;
            }
        }

        private void Add(bool isAboutHere)
        {
            FilterBox.Text = string.Empty;
            if (_owner?.AddNote(string.Empty, isAboutHere) is { } note)
            {
                Fill(note.Id);
                NoteBox.Focus();
            }
            else
            {
                StatusText.Text = "Where you are is not known, or a restriction hides it.";
            }
        }

        private void OnNewClick(object? sender, RoutedEventArgs e) => Add(isAboutHere: false);

        private void OnNewHereClick(object? sender, RoutedEventArgs e) => Add(isAboutHere: true);

        private async void OnDeleteClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not { } owner || _shown == Guid.Empty)
            {
                return;
            }

            var id = _shown;
            if (string.IsNullOrWhiteSpace(NoteBox.Text)
                || await new ConfirmWindow("Delete note", $"Delete \"{owner.FindNotes(null).FirstOrDefault(note => note.Id == id)?.Title}\"?", "Delete", "Cancel").ShowDialog<bool>(this))
            {
                var index = NoteRows.SelectedIndex;
                owner.RemoveNote(id);
                NoteRows.ChooseNear(index);
            }
        }

        private async void OnTeleportClick(object? sender, RoutedEventArgs e)
        {
            if ((NoteRows.SelectedItem as NoteRow)?.Note.Place is { } place && _owner is { } owner)
            {
                await owner.TeleportToRegionPointAsync(place.Region, place.X, place.Y, place.Z);
            }
        }

        private async void OnMapClick(object? sender, RoutedEventArgs e)
        {
            if ((NoteRows.SelectedItem as NoteRow)?.Note.Place is { } place && _owner is { } owner)
            {
                StatusText.Text = await owner.ShowPlaceOnMapAsync(place.Region, place.X, place.Y, place.Z) ?? string.Empty;
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
