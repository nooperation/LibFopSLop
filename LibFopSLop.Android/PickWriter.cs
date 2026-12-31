using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Phone;

/// <summary>The sheet on which the user writes what a pick of their own is called, and why others should go there.</summary>
internal sealed class PickWriter(MainViewModel viewModel, CardStack cards)
{
    private const int LongestName = 120;
    // panel_profile_pick.xml, pick_desc
    private const int LongestText = 1023;

    // Left without saving, by Back for example: it is there again the next time
    private (string Of, string Name, string Text)? _draft;

    public void New(PickPlace place) => Show("Recommend this place", place.Name, place.Description, (name, text) =>
        viewModel.SaveOwnPickAsync(new AvatarPickDraft(name, text, place.SnapshotId, place.GlobalX, place.GlobalY, place.GlobalZ, ParcelId: place.ParcelId)));

    public void Edit(AvatarPick pick) => Show("Edit the pick", pick.Name, pick.Description, (name, text) =>
        viewModel.SaveOwnPickAsync(new AvatarPickDraft(name, text, pick.SnapshotId, pick.PositionX, pick.PositionY, pick.PositionZ, pick.Enabled, pick.ParcelId), pick.PickId));

    private void Show(string title, string oldName, string oldText, Func<string, string, Task<string>> save)
    {
        var draft = _draft is { } kept && kept.Of == oldName ? kept : (Of: oldName, Name: oldName, Text: oldText);
        var name = PhoneStyle.Box("Name");
        name.MaxLength = LongestName;
        name.Text = draft.Name;
        name.CaretIndex = draft.Name.Length;
        TextInputOptions.SetAutoCapitalization(name, true);
        TextInputOptions.SetReturnKeyType(name, TextInputReturnKeyType.Next);
        var text = PhoneStyle.Box("What is good about it");
        text.AcceptsReturn = true;
        text.TextWrapping = TextWrapping.Wrap;
        text.VerticalContentAlignment = VerticalAlignment.Top;
        text.MinHeight = 96;
        text.MaxHeight = 180;
        text.MaxLength = LongestText;
        text.Text = draft.Text;
        text.CaretIndex = draft.Text.Length;
        TextInputOptions.SetMultiline(text, true);
        TextInputOptions.SetReturnKeyType(text, TextInputReturnKeyType.Return);
        TextInputOptions.SetAutoCapitalization(text, true);
        name.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                text.Focus();
            }
        };
        var trouble = PhoneStyle.Text(size: 14);
        trouble.IsVisible = false;
        AutomationProperties.SetLiveSetting(trouble, AutomationLiveSetting.Polite);
        var extra = new StackPanel { Spacing = 8 };
        extra.Children.Add(name);
        extra.Children.Add(text);
        extra.Children.Add(trouble);
        var isSaving = false;
        var isLeft = false;
        cards.Show(new PhoneCard(extra, title, "Everybody can read this in your profile.",
        [
            new CardChoice("Save", () =>
            {
                if (isSaving == false)
                {
                    _ = SaveAsync();
                }

                return false;
            }, IsMain: true),
            new CardChoice("Cancel", () => { _draft = null; }),
        ], Dismissed: () =>
        {
            isLeft = true;
            Keep();
        }, Extra: extra));

        void Keep() => _draft = (oldName, name.Text ?? string.Empty, text.Text ?? string.Empty);

        async Task SaveAsync()
        {
            var newName = name.Text?.Trim() ?? string.Empty;
            if (newName.Length == 0)
            {
                Tell("It needs a name.", PhoneStyle.Trouble);
                return;
            }

            isSaving = true;
            name.IsReadOnly = text.IsReadOnly = true;
            Tell("Saving…", PhoneStyle.Quiet);
            // Kept as a draft too: the card can be left while the grid is asked
            Keep();
            var problem = await save(newName, text.Text?.Trim() ?? string.Empty).ConfigureAwait(true);
            isSaving = false;
            name.IsReadOnly = text.IsReadOnly = false;
            if (problem.Length > 0)
            {
                if (isLeft)
                {
                    viewModel.Announcer.Announce(problem, AnnouncementPriority.Assertive);
                }

                Tell(problem, PhoneStyle.Trouble);
                return;
            }

            _draft = null;
            viewModel.Announcer.Announce("Saved.", AnnouncementPriority.Polite);
            cards.Remove(extra);
        }

        void Tell(string what, IBrush brush)
        {
            trouble.Text = what;
            trouble.Foreground = brush;
            trouble.IsVisible = true;
        }
    }
}
