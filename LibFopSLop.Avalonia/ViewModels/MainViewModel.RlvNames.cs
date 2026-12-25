using LibFopSLop.Avalonia.Models;
using LibFopSLop.Client;
using LibFopSLop.Rlv;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Who <c>@shownames</c> hides, and where. In the world (tags, lists, map, tooltips, owners) a hidden resident shows a
    /// stand-in. Someone who gets in touch keeps their name when they are not nearby, or when a conversation with them is
    /// open already. The friends list and conversation titles always show names.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private string _rlvHiddenNamesKey = string.Empty;

        /// <summary>Whether <c>@shownames</c> covers this resident. The user's own name always shows.</summary>
        public bool RlvHidesName(Guid agentId)
        {
            return _rlv is { Enabled: true } rlv && agentId != Guid.Empty && agentId != _selfId && rlv.Permissions.CanShowNames(agentId) == false;
        }

        /// <summary>The name to show for a resident who got in touch, or whom the user is dealing with.</summary>
        public string RlvContactName(Guid agentId, string name)
        {
            return IsHiddenNearby(agentId) ? RlvNameFor(agentId, name) : name;
        }

        /// <summary>
        /// The name to show for the creator of something. A creator who is neither its owner nor here says nothing about
        /// who is nearby and keeps their name.
        /// </summary>
        public string RlvCreatorName(Guid creatorId, Guid ownerId, string name)
        {
            return creatorId == ownerId || _avatarMap.ContainsKey(creatorId) ? RlvNameFor(creatorId, name) : name;
        }

        /// <summary>
        /// Whether something that shows who a resident is (a profile, a new conversation) may be opened from the world. When
        /// it may not, the reason goes to the transcript.
        /// </summary>
        private bool RlvPermitsIdentifying(Guid agentId)
        {
            if (IsHiddenNearby(agentId) == false)
            {
                return true;
            }

            AddSystemMessage("Unable to show who that is due to RLV restrictions.", ChatMessageKind.Notice);
            return false;
        }

        /// <summary>The resident's own name for messages to the grid, when the caller only has the stand-in.</summary>
        private string UnhiddenName(Guid agentId, string name)
        {
            return RlvHidesName(agentId) && _avatarMap.TryGetValue(agentId, out var avatar) && avatar.Name.Length > 0 ? avatar.Name : name;
        }

        private bool IsHiddenNearby(Guid agentId)
        {
            return RlvHidesName(agentId) && _avatarMap.ContainsKey(agentId) && HasDirectConversation(agentId) == false;
        }

        /// <summary>Redraws the names on screen when a restriction hides or shows some of them.</summary>
        private void RefreshRlvNames()
        {
            var key = string.Empty;
            if (_rlv is { Enabled: true } rlv && rlv.Permissions.CanShowNames(null) == false)
            {
                key = "hidden|" + string.Join('|', rlv.Restrictions.GetRestrictionsByType(RlvRestrictionType.ShowNames)
                    .Concat(rlv.Restrictions.GetRestrictionsByType(RlvRestrictionType.ShowNamesSec))
                    .Select(static restriction => $"{restriction.Sender}:{string.Join(',', restriction.Args)}")
                    .Order(StringComparer.Ordinal));
            }

            if (key == _rlvHiddenNamesKey)
            {
                return;
            }

            _rlvHiddenNamesKey = key;
            RefreshNameFormatting();
            RefreshConversationLabels();
            RefreshNameTagDirectory();
            foreach (var row in NearbyObjects)
            {
                row.RefreshOwnerName();
            }

            RebuildNearbyFilteredCollections();
            UpdateMapProjection();
        }
    }
}
