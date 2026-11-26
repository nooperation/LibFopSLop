using System.Buffers.Binary;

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
            if (body.Length < 17 || ReadGuid(body) != agent)
            {
                return false;
            }

            var count = body[16];
            var entries = body[17..];
            const int entrySize = 20;
            if (entries.Length < count * entrySize)
            {
                return false;
            }

            var tail = entries[(count * entrySize)..];
            ReadOnlySpan<byte> sourceIds = [];
            if (tail.IsEmpty == false)
            {
                var sourcesSize = 1 + tail[0] * GuidSize;
                if (tail.Length < sourcesSize)
                {
                    return false;
                }

                sourceIds = tail[1..sourcesSize];
                tail = tail[sourcesSize..];
                if (tail.IsEmpty == false)
                {
                    var events = tail[0];
                    tail = tail[1..];
                    for (var i = 0; i < events; i++)
                    {
                        if (TryReadField(ref tail, 0, 1, out _) == false)
                        {
                            return false;
                        }
                    }
                }
            }

            if (tail.IsEmpty == false)
            {
                return false;
            }

            animations = new SimAnimation[count];
            for (var i = 0; i < count; i++)
            {
                var entry = entries[(i * entrySize)..];
                animations[i] = new SimAnimation(ReadGuid(entry), BinaryPrimitives.ReadInt32LittleEndian(entry[16..]));
            }

            sources = new Guid[Math.Min(count, sourceIds.Length / GuidSize)];
            for (var i = 0; i < sources.Length; i++)
            {
                sources[i] = ReadGuid(sourceIds[(i * GuidSize)..]);
            }

            return true;
        }

    }
}
