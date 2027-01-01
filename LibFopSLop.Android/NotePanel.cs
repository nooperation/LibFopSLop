using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Phone;

/// <summary>A notecard to write in, a new one or one that is there already.</summary>
internal sealed class NotePanel : Decorator, IGoesBack
{
    private static readonly TimeSpan s_typingPause = TimeSpan.FromSeconds(1);

    private readonly MainViewModel _viewModel;
    private readonly NoteWriter _note;
    private readonly CardStack _cards;
    private readonly Action<string> _tell;
    private readonly Action _saved;
    private readonly Action _close;
    private readonly TextBox _name = PhoneStyle.Box("Name, if you like");
    private readonly TextBox _text = PhoneStyle.Box("Write something");
    private readonly TextBlock _state = PhoneStyle.Text(size: 14);
    private readonly Button _save;
    private readonly DispatcherTimer _typing = new() { Interval = s_typingPause };
    private bool _isSaving;

    /// <param name="saved">Called when it is saved, also when this page is closed by then.</param>
    public NotePanel(MainViewModel viewModel, NoteWriter note, CardStack cards, Action<string> tell, Action saved, Action close)
    {
        _viewModel = viewModel;
        _note = note;
        _cards = cards;
        _tell = tell;
        _saved = saved;
        _close = close;

        _name.IsVisible = note.IsNew;
        _name.Text = note.Name;
        _name.MaxLength = InventoryNames.MaximumNameLength;
        _name.Margin = new Thickness(12, 0, 12, 8);
        TextInputOptions.SetAutoCapitalization(_name, true);
        TextInputOptions.SetReturnKeyType(_name, TextInputReturnKeyType.Next);
        _name.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                _text.Focus();
            }
        };
        _text.Text = note.Text;
        _text.CaretIndex = note.IsNew ? note.Text.Length : 0;
        _text.AcceptsReturn = true;
        _text.TextWrapping = TextWrapping.Wrap;
        _text.VerticalContentAlignment = VerticalAlignment.Top;
        _text.Margin = new Thickness(12, 0, 12, 12);
        TextInputOptions.SetMultiline(_text, true);
        TextInputOptions.SetReturnKeyType(_text, TextInputReturnKeyType.Return);
        TextInputOptions.SetAutoCapitalization(_text, true);
        _state.Margin = new Thickness(16, 0, 16, 8);
        AutomationProperties.SetLiveSetting(_state, AutomationLiveSetting.Polite);

        _save = PhoneStyle.Button("Save", () => _ = SaveAsync(), isMain: true);
        _save.Padding = new Thickness(20, 0);
        _save.VerticalAlignment = VerticalAlignment.Center;
        var title = PhoneStyle.Line(note.IsNew ? "New note" : note.Name, size: 20, isBold: true);
        title.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetHeadingLevel(title, 1);
        var head = new DockPanel { HorizontalSpacing = 8 };
        DockPanel.SetDock(_save, Dock.Right);
        head.Children.Add(_save);
        head.Children.Add(title);

        var content = new DockPanel();
        DockPanel.SetDock(_name, Dock.Top);
        DockPanel.SetDock(_state, Dock.Top);
        content.Children.Add(_name);
        content.Children.Add(_state);
        content.Children.Add(_text);
        Child = PhoneStyle.PageOf(head, () =>
        {
            if (GoBack() == false)
            {
                close();
            }
        }, content);
        Say(note.WasKept ? "You wrote this earlier. It is not saved yet." : string.Empty);
        _save.IsEnabled = note.HasChanges;

        _name.TextChanged += (_, _) => Typed();
        _text.TextChanged += (_, _) => Typed();
        _typing.Tick += (_, _) => KeepNow();
        // Also when the app is closed, or the user is signed out
        DetachedFromVisualTree += (_, _) => KeepNow();
        AttachedToVisualTree += (_, _) =>
        {
            if (note.IsNew)
            {
                Dispatcher.UIThread.Post(() => _text.Focus());
            }
        };
    }

    /// <summary>Asks first when something would be lost.</summary>
    public bool GoBack()
    {
        // While it is being saved it may be left; should that fail it is there the next time
        if (_isSaving || _note.HasChanges == false)
        {
            return false;
        }

        _cards.Show(new PhoneCard(this, "Save what you wrote?", string.Empty,
        [
            new CardChoice("Save", () => _ = SaveAsync(), isMain: true),
            new CardChoice("Throw it away", () =>
            {
                _note.GiveUp();
                _close();
            }) { IsGrave = true },
            new CardChoice("Go on writing", static () => { }),
        ]) { IsMenu = true });
        return true;
    }

    private void Typed()
    {
        // The box tells of its first text too, and that late
        if (_note.Name == (_name.Text ?? string.Empty) && _note.Text == (_text.Text ?? string.Empty))
        {
            return;
        }

        _note.Name = _name.Text ?? string.Empty;
        _note.Text = _text.Text ?? string.Empty;
        _save.IsEnabled = _note.HasChanges && _isSaving == false;
        Say(_note.SizeText);
        _typing.Stop();
        _typing.Start();
    }

    private void KeepNow()
    {
        _typing.Stop();
        _note.Keep();
    }

    private async Task SaveAsync()
    {
        if (_isSaving)
        {
            return;
        }

        SetSaving(true);
        Say("Saving…");
        var wasNew = _note.IsNew;
        var problem = await _viewModel.SaveNoteAsync(_note).ConfigureAwait(true);
        SetSaving(false);
        var isSeen = TopLevel.GetTopLevel(this) is not null;
        if (problem.Length > 0)
        {
            Say(problem, isTrouble: true);
            // The name stands now, only the text is missing
            _name.IsVisible = _note.IsNew;
            if (isSeen == false)
            {
                _tell($"{problem} What you wrote is kept on this phone.");
            }

            return;
        }

        var told = wasNew ? $"{_note.Name} is in your notecards." : "Saved.";
        _tell(told);
        _viewModel.Announcer.Announce(told, AnnouncementPriority.Polite);
        Say(string.Empty);
        _name.IsVisible = false;
        if (isSeen)
        {
            _close();
        }

        _saved();
    }

    private void SetSaving(bool isSaving)
    {
        _isSaving = isSaving;
        _name.IsReadOnly = _text.IsReadOnly = isSaving;
        _save.IsEnabled = isSaving == false && _note.HasChanges;
    }

    private void Say(string text, bool isTrouble = false)
    {
        _state.Text = text;
        _state.Foreground = isTrouble ? PhoneStyle.Trouble : PhoneStyle.Quiet;
        _state.IsVisible = text.Length > 0;
    }
}
