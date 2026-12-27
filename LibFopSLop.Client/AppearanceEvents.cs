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

    /// <summary>One object the agent wears. The item id is empty while the object itself has not been received yet.</summary>
    public sealed record WornAttachment(Guid ObjectId, Guid ItemId, AttachmentPoint Point);

    /// <summary>Accepted self AvatarAppearance message, including the texture entry and visual parameters.</summary>
    public sealed record SelfAppearance(int AppearanceVersion, int CofVersion, uint Flags, Vector3? HoverHeight, IReadOnlyList<AvatarAttachment> Attachments)
    {
        public ReadOnlyMemory<byte> TextureEntry { get; init; }

        public ReadOnlyMemory<byte> VisualParameters { get; init; }
    }

    public sealed record SelfAppearanceReceivedEvent(SelfAppearance Appearance) : ClientEvent;
}
