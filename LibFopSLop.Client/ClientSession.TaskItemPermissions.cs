using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        /// <summary>GP_OBJECT_MANIPULATE (roles_constants.h:127), the power the viewer passes as group_proxy_power.</summary>
        private const ulong GroupPowerObjectManipulate = 1UL << 38;

        /// <summary>
        /// Evaluates a task-inventory item permission the way the viewer does for
        /// LLPermissions::allowOperationBy under LLAgent::allowOperation(PERM_*, perms, GP_OBJECT_MANIPULATE):
        /// the owner (or a group member with object-manipulate power, for a group-owned item) uses OwnerMask,
        /// another member of the item's group uses GroupMask or EveryoneMask, and everyone else uses EveryoneMask.
        /// </summary>
        private bool AllowsTaskItemPermission(InventoryItemDetails details, ObjectPermissionBits operation)
        {
            var bit = (uint)operation;
            var groupId = details.GroupId is { } explicitGroup && explicitGroup != Guid.Empty
                ? explicitGroup
                : details.IsGroupOwned == true ? details.OwnerId : null;
            GroupMembershipEvent? membership = null;
            if (groupId is { } group)
            {
                _groupMemberships.TryGetValue(group, out membership);
            }

            if (details.IsGroupOwned == true && membership is not null
                && (membership.GroupPowers & GroupPowerObjectManipulate) != 0)
            {
                return AllowsMask(details.OwnerMask, bit);
            }

            if (details.IsGroupOwned != true && details.OwnerId == AgentId)
            {
                return AllowsMask(details.OwnerMask, bit);
            }

            return membership is not null
                ? AllowsMask(details.GroupMask, bit) || AllowsMask(details.EveryoneMask, bit)
                : AllowsMask(details.EveryoneMask, bit);
        }

        private static bool AllowsMask(uint? mask, uint bit) => mask is { } value && (value & bit) != 0;
    }
}
