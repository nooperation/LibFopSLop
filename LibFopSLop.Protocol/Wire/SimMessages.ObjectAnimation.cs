namespace LibFopSLop.Protocol.Wire
{
    /// <summary>One signaled animation and its sequence number for an animated object (ObjectAnimation, High 30).</summary>
    public sealed record SimObjectAnimation(Guid AnimationId, int SequenceId);

    public static partial class SimMessages
    {
        internal static bool TryReadObjectAnimation(ReadOnlySpan<byte> body, int maximumRows, out Guid senderId, out SimObjectAnimation[] animations)
        {
            senderId = Guid.Empty;
            animations = [];
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var id) == false || reader.TryBlockCount(out var count) == false || count > maximumRows)
            {
                return false;
            }

            var results = new SimObjectAnimation[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryGuid(out var animationId) == false || reader.TryInt32(out var sequence) == false)
                {
                    return false;
                }

                results[index] = new SimObjectAnimation(animationId, sequence);
            }

            if (reader.Remaining != 0)
            {
                return false;
            }

            senderId = id;
            animations = results;
            return true;
        }
    }
}
