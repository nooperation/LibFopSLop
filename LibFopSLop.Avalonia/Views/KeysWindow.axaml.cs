using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Input;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Views
{
    public sealed record KeyRow(KeyAction Action, KeyChord? Chord, bool IsChanged)
    {
        public string Section => Action.Section;

        public string Name => Action.Name;

        public string KeyText => Chord?.ToString() ?? "—";

        public override string ToString() => $"{Name}, {Section}: {(Chord is null ? "no key" : KeyText)}{(IsChanged ? ", changed" : string.Empty)}";
    }

    /// <summary>Gives the actions of the viewer other keys. A change works at once and is saved.</summary>
    public partial class KeysWindow : Window
    {
        private readonly MainWindow? _main;
        private readonly IReadOnlyList<KeyAction> _actions = [];
        private KeyAction? _waitingFor;

        public KeysWindow()
        {
            InitializeComponent();
        }

        public KeysWindow(MainWindow main)
            : this()
        {
            _main = main;
            _actions = [.. KeyActions.All, .. main.ListMenuActions()];
            AddHandler(KeyDownEvent, OnAnyKeyDown, RoutingStrategies.Tunnel);
            ActionList.SelectionChanged += (_, _) =>
            {
                StopWaiting();
                UpdateButtons();
            };
            ActionList.DoubleTapped += (_, _) => StartWaiting();
            Deactivated += (_, _) => StopWaiting();
            ShowRows(null);
        }

        private KeyAction? Selected => (ActionList.SelectedItem as KeyRow)?.Action;

        private void ShowRows(string? selectedId)
        {
            if (_main is not { } main)
            {
                return;
            }

            var words = (SearchBox.Text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var rows = _actions
                .Select(action => new KeyRow(action, main.OwnKeys.ChordOf(action.Id), main.OwnKeys.IsChanged(action.Id)))
                .Where(row => words.All(word => $"{row.Section} {row.Name} {row.KeyText}".Contains(word, StringComparison.CurrentCultureIgnoreCase)))
                .ToArray();
            ActionList.ItemsSource = rows;
            ActionList.SelectedItem = rows.FirstOrDefault(row => row.Action.Id == selectedId);
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            var action = Selected;
            var keys = _main?.OwnKeys;
            ChangeButton.IsEnabled = action is not null;
            NoKeyButton.IsEnabled = action is not null && keys?.ChordOf(action.Id) is not null;
            UsualButton.IsEnabled = action is not null && keys?.IsChanged(action.Id) == true;
            ResetButton.IsEnabled = keys?.IsEmpty == false;
        }

        private void StartWaiting()
        {
            if (Selected is not { } action)
            {
                return;
            }

            _waitingFor = action;
            StatusText.Show($"Press the new key for \"{action.Name}\". Escape leaves it as it is.");
        }

        private void StopWaiting()
        {
            if (_waitingFor is not null)
            {
                _waitingFor = null;
                StatusText.Show(string.Empty);
            }
        }

        private void OnAnyKeyDown(object? sender, KeyEventArgs e)
        {
            if (_waitingFor is not { } action)
            {
                if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None })
                {
                    Close();
                    e.Handled = true;
                }
                else if (e.Key == Key.Return && e.Source is ListBoxItem or ListBox)
                {
                    StartWaiting();
                    e.Handled = true;
                }

                return;
            }

            e.Handled = true;
            if (KeyChord.IsModifier(e.Key))
            {
                return;
            }

            if (e.Key == Key.Escape)
            {
                StopWaiting();
                return;
            }

            var chord = new KeyChord(e.Key, e.KeyModifiers);
            if (KeyMap.IsAllowed(chord, action.IsHeld) is { } problem)
            {
                StatusText.Show($"{problem} Press another key for \"{action.Name}\", or Escape.");
                return;
            }

            Assign(action, chord);
        }

        private void Assign(KeyAction action, KeyChord? chord)
        {
            if (_main is not { } main)
            {
                return;
            }

            _waitingFor = null;
            var losers = main.OwnKeys.Assign(action.Id, chord, _actions.Select(static other => other.Id));
            main.ApplyOwnKeys(main.OwnKeys);
            ShowRows(action.Id);
            var names = _actions.Where(other => losers.Contains(other.Id)).Select(static other => $"\"{other.Name}\"");
            StatusText.Show((chord is null ? $"\"{action.Name}\" has no key now." : $"\"{action.Name}\" is {chord} now.")
                + (losers.Count == 0 ? string.Empty : $" {string.Join(" and ", names)} had this key and has none now."));
        }

        private void OnSearchChanged(object? sender, TextChangedEventArgs e) => ShowRows(Selected?.Id);

        private void OnChangeClick(object? sender, RoutedEventArgs e) => StartWaiting();

        private void OnNoKeyClick(object? sender, RoutedEventArgs e)
        {
            if (Selected is { } action)
            {
                Assign(action, null);
            }
        }

        private void OnUsualClick(object? sender, RoutedEventArgs e)
        {
            if (Selected is { } action)
            {
                Assign(action, action.Usual);
            }
        }

        private void OnFrenchClick(object? sender, RoutedEventArgs e)
        {
            if (_main is not { } main)
            {
                return;
            }

            foreach (var (id, chord) in KeyActions.French)
            {
                main.OwnKeys.Assign(id, chord, _actions.Select(static action => action.Id));
            }

            main.ApplyOwnKeys(main.OwnKeys);
            ShowRows(Selected?.Id);
            StatusText.Show("Z walks forwards, Q turns left, S and D stay. Shift+A rolls the camera, and W leaves the free camera.");
        }

        private void OnResetClick(object? sender, RoutedEventArgs e)
        {
            if (_main is not { } main)
            {
                return;
            }

            main.OwnKeys.Reset();
            main.ApplyOwnKeys(main.OwnKeys);
            ShowRows(Selected?.Id);
            StatusText.Show("Every action has its usual key again.");
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
