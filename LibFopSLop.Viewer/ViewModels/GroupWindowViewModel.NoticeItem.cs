using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The item that goes out with a group notice (LLPanelGroupNotices::setItem, llpanelgroupnotices.cpp:328).</summary>
    public sealed partial class GroupWindowViewModel
    {
        private InventoryItem? _noticeItem;

        public InventoryItem? NoticeItem
        {
            get => _noticeItem;
            private set
            {
                if (SetProperty(ref _noticeItem, value))
                {
                    OnPropertyChanged(nameof(HasNoticeItem));
                    OnPropertyChanged(nameof(NoticeItemText));
                }
            }
        }

        public bool HasNoticeItem => NoticeItem is not null;

        public string NoticeItemText => NoticeItem is { } item
            ? $"{item.Name} ({InventoryText.AssetKind(item.AssetType, item.InventoryType)})"
            : "Nothing. Drag an item here from the inventory, or choose one.";

        public bool CanSendNotices => IsMember && (MyPowers & GroupPowerCatalog.NoticesSend) != 0;

        /// <summary>Why this item cannot go with a notice, or null when it can.</summary>
        public string? RefusesNoticeItem(InventoryItem item)
        {
            return NoticeItemRules.Refusal(item, _owner.SelfId, IsAttached(item.Id));
        }

        public void AttachToNotice(InventoryItem item)
        {
            if (RefusesNoticeItem(item) is { } refusal)
            {
                Status = refusal;
                _owner.Announcer.Announce(refusal, AnnouncementPriority.Assertive);
                return;
            }

            NoticeItem = item;
            Status = $"{item.Name} goes with the notice.";
            _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            DiagnosticsHub.Record("group", "Item attached to a notice.", new { group = GroupId, item = item.Id, item.Name, item.AssetType });
        }

        public void RemoveNoticeItem()
        {
            if (NoticeItem is not null)
            {
                NoticeItem = null;
                Status = "The notice goes out without an item.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
        }

        private bool IsAttached(Guid itemId)
        {
            return _owner.Client is { } client
                && client.Objects.GetObserved().Any(candidate => candidate.AttachmentItemId == itemId && candidate.AttachmentState is > 0);
        }
    }

    /// <summary>LLGiveInventory::isInventoryGroupGiveAcceptable (llgiveinventory.cpp:149-180).</summary>
    public static class NoticeItemRules
    {
        private const uint Transfer = 0x2000;
        private const uint Copy = 0x8000;
        private const int ObjectAsset = 6;

        /// <summary>Permissions that are not known are left to the grid, which checks them again.</summary>
        public static string? Refusal(InventoryItem item, Guid self, bool isAttached)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (item.OwnerId is { } owner && owner != self)
            {
                return $"{item.Name} is not yours to give.";
            }

            if (item.OwnerMask is { } mask && (mask & (Transfer | Copy)) != (Transfer | Copy))
            {
                return $"{item.Name} cannot go with a notice: you need the right to copy it and to give it away.";
            }

            return isAttached && item.AssetType == ObjectAsset ? $"Take off {item.Name} before giving it to the group." : null;
        }
    }
}
