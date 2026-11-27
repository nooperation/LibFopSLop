using System.Numerics;

namespace LibFopSLop.Protocol.Wire
{
    /// <summary>A script-triggered sound at a region-local position (SoundTrigger, High 29).</summary>
    public sealed record SimSoundTrigger(Guid SoundId, Guid OwnerId, Guid ObjectId, Guid ParentId, ulong RegionHandle, Vector3 Position, float Gain);

    /// <summary>A looped sound attached to an object (AttachedSound, Medium 13).</summary>
    public sealed record SimAttachedSound(Guid SoundId, Guid ObjectId, Guid OwnerId, float Gain, byte Flags);

    public sealed record SimAttachedSoundGainChange(Guid ObjectId, float Gain);

    public sealed record SimPreloadSound(Guid SoundId, Guid ObjectId, Guid OwnerId);

    public static partial class SimMessages
    {
        internal static bool TryReadSoundTrigger(ReadOnlySpan<byte> body, out SimSoundTrigger trigger)
        {
            trigger = default;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var soundId) == false
                || reader.TryGuid(out var ownerId) == false
                || reader.TryGuid(out var objectId) == false
                || reader.TryGuid(out var parentId) == false
                || reader.TryUInt64(out var regionHandle) == false
                || reader.TryVector(out var position) == false
                || reader.TryFloat32(out var gain) == false
                || reader.Remaining != 0)
            {
                return false;
            }

            trigger = new SimSoundTrigger(soundId, ownerId, objectId, parentId, regionHandle, position, gain);
            return true;
        }

        internal static bool TryReadAttachedSound(ReadOnlySpan<byte> body, out SimAttachedSound attached)
        {
            attached = default;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var soundId) == false
                || reader.TryGuid(out var objectId) == false
                || reader.TryGuid(out var ownerId) == false
                || reader.TryFloat32(out var gain) == false
                || reader.TryUInt8(out var flags) == false
                || reader.Remaining != 0)
            {
                return false;
            }

            attached = new SimAttachedSound(soundId, objectId, ownerId, gain, flags);
            return true;
        }

        internal static bool TryReadAttachedSoundGainChange(ReadOnlySpan<byte> body, out SimAttachedSoundGainChange change)
        {
            change = default;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var objectId) == false || reader.TryFloat32(out var gain) == false || reader.Remaining != 0)
            {
                return false;
            }

            change = new SimAttachedSoundGainChange(objectId, gain);
            return true;
        }

        internal static bool TryReadPreloadSound(ReadOnlySpan<byte> body, int maximumRows, out SimPreloadSound[] rows)
        {
            rows = [];
            var reader = new FieldReader(body);
            if (reader.TryBlockCount(out var count) == false || count == 0 || count > maximumRows)
            {
                return false;
            }

            var results = new SimPreloadSound[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryGuid(out var soundId) == false
                    || reader.TryGuid(out var objectId) == false
                    || reader.TryGuid(out var ownerId) == false)
                {
                    return false;
                }

                results[index] = new SimPreloadSound(soundId, objectId, ownerId);
            }

            if (reader.Remaining != 0)
            {
                return false;
            }

            rows = results;
            return true;
        }
    }
}
