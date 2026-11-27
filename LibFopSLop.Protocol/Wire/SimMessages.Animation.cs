namespace LibFopSLop.Protocol.Wire
{
    public readonly record struct SimAnimation(Guid Id, int Sequence);

    public static partial class SimMessages
    {
        public static bool TryReadAvatarAnimations(ReadOnlySpan<byte> body, Guid agent, out SimAnimation[] animations)
        {
            return TryReadAvatarAnimations(body, agent, out animations, out _);
        }

        internal static bool TryReadAvatarAnimations(ReadOnlySpan<byte> body, Guid agent, out SimAnimation[] animations, out Guid[] sources)
        {
            animations = [];
            sources = [];
            if (body.Length < GuidSize || ReadGuid(body) != agent)
            {
                return false;
            }

            return TryReadAvatarAnimations(body, out _, out animations, out sources);
        }

        public static bool TryReadAvatarAnimations(ReadOnlySpan<byte> body, out Guid avatarId, out SimAnimation[] animations, out Guid[] sources)
        {
            avatarId = Guid.Empty;
            animations = [];
            sources = [];
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var sender) == false || sender == Guid.Empty || reader.TryBlockCount(out var animationCount) == false)
            {
                return false;
            }

            var entries = new SimAnimation[animationCount];
            for (var index = 0; index < entries.Length; index++)
            {
                if (reader.TryGuid(out var animationId) == false || reader.TryInt32(out var sequence) == false)
                {
                    return false;
                }

                entries[index] = new SimAnimation(animationId, sequence);
            }

            Guid[] sourceIds = [];
            if (reader.AtEnd == false)
            {
                if (reader.TryBlockCount(out var sourceCount) == false)
                {
                    return false;
                }

                sourceIds = new Guid[Math.Min(animationCount, sourceCount)];
                for (var index = 0; index < sourceCount; index++)
                {
                    if (reader.TryGuid(out var sourceId) == false)
                    {
                        return false;
                    }
                    if (index < sourceIds.Length)
                    {
                        sourceIds[index] = sourceId;
                    }
                }

                if (reader.AtEnd == false)
                {
                    if (reader.TryBlockCount(out var physicalEventCount) == false)
                    {
                        return false;
                    }

                    for (var index = 0; index < physicalEventCount; index++)
                    {
                        if (reader.TryBinary8(out var ignoredPhysicalEvent) == false)
                        {
                            return false;
                        }
                    }
                }
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            avatarId = sender;
            animations = entries;
            sources = sourceIds;
            return true;
        }

    }
}
