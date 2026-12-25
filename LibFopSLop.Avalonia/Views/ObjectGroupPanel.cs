using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The group of an object: its name, and for the owner setting another and deeding the object to it.</summary>
    public sealed class ObjectGroupPanel : StackPanel
    {
        private readonly Button _name = new() { HorizontalAlignment = HorizontalAlignment.Left };
        private readonly ComboBox _choice = new() { MinWidth = 160, MaxWidth = 260 };
        private readonly Button _set = new() { Content = "Set group" };
        private readonly Button _deed = new() { Content = "Deed to group…" };
        private readonly TextBlock _note = new() { TextWrapping = TextWrapping.Wrap };
        private readonly WrapPanel _change;
        private MainViewModel? _owner;
        private ObjectProperties? _properties;
        private IReadOnlyList<Guid> _rootIds = [];
        private string _groupName = string.Empty;
        private bool _isBusy;

        public ObjectGroupPanel()
        {
            Spacing = 4;
            _name.Classes.Add("chatSender");
            _note.Classes.Add("muted");
            AutomationProperties.SetName(_choice, "Group to set");
            _name.Click += (_, _) => _owner?.RequestGroupInfo(_properties?.GroupId ?? Guid.Empty, _groupName);
            _choice.SelectionChanged += (_, _) => UpdateButtons();
            _set.Click += async (_, _) => await SetAsync();
            _deed.Click += async (_, _) => await DeedAsync();
            _change = new WrapPanel { ItemSpacing = 6, LineSpacing = 4, Children = { _choice, _set, _deed } };
            Children.Add(_name);
            Children.Add(_change);
            Children.Add(_note);
            Show(null, null, [], isRoot: false, isGroupOwned: false);
        }

        /// <summary>The group changed, or the object went to it: the properties have to be read again.</summary>
        public event EventHandler? GroupChanged;

        /// <param name="rootIds">The objects a change applies to. Only a single one can be deeded.</param>
        /// <param name="isRoot">Only whole objects in the world have a group of their own.</param>
        public void Show(MainViewModel? owner, ObjectProperties? properties, IReadOnlyList<Guid> rootIds, bool isRoot, bool isGroupOwned)
        {
            // The edit window refreshes with every update of the object; the choice the user is making has to stay
            var isSame = _owner == owner && _properties == properties && _rootIds.SequenceEqual(rootIds);
            _owner = owner;
            _properties = properties;
            _rootIds = rootIds;
            _change.IsVisible = isRoot && properties is not null && owner is not null
                && ObjectPermissionEditRules.CanSetGroup(properties.OwnerId, isGroupOwned, owner.SelfId);
            if (isSame == false)
            {
                var groupId = properties?.GroupId ?? Guid.Empty;
                ShowNote(string.Empty);
                _choice.ItemsSource = _change.IsVisible ? owner!.ObjectGroupChoices() : [];
                _choice.SelectedItem = _choice.Items.OfType<ObjectGroupChoice>().FirstOrDefault(choice => choice.GroupId == groupId);
                ShowName(groupId, properties is null ? "Not reported" : "No group");
                if (groupId != Guid.Empty)
                {
                    _ = ResolveNameAsync(groupId);
                }
            }

            UpdateButtons();
        }

        private void ShowNote(string text)
        {
            _note.Text = text;
            _note.IsVisible = text.Length > 0;
        }

        private void ShowName(Guid groupId, string name)
        {
            _groupName = groupId == Guid.Empty ? string.Empty : name;
            _name.Content = name;
            _name.IsEnabled = groupId != Guid.Empty;
            AutomationProperties.SetName(_name, groupId == Guid.Empty ? name : $"Open group {name}");
        }

        private async Task ResolveNameAsync(Guid groupId)
        {
            ShowName(groupId, groupId.ToString("D"));
            if (_owner is { } owner && await owner.FindGroupNameAsync(groupId) is { } name && _properties?.GroupId == groupId)
            {
                ShowName(groupId, name);
            }
        }

        private void UpdateButtons()
        {
            var chosen = (_choice.SelectedItem as ObjectGroupChoice)?.GroupId;
            _choice.IsEnabled = _isBusy == false;
            _set.IsEnabled = _isBusy == false && chosen is not null && (chosen != _properties?.GroupId || _rootIds.Count > 1);
            var obstacle = _change.IsVisible == false || _properties is not { } properties || _owner is not { } owner
                ? string.Empty
                : _rootIds.Count > 1
                    ? "Select a single object to deed it."
                    : ObjectPermissionEditRules.DeedObstacle(properties.OwnerMask, properties.GroupMask, properties.GroupId, owner.GroupPowersIn(properties.GroupId));
            _deed.IsEnabled = _isBusy == false && obstacle is null;
            ToolTip.SetTip(_deed, obstacle);
            ToolTip.SetShowOnDisabled(_deed, true);
            AutomationProperties.SetHelpText(_deed, obstacle ?? "The group becomes the owner.");
        }

        private async Task SetAsync()
        {
            if (_owner is { } owner && _choice.SelectedItem is ObjectGroupChoice choice)
            {
                await ChangeAsync(() => owner.SetObjectGroupAsync(_rootIds, choice.GroupId));
            }
        }

        private async Task DeedAsync()
        {
            if (_owner is not { ConfirmAsync: { } confirm } owner || _properties is not { } properties || _rootIds is not [var rootId])
            {
                return;
            }

            var name = string.IsNullOrWhiteSpace(properties.Name) ? "this object" : properties.Name;
            if (await confirm(
                    "Deed to group",
                    $"Give {name} to the group {_groupName}? The group will own it and receive the L$ paid into it. Only members whose role allows it can change it or take it back."))
            {
                await ChangeAsync(() => owner.DeedObjectAsync(rootId, properties.GroupId));
            }
        }

        private async Task ChangeAsync(Func<Task<MainViewModel.ObjectEditOutcome>> change)
        {
            _isBusy = true;
            UpdateButtons();
            try
            {
                var outcome = await change();
                ShowNote(outcome.Success ? string.Empty : outcome.Error ?? "The group could not be changed.");
                if (outcome.Success)
                {
                    GroupChanged?.Invoke(this, EventArgs.Empty);
                }
            }
            catch (OperationCanceledException)
            {
                // Signed out meanwhile
            }
            finally
            {
                _isBusy = false;
                UpdateButtons();
            }
        }
    }
}
