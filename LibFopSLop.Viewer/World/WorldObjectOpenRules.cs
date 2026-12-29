using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// final_click_action's Open gate, ported from <c>LLViewerObject::allowOpen</c>
    /// (indra/newview/llviewerobject.cpp:7129-7134): an object can only be opened when it holds
    /// inventory and the agent owns it or has modify rights. The official reads the flags of the root
    /// edit object, so callers pass the linkset root's flags; a part inherits its root's permissions.
    /// </summary>
    public static class WorldObjectOpenRules
    {
        public static bool CanOpen(ObjectFlags rootFlags)
        {
            var hasContents = (rootFlags & ObjectFlags.InventoryEmpty) == 0;
            var canEdit = (rootFlags & (ObjectFlags.OwnedByYou | ObjectFlags.CanModify)) != 0;
            return hasContents && canEdit;
        }
    }
}
