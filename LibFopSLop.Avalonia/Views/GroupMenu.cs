using Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The menu of a group, the same in every list and window (<see cref="GroupMenuRules"/>).</summary>
    public static class GroupMenu
    {
        public static ContextMenu Build(MainViewModel viewModel, Window owner, Guid groupId, string name)
        {
            var menu = new ContextMenu();
            AddTo(menu.Items, viewModel, owner, groupId, name);
            return menu;
        }

        /// <summary>Adds the entries to a menu that has others too.</summary>
        internal static void AddTo(ItemCollection items, MainViewModel viewModel, Window owner, Guid groupId, string name)
        {
            var group = viewModel.FindOwnGroup(groupId);
            foreach (var action in GroupMenuRules.Plan(viewModel.DescribeGroupForMenu(groupId)))
            {
                items.Add(action switch
                {
                    GroupAction.Separator => new Separator(),
                    GroupAction.TagByPlace when viewModel.GroupTagPlaceHere is { } here => CreateTagItem(viewModel, groupId, name, here.Parcel, here.Region),
                    GroupAction.Quiet => CreateQuietItem(viewModel, groupId, name),
                    GroupAction.ReceiveNotices => CreateCheck(action, group!.AcceptNotices, on => ResidentMenu.Run(viewModel, () => viewModel.ChangeGroupsAsync([group], on, null))),
                    GroupAction.ShowInProfile => CreateCheck(action, viewModel.IsGroupInProfile(groupId) == true, on => ResidentMenu.Run(viewModel, () => viewModel.ChangeGroupsAsync([group!], null, on))),
                    _ => ResidentMenu.CreateMenuItem(GroupMenuRules.Label(action), () => ResidentMenu.Run(viewModel, () => DoAsync(action, viewModel, owner, groupId, name))),
                });
            }
        }

        private static async Task DoAsync(GroupAction action, MainViewModel viewModel, Window owner, Guid groupId, string name)
        {
            await ResidentMenu.LetMenuCloseAsync();
            switch (action)
            {
                case GroupAction.Info:
                    viewModel.RequestGroupInfo(groupId, name);
                    break;
                case GroupAction.Notices:
                    viewModel.RequestGroupNotices(groupId, name);
                    break;
                case GroupAction.Chat:
                    await viewModel.OpenGroupChatByIdAsync(groupId, name);
                    break;
                case GroupAction.VoiceCall:
                    await viewModel.StartGroupVoiceCallAsync(groupId, name);
                    break;
                case GroupAction.Activate:
                    await viewModel.ActivateGroupByIdAsync(groupId, name);
                    break;
                case GroupAction.ClearActive:
                    await viewModel.ClearActiveGroupAsync();
                    break;
                case GroupAction.CopyName:
                    await ResidentMenu.CopyAsync(viewModel, owner, name, "Name copied to the clipboard.");
                    break;
                case GroupAction.CopyUrl:
                    await ResidentMenu.CopyAsync(viewModel, owner, $"secondlife:///app/group/{groupId:D}/about", "Group URL copied to the clipboard.");
                    break;
                case GroupAction.CopyId:
                    await ResidentMenu.CopyAsync(viewModel, owner, groupId.ToString("D"), "UUID copied to the clipboard.");
                    break;
                case GroupAction.Leave:
                    await viewModel.LeaveGroupByIdAsync(groupId, name);
                    break;
            }
        }

        private static MenuItem CreateTagItem(MainViewModel viewModel, Guid groupId, string name, string parcel, string region)
        {
            var item = new MenuItem { Header = GroupMenuRules.Label(GroupAction.TagByPlace) };
            item.Items.Add(ResidentMenu.CreateMenuItem($"On this parcel ({ResidentMenu.WithoutAccessKey(parcel)})", () => viewModel.SetGroupTagHere(groupId, name, wholeRegion: false)));
            item.Items.Add(ResidentMenu.CreateMenuItem($"In this region ({ResidentMenu.WithoutAccessKey(region)})", () => viewModel.SetGroupTagHere(groupId, name, wholeRegion: true)));
            item.Items.Add(ResidentMenu.CreateMenuItem("Places…", viewModel.RequestGroupTagPlaces));
            return item;
        }

        private static MenuItem CreateQuietItem(MainViewModel viewModel, Guid groupId, string name)
        {
            if (viewModel.IsGroupQuiet(groupId))
            {
                return ResidentMenu.CreateMenuItem("Hear chat again", () => viewModel.SetGroupQuiet(groupId, name, false));
            }

            var item = new MenuItem { Header = GroupMenuRules.Label(GroupAction.Quiet) };
            item.Items.Add(ResidentMenu.CreateMenuItem("Until I want it again", () => viewModel.SetGroupQuiet(groupId, name, true)));
            foreach (var pause in MainViewModel.GroupPauses)
            {
                item.Items.Add(ResidentMenu.CreateMenuItem($"For {pause.Label}", () => viewModel.PauseGroup(groupId, name, pause.Length)));
            }

            return item;
        }

        private static MenuItem CreateCheck(GroupAction action, bool isOn, Action<bool> change)
        {
            var item = ResidentMenu.CreateMenuItem(GroupMenuRules.Label(action), () => change(isOn == false));
            item.ToggleType = MenuItemToggleType.CheckBox;
            item.IsChecked = isOn;
            return item;
        }
    }
}
