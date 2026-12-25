namespace LibFopSLop.Client
{
    /// <summary>An item was asked for by the id of a link to it.</summary>
    internal sealed class InventoryLinkException(Guid targetId) : InvalidOperationException("The specified entry is a link, not a base item.")
    {
        /// <summary>What the link points to, or empty when the grid did not say.</summary>
        public Guid TargetId { get; } = targetId;
    }
}
