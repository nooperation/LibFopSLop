using System.Buffers.Binary;

namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        public static bool TryReadSelfAppearance(ReadOnlySpan<byte> body, Guid agent, out int cofVersion)
        {
            cofVersion = -1;
            if (body.Length < 17 || ReadGuid(body) != agent || TryReadField(ref body, 17, 2, out var textures) == false || textures.IsEmpty)
            {
                return false;
            }
            if (TryReadField(ref body, 0, 1, out var parameters) == false || parameters.IsEmpty || body.IsEmpty || body[0] != 1 || body.Length < 10 || body[1] == 0)
            {
                return false;
            }

            var version = BinaryPrimitives.ReadInt32LittleEndian(body[2..]);
            body = body[10..];
            if (SkipAppearanceBlocks(ref body, 12) == false || SkipAppearanceBlocks(ref body, 17) == false || body.IsEmpty == false || version < 0)
            {
                return false;
            }

            cofVersion = version;
            return true;
        }

        private static bool SkipAppearanceBlocks(ref ReadOnlySpan<byte> body, int blockSize)
        {
            if (body.IsEmpty)
            {
                return true;
            }

            var length = 1 + body[0] * blockSize;
            if (body.Length < length)
            {
                return false;
            }

            body = body[length..];
            return true;
        }
    }
}
