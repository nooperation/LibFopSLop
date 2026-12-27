using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>What the menu of a group needs to know (<see cref="GroupMenuRules"/>).</summary>
    public sealed partial class MainViewModel
    {
        /// <summary>The membership in a group, or null for one the user is not in.</summary>
        internal GroupViewModel? FindOwnGroup(Guid groupId) => _groupMap.GetValueOrDefault(groupId);

        internal GroupMenuState DescribeGroupForMenu(Guid groupId)
        {
            var group = FindOwnGroup(groupId);
            return new GroupMenuState(
                IsMember: group is not null,
                IsActive: group?.IsActive == true,
                CanCall: CanStartVoiceCall,
                CanTagByPlace: GroupTagPlaceHere is not null,
                IsInProfile: IsGroupInProfile(groupId));
        }
    }
}
