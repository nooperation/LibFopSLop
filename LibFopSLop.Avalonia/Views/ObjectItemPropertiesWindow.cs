using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// The properties of an item in an object (show_task_item_profile, LLSidepanelItemInfo): name, description and the
    /// permissions it goes on with. Closes with the changes, or with null when nothing was changed.
    /// </summary>
    public sealed class ObjectItemPropertiesWindow : Window
    {
        private const uint Copy = (uint)ObjectPermissionBits.Copy;
        private const uint Modify = (uint)ObjectPermissionBits.Modify;
        private const uint Transfer = (uint)ObjectPermissionBits.Transfer;

        private readonly TextBox _name = new() { Name = "NameBox", MaxLength = 63 };
        private readonly TextBox _description = new() { Name = "DescriptionBox", MaxLength = 127 };
        private readonly CheckBox _nextModify = new() { Name = "NextModifyCheck", Content = "Modify" };
        private readonly CheckBox _nextCopy = new() { Name = "NextCopyCheck", Content = "Copy" };
        private readonly CheckBox _nextTransfer = new() { Name = "NextTransferCheck", Content = "Transfer" };
        private readonly CheckBox _shareWithGroup = new() { Name = "ShareWithGroupCheck", Content = "Share with group" };
        private readonly CheckBox _everyoneCopy = new() { Name = "EveryoneCopyCheck", Content = "Anyone may copy" };
        private readonly InventoryItemDetails? _details;

        public ObjectItemPropertiesWindow()
        {
        }

        internal ObjectItemPropertiesWindow(ObjectContentsItemViewModel item, bool canChange, Guid selfId)
        {
            _details = item.Details;
            Title = $"Properties: {item.Name}";
            Width = 460;
            SizeToContent = SizeToContent.Height;
            CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Bind(BackgroundProperty, this.GetResourceObservable("ViewerWindowBackground"));

            var canEdit = canChange && ObjectContentsRules.AllowsModify(item.Rights);
            var ownsItem = canEdit && _details.OwnerId == selfId;
            _name.Text = item.Details.Item.Name;
            _description.Text = item.Description;
            _name.IsEnabled = _description.IsEnabled = canEdit;
            AutomationProperties.SetName(_name, "Name");
            AutomationProperties.SetName(_description, "Description");

            var next = _details.NextOwnerMask ?? 0;
            _nextModify.IsChecked = (next & Modify) != 0;
            _nextCopy.IsChecked = (next & Copy) != 0;
            _nextTransfer.IsChecked = (next & Transfer) != 0;
            _shareWithGroup.IsChecked = ((_details.GroupMask ?? 0) & Copy) != 0;
            _everyoneCopy.IsChecked = ((_details.EveryoneMask ?? 0) & Copy) != 0;
            var owner = _details.OwnerMask ?? uint.MaxValue;
            _nextModify.IsEnabled = ownsItem && (owner & Modify) != 0;
            _nextCopy.IsEnabled = ownsItem && (owner & Copy) != 0;
            _shareWithGroup.IsEnabled = ownsItem;
            _everyoneCopy.IsEnabled = ownsItem && (owner & Copy) != 0 && (owner & Transfer) != 0;
            void KeepFair()
            {
                // An item that can neither be copied nor passed on would be stuck with its next owner
                if (_nextCopy.IsChecked != true)
                {
                    _nextTransfer.IsChecked = true;
                }

                _nextTransfer.IsEnabled = ownsItem && (owner & Transfer) != 0 && _nextCopy.IsChecked == true;
            }

            _nextTransfer.IsEnabled = ownsItem && (owner & Transfer) != 0 && _nextCopy.IsChecked == true;
            _nextCopy.Click += (_, _) => KeepFair();

            var save = new Button { Name = "SaveButton", Content = "Save", IsDefault = true, IsEnabled = canEdit, MinWidth = 90 };
            save.Click += (_, _) => Close(ReadEdit());
            var cancel = new Button { Name = "CancelButton", Content = "Cancel", IsCancel = true, MinWidth = 90 };
            cancel.Click += (_, _) => Close(null);

            Content = new StackPanel
            {
                Margin = new Thickness(18),
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = item.DisplayName, FontSize = 18, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = item.Summary, Classes = { "muted" } },
                    new TextBlock { Text = "Name" },
                    _name,
                    new TextBlock { Text = "Description" },
                    _description,
                    new TextBlock { Text = "The next owner may", Margin = new Thickness(0, 6, 0, 0) },
                    Row(_nextModify, _nextCopy, _nextTransfer),
                    Row(_shareWithGroup, _everyoneCopy),
                    new TextBlock { Text = $"Creator {item.CreatorText}{Environment.NewLine}Item {item.ItemIdText}{Environment.NewLine}Asset {item.AssetIdText}", Classes = { "muted" }, TextWrapping = TextWrapping.Wrap },
                    Row(save, cancel),
                },
            };
        }

        private static StackPanel Row(params Control[] controls)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            row.Children.AddRange(controls);
            return row;
        }

        private ObjectInventoryItemEdit? ReadEdit()
        {
            var name = _name.Text?.Trim() ?? string.Empty;
            return _details is null ? null : EditFor(_details, name, _description.Text ?? string.Empty,
                new BulkPermissionOptions(0, _shareWithGroup.IsChecked == true, _everyoneCopy.IsChecked == true, _nextModify.IsChecked == true, _nextCopy.IsChecked == true, _nextTransfer.IsChecked == true));
        }

        /// <summary>Only what differs from the item, so that an untouched mask keeps bits this window does not show; null for no change.</summary>
        internal static ObjectInventoryItemEdit? EditFor(InventoryItemDetails details, string name, string description, BulkPermissionOptions wanted)
        {
            const uint NextShown = Copy | Modify | Transfer;
            var edit = new ObjectInventoryItemEdit
            {
                Name = name.Length > 0 && name != details.Item.Name ? name : null,
                Description = description != details.Item.Description ? description : null,
                NextOwnerMask = ((details.NextOwnerMask ?? 0) & NextShown) != (wanted.NextOwnerMask & NextShown) ? wanted.NextOwnerMask : null,
                GroupMask = ((details.GroupMask ?? 0) & Copy) != (wanted.GroupMask & Copy) ? wanted.GroupMask : null,
                EveryoneMask = ((details.EveryoneMask ?? 0) & Copy) != wanted.EveryoneMask ? wanted.EveryoneMask : null,
            };
            return edit == new ObjectInventoryItemEdit() ? null : edit;
        }
    }
}
