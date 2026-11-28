using System.Numerics;

namespace LibFopSLop.Client
{
    /// <summary>One attachment the simulator reports in the agent's own appearance message.</summary>
    public sealed record AvatarAttachment(Guid ItemId, byte AttachmentPoint);

    /// <summary>Accepted self AvatarAppearance message: the simulator's outfit version, flags, hover offset and attachments.</summary>
    public sealed record SelfAppearance(int AppearanceVersion, int CofVersion, uint Flags,
        Vector3? HoverHeight, IReadOnlyList<AvatarAttachment> Attachments);

    public sealed record SelfAppearanceReceivedEvent(SelfAppearance Appearance) : ClientEvent;
}