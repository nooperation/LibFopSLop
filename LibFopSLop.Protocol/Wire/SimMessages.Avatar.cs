using System.Buffers.Binary;
using System.Numerics;

namespace LibFopSLop.Protocol.Wire
{
    public readonly record struct AvatarTransform(uint LocalId, uint ParentId, Vector3 Position);

    public static partial class SimMessages
    {
        public static byte[] Viewport(uint circuitCode, Guid agent, Guid session)
        {
            var body = AgentBody(agent, session, 12);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(32), circuitCode);
            // A virtual viewport for the headless camera, not the avatar's dimensions.
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(40), 720);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(42), 1280);
            return body;
        }

        public static byte[] WalkRun(Guid agent, Guid session, bool running)
        {
            var body = AgentBody(agent, session, 1);
            body[32] = running ? (byte)1 : (byte)0;
            return body;
        }

        public static byte[] StopAnimation(Guid agent, Guid session, Guid animation)
        {
            return SetAnimation(agent, session, animation, false);
        }

        /// <summary>The viewer's compatibility shim: four dummy wearable rows with fixed item ids.</summary>
        public static byte[] AgentIsNowWearing(Guid agent, Guid session)
        {
            (Guid Item, byte Type)[] rows =
            [
                (new Guid("db5a4e5f-9da3-44c8-992d-1181c5795498"), 1),
                (new Guid("6969c7cc-f72f-4a76-a19b-c293cce8ce4f"), 2),
                (new Guid("7999702b-b291-48f9-8903-c91dfb828408"), 3),
                (new Guid("566cb59e-ef60-41d7-bfa6-e0f293fbea40"), 4),
            ];
            var body = AgentBody(agent, session, BlockCountSize + rows.Length * (GuidSize + sizeof(byte)));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.BlockCount((byte)rows.Length);
            foreach (var row in rows)
            {
                writer.Guid(row.Item);
                writer.UInt8(row.Type);
            }

            return body;
        }

        public static byte[] SetAnimation(Guid agent, Guid session, Guid animation, bool playing)
        {
            return SetAnimations(agent, session, [(animation, playing)]);
        }

        /// <summary>Builds AgentAnimation with one AnimationList row per entry; use a null id and false for a state reset.</summary>
        public static byte[] SetAnimations(Guid agent, Guid session, IReadOnlyList<(Guid Animation, bool Playing)> animations)
        {
            ArgumentNullException.ThrowIfNull(animations);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(animations.Count, byte.MaxValue);
            const byte PhysicalEventCount = 1;
            const byte EmptyTypeDataLength = 0;
            var body = AgentBody(agent, session, 3 * sizeof(byte) + animations.Count * (GuidSize + sizeof(byte)));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.BlockCount(checked((byte)animations.Count));
            foreach (var animation in animations)
            {
                writer.Guid(animation.Animation);
                writer.Bool(animation.Playing);
            }

            writer.BlockCount(PhysicalEventCount);
            writer.UInt8(EmptyTypeDataLength);
            return body;
        }

        public static bool TryReadSelfTransform(ReadOnlySpan<byte> body, ulong region, Guid agent, out AvatarTransform avatar)
        {
            avatar = default;
            if (!ReadObjectHeader(ref body, region, out var count))
            {
                return false;
            }

            for (var i = 0; i < count; i++)
            {
                var header = body;
                if (!TryReadField(ref body, 40, 1, out var transform) || body.Length < 4)
                {
                    return false;
                }

                if (header[25] == 47 && ReadGuid(header[5..]) == agent && transform.Length is 76 or 140)
                {
                    avatar = new AvatarTransform(BinaryPrimitives.ReadUInt32LittleEndian(header), BinaryPrimitives.ReadUInt32LittleEndian(body), ReadVector(transform[16..]));
                }

                // Skip the remaining ObjectData fields before inspecting any next block.
                if (TrySkipObjectFields(ref body, out _, out _, out _, out _, out _, out _, out _, out _) == false)
                {
                    return false;
                }
            }

            return body.IsEmpty && avatar.LocalId != 0 && IsFinitePosition(avatar.Position);
        }

        public static bool TryReadSelfTersePosition(ReadOnlySpan<byte> body, ulong region, uint localId, out Vector3 position)
        {
            position = default;
            if (localId == 0 || !ReadObjectHeader(ref body, region, out var count))
            {
                return false;
            }

            var matched = false;
            for (var i = 0; i < count; i++)
            {
                if (!TryReadField(ref body, 0, 1, out var transform) || !TryReadField(ref body, 0, 2, out _))
                {
                    return false;
                }

                if (transform.Length >= 60 && transform[5] == 1 && BinaryPrimitives.ReadUInt32LittleEndian(transform) == localId)
                {
                    position = ReadVector(transform[22..]);
                    matched = true;
                }
            }

            return body.IsEmpty && matched && IsFinitePosition(position);
        }

        private static bool ReadObjectHeader(ref ReadOnlySpan<byte> body, ulong region, out int count)
        {
            count = 0;
            if (body.Length < 11 || BinaryPrimitives.ReadUInt64LittleEndian(body) != region)
            {
                return false;
            }

            count = body[10];
            body = body[11..];
            return true;
        }

        private static bool IsFinitePosition(Vector3 position)
        {
            return float.IsFinite(position.X) && float.IsFinite(position.Y) && float.IsFinite(position.Z);
        }
    }
}
