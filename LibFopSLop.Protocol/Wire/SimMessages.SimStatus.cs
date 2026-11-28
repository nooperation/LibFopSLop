namespace LibFopSLop.Protocol.Wire
{
    /// <summary>One MeanCollisionAlert row. The viewer only shows a dialog; the type byte is the collision kind.</summary>
    public sealed record SimCollision(Guid Victim, Guid Perpetrator, uint Time, float Magnitude, byte CollisionType)
    {
        public override string ToString()
        {
            return nameof(SimCollision);
        }
    }

    public static partial class SimMessages
    {
        /// <summary>HealthMessage (Low 138): one F32 health percentage for the agent.</summary>
        internal static bool TryReadHealthMessage(ReadOnlySpan<byte> body, out float health)
        {
            health = 0;
            var reader = new FieldReader(body);
            if (reader.TryFloat32(out var value) == false || reader.AtEnd == false)
            {
                return false;
            }

            health = value;
            return true;
        }

        /// <summary>
        /// MeanCollisionAlert (Low 136): a variable block of collisions. The viewer reads the same five fields per row and
        /// ignores rows whose type it does not know.
        /// </summary>
        internal static bool TryReadMeanCollisionAlert(ReadOnlySpan<byte> body, out IReadOnlyList<SimCollision> collisions)
        {
            collisions = Array.Empty<SimCollision>();
            var reader = new FieldReader(body);
            if (reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var rows = new SimCollision[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryGuid(out var victim) == false
                    || reader.TryGuid(out var perpetrator) == false
                    || reader.TryUInt32(out var time) == false
                    || reader.TryFloat32(out var magnitude) == false
                    || reader.TryUInt8(out var collisionType) == false)
                {
                    return false;
                }

                rows[index] = new SimCollision(victim, perpetrator, time, magnitude, collisionType);
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            collisions = Array.AsReadOnly(rows);
            return true;
        }

        /// <summary>ViewerFrozenMessage (Low 137): one BOOL that toggles the frozen state.</summary>
        internal static bool TryReadViewerFrozenMessage(ReadOnlySpan<byte> body, out bool frozen)
        {
            frozen = false;
            var reader = new FieldReader(body);
            if (reader.TryBool(out var value) == false || reader.AtEnd == false)
            {
                return false;
            }

            frozen = value;
            return true;
        }
    }
}
