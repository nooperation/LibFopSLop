using System.Numerics;

namespace LibFopSLop.Client
{
    /// <summary>
    /// One attachment the simulator reports in the agent's own appearance message. The id is the
    /// attachment object's region UUID; correlate it with the object's AttachItemID name-value to
    /// find the inventory item.
    /// </summary>
    public sealed record AvatarAttachment(Guid ObjectId, byte AttachmentPoint)
    {
        /// <summary>Historical name for <see cref="ObjectId"/>; this is not an inventory item id.</summary>
        public Guid ItemId => ObjectId;
    }

    /// <summary>Accepted self AvatarAppearance message: the simulator's outfit version, flags, hover offset and attachments.</summary>
    public sealed record SelfAppearance(int AppearanceVersion, int CofVersion, uint Flags, Vector3? HoverHeight, IReadOnlyList<AvatarAttachment> Attachments);

    public sealed record SelfAppearanceReceivedEvent(SelfAppearance Appearance) : ClientEvent;
}
