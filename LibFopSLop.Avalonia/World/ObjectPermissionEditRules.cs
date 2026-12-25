using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// The enable rules from LLPanelPermissions (llpanelpermissions.cpp): self-owned objects are
    /// editable; group-owned objects require the active group and GP_OBJECT_MANIPULATE. Everyone
    /// move needs owner move; everyone copy needs owner copy and transfer; next-owner modify/copy
    /// need the base mask bits; next-owner transfer needs next-owner copy. The simulator enforces
    /// the same rules, so these only decide whether a checkbox is offered.
    /// </summary>
    public static class ObjectPermissionEditRules
    {
        public const ulong GroupPowerObjectDeed = 1UL << 36;
        public const ulong GroupPowerObjectManipulate = 1UL << 38;
        public const ulong GroupPowerObjectSetSale = 1UL << 39;

        public static bool CanChange(
            Guid ownerId,
            bool groupOwned,
            Guid groupId,
            Guid selfId,
            Guid activeGroupId,
            ulong activeGroupPowers)
        {
            if (groupOwned == false)
            {
                return ownerId == selfId;
            }

            return groupId != Guid.Empty
                && activeGroupId == groupId
                && (activeGroupPowers & GroupPowerObjectManipulate) != 0;
        }

        /// <summary>
        /// LLPanelPermissions' has_change_sale_ability: self-owned, or group-owned under the active
        /// group with GP_OBJECT_SET_SALE. The caller also requires owner transfer (and this client's
        /// library requires modify, as SetSaleInfoAsync gates on it).
        /// </summary>
        public static bool CanChangeSale(
            Guid ownerId,
            bool groupOwned,
            Guid groupId,
            Guid selfId,
            Guid activeGroupId,
            ulong activeGroupPowers)
        {
            if (groupOwned == false)
            {
                return ownerId == selfId;
            }

            return groupId != Guid.Empty
                && activeGroupId == groupId
                && (activeGroupPowers & GroupPowerObjectSetSale) != 0;
        }

        /// <summary>The Set button of the group (llpanelpermissions.cpp:518): the agent itself owns the object.</summary>
        public static bool CanSetGroup(Guid ownerId, bool groupOwned, Guid selfId)
        {
            return groupOwned == false && selfId != Guid.Empty && ownerId == selfId;
        }

        /// <summary>The Deed button (llpanelpermissions.cpp:810-830): why it is off, or null when it is on.</summary>
        public static string? DeedObstacle(uint ownerMask, uint groupMask, Guid groupId, ulong groupPowers)
        {
            if (groupId == Guid.Empty)
            {
                return "To deed the object, set a group first.";
            }

            if ((groupPowers & GroupPowerObjectDeed) == 0)
            {
                return "Your role in this group does not let you deed objects to it.";
            }

            if ((ownerMask & (uint)ObjectPermissionBits.Transfer) == 0)
            {
                return "You may not transfer this object, so it cannot be deeded.";
            }

            return (groupMask & (uint)ObjectPermissionBits.Move) == 0 ? "To deed the object, share it with the group first." : null;
        }

        public static bool EveryoneMove(uint ownerMask)
        {
            return (ownerMask & (uint)ObjectPermissionBits.Move) != 0;
        }

        public static bool EveryoneCopy(uint ownerMask)
        {
            return (ownerMask & (uint)ObjectPermissionBits.Copy) != 0
                && (ownerMask & (uint)ObjectPermissionBits.Transfer) != 0;
        }

        public static bool NextOwnerModify(uint baseMask)
        {
            return (baseMask & (uint)ObjectPermissionBits.Modify) != 0;
        }

        public static bool NextOwnerCopy(uint baseMask)
        {
            return (baseMask & (uint)ObjectPermissionBits.Copy) != 0;
        }

        public static bool NextOwnerTransfer(uint nextOwnerMask)
        {
            return (nextOwnerMask & (uint)ObjectPermissionBits.Copy) != 0;
        }

        public static bool GroupShared(uint groupMask)
        {
            const uint shared = (uint)(ObjectPermissionBits.Move | ObjectPermissionBits.Modify | ObjectPermissionBits.Copy);
            return (groupMask & shared) == shared;
        }
    }
}
