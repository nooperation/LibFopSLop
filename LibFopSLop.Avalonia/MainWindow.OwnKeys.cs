using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Input;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.Views;

namespace LibFopSLop.Avalonia;

/// <summary>The keys the user chose (<see cref="KeyMap"/>): a changed key goes through the window again as the usual one.</summary>
public partial class MainWindow
{
    // What each key pressed now went through as; none for a key that did nothing or ran a command
    private readonly Dictionary<Key, Key> _ownKeysDown = [];
    private readonly Dictionary<KeyBinding, KeyGesture> _usualBindings = [];
    private readonly Dictionary<MenuItem, KeyGesture?> _usualMenuKeys = [];
    private KeyMap _ownKeys = new();
    private bool _isRaisingOwnKey;

    /// <summary>The keys as they are now. Call <see cref="ApplyOwnKeys(KeyMap)"/> after a change.</summary>
    internal KeyMap OwnKeys => _ownKeys;

    internal void ApplyOwnKeys(KeyMap keys)
    {
        if (_viewModel is { } model)
        {
            model.Settings.Keys = keys.ToSettings();
            model.Settings.Save();
        }

        ApplyOwnKeys();
    }

    private void ApplyOwnKeys()
    {
        _ownKeys = KeyMap.FromSettings(_viewModel?.Settings.Keys);
        _ownKeysDown.Clear();
        foreach (var binding in KeyBindings)
        {
            if (_usualBindings.TryGetValue(binding, out var usual) == false)
            {
                _usualBindings[binding] = usual = binding.Gesture;
            }

            // The bindings of the window run before anything else, in text boxes too, so a changed one waits for ReadOwnKeyDown
            var isMoved = _ownKeys.Read(new KeyChord(usual.Key, usual.KeyModifiers)) is { Meaning: not KeyMeaning.Usual }
                || ActionOf(usual) is { } action && _ownKeys.IsChanged(action.Id);
            binding.Gesture = isMoved ? new KeyGesture(Key.None) : usual;
        }

        ShowMenuKeys(MainMenu.Items, string.Empty);
    }

    private static KeyAction? ActionOf(KeyGesture gesture)
    {
        return KeyActions.All.FirstOrDefault(action => action.IsHeld == false && action.Usual == new KeyChord(gesture.Key, gesture.KeyModifiers));
    }

    private void ShowMenuKeys(ItemCollection items, string path)
    {
        foreach (var item in items.OfType<MenuItem>())
        {
            if (_usualMenuKeys.TryGetValue(item, out var usual) == false)
            {
                _usualMenuKeys[item] = usual = item.InputGesture;
            }

            var id = MenuPathOf(item, path);
            if (item.Items.Count > 0 && id is not null && HasFixedEntries(item))
            {
                ShowMenuKeys(item.Items, id);
            }

            var actionId = usual is not null ? ActionOf(usual)?.Id : id is null ? null : KeyActions.MenuPrefix + id;
            if (actionId is not null)
            {
                item.InputGesture = _ownKeys.IsChanged(actionId) == false ? usual
                    : _ownKeys.ChordOf(actionId) is { } chord ? new KeyGesture(chord.Key, chord.Modifiers)
                    : null;
            }
        }
    }

    /// <summary>"World/Teleport back"; null for an entry whose text changes, such as one of a list that is filled when it opens.</summary>
    private static string? MenuPathOf(MenuItem item, string path)
    {
        var header = (item.Header as string ?? string.Empty).Replace("_", string.Empty, StringComparison.Ordinal).TrimEnd('…');
        return header.Length == 0 || header.StartsWith('(') || header.Any(char.IsAsciiDigit)
            ? null
            : path.Length == 0 ? header : $"{path}/{header}";
    }

    // The entries of a list that is filled when it opens are not there to be found later
    private bool HasFixedEntries(MenuItem item) => item.Name is null || item == EnvironmentMenu;

    /// <summary>The entries of the main menu that have no key of their own, to give them one.</summary>
    internal IReadOnlyList<KeyAction> ListMenuActions()
    {
        var actions = new List<KeyAction>();
        AddMenuActions(MainMenu.Items, string.Empty, actions);
        return actions;
    }

    private void AddMenuActions(ItemCollection items, string path, List<KeyAction> actions)
    {
        foreach (var item in items.OfType<MenuItem>())
        {
            if (MenuPathOf(item, path) is not { } id || item.IsVisible == false)
            {
                continue;
            }

            if (item.Items.Count > 0)
            {
                if (HasFixedEntries(item))
                {
                    AddMenuActions(item.Items, id, actions);
                }
            }
            else if (_usualMenuKeys.GetValueOrDefault(item) is null)
            {
                actions.Add(new KeyAction(KeyActions.MenuPrefix + id, $"{id[..id.IndexOf('/')]} menu", id[(id.IndexOf('/') + 1)..].Replace("/", ": ", StringComparison.Ordinal), null));
            }
        }
    }

    private MenuItem? FindMenuEntry(ItemCollection items, string path, string wanted)
    {
        foreach (var item in items.OfType<MenuItem>())
        {
            if (MenuPathOf(item, path) is not { } id)
            {
                continue;
            }

            if (id == wanted)
            {
                return item;
            }

            if (wanted.StartsWith(id + "/", StringComparison.Ordinal) && FindMenuEntry(item.Items, id, wanted) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private bool ReadOwnKeyDown(KeyEventArgs e)
    {
        if (_isRaisingOwnKey || _ownKeys.IsEmpty || KeyChord.IsModifier(e.Key))
        {
            return false;
        }

        var pressed = new KeyChord(e.Key, e.KeyModifiers);
        var isWorld = ReferenceEquals(CenterTabs.SelectedItem, WorldTab);
        var isWriting = IsTextEntrySource(e.Source);
        var startsLine = _viewModel is { LetterKeysStartChat: true, IsMouselook: false } && _flycamMode == false && WorldKeyboardBindings.StartsChatLine(e.Key, e.KeyModifiers);
        if (pressed.MayWrite && (isWriting || isWorld == false || startsLine) || (e.Key == Key.Space && e.Source is Button))
        {
            return false;
        }

        var result = _ownKeys.Read(pressed);
        if (result.Meaning == KeyMeaning.Usual)
        {
            return false;
        }

        var isRepeat = _ownKeysDown.TryGetValue(e.Key, out _);
        _ownKeysDown[e.Key] = result.Meaning == KeyMeaning.Moved ? result.Chord.Key : Key.None;
        switch (result.Meaning)
        {
            case KeyMeaning.Moved:
                RaiseUsualKey(e, result, isRepeat);
                break;
            case KeyMeaning.Command when isRepeat == false:
                RunMenuEntry(result.Action!.Name);
                break;
        }

        if (isRepeat == false)
        {
            DiagnosticsHub.Record("own-key", "A changed key was pressed.", new { key = pressed.ToString(), meaning = result.Meaning.ToString(), action = result.Action?.Id, usual = result.Chord.ToString() });
        }

        return true;
    }

    private void RaiseUsualKey(KeyEventArgs e, KeyResult result, bool isRepeat)
    {
        var binding = result.Action is { IsHeld: false }
            ? _usualBindings.FirstOrDefault(pair => pair.Value.Key == result.Chord.Key && pair.Value.KeyModifiers == result.Chord.Modifiers).Key
            : null;
        if (binding is not null)
        {
            if (isRepeat == false && binding.Command?.CanExecute(binding.CommandParameter) == true)
            {
                binding.Command.Execute(binding.CommandParameter);
            }

            return;
        }

        RaiseKey(e, result.Chord.Key, result.Chord.Modifiers);
    }

    private void RaiseKey(KeyEventArgs e, Key key, KeyModifiers modifiers)
    {
        _isRaisingOwnKey = true;
        try
        {
            (e.Source as Interactive ?? this).RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = e.RoutedEvent,
                Key = key,
                KeyModifiers = modifiers,
                KeyDeviceType = e.KeyDeviceType,
                Source = e.Source,
            });
        }
        finally
        {
            _isRaisingOwnKey = false;
        }
    }

    private void RunMenuEntry(string path)
    {
        if (FindMenuEntry(MainMenu.Items, string.Empty, path) is not { } item)
        {
            _viewModel?.AddSystemNotice($"There is no menu entry \"{path}\" any more. Help, Keyboard shortcuts changes the keys.");
            return;
        }

        // An entry inside a menu that is switched off is off too
        if (item.IsEffectivelyEnabled && item.Command?.CanExecute(item.CommandParameter) != false)
        {
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
        }
        else
        {
            _viewModel?.AddSystemNotice($"\"{path[(path.LastIndexOf('/') + 1)..]}\" cannot be used right now.");
        }
    }

    private bool ReadOwnKeyUp(KeyEventArgs e)
    {
        if (_isRaisingOwnKey || _ownKeysDown.Remove(e.Key, out var usual) == false)
        {
            return false;
        }

        if (usual != Key.None)
        {
            RaiseKey(e, usual, e.KeyModifiers);
        }

        return true;
    }

    private void OnChangeKeysMenuClick(object? sender, RoutedEventArgs e) => ShowKeys(this);

    /// <summary>Opens (or focuses) the window that changes the keys.</summary>
    internal KeysWindow ShowKeys(Window owner)
    {
        if (OwnedWindows.OfType<KeysWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return existing;
        }

        var window = new KeysWindow(this);
        window.Show(owner);
        return window;
    }
}
