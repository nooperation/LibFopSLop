using System.Text;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record GroupNoticePageEvent(Guid GroupId, IReadOnlyList<GroupNoticeSummary> Notices) : ClientEvent;

    public sealed record RequestedGroupNoticeEvent(GroupNoticeEvent Notice) : ClientEvent;
}
