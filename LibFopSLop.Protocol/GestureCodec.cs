using System.Globalization;
using System.Text;

namespace LibFopSLop.Protocol
{
    public enum GestureStepKind
    {
        Animation = 0,
        Sound = 1,
        Chat = 2,
        Wait = 3,
    }

    /// <summary>One step of a gesture asset. Flags follow llmultigesture.h (ANIM_FLAG_STOP 0x01, WAIT_FLAG_* 0x01/0x02/0x04).</summary>
    public abstract record GestureStep(GestureStepKind Kind, uint Flags)
    {
        public override string ToString()
        {
            return Kind.ToString();
        }
    }

    public sealed record GestureAnimationStep(string AnimationName, Guid AnimationAssetId, uint Flags = 0)
        : GestureStep(GestureStepKind.Animation, Flags);

    public sealed record GestureSoundStep(string SoundName, Guid SoundAssetId, uint Flags = 0)
        : GestureStep(GestureStepKind.Sound, Flags);

    public sealed record GestureChatStep(string ChatText, uint Flags = 0)
        : GestureStep(GestureStepKind.Chat, Flags);

    public sealed record GestureWaitStep(float WaitSeconds, uint Flags = 0)
        : GestureStep(GestureStepKind.Wait, Flags);

    /// <summary>
    /// One gesture asset as the viewer stores it: an LLMultiGesture serialized with LLDataPackerAsciiBuffer
    /// (llmultigesture.cpp:110-212, lldatapacker.cpp:746-1175). Values are newline-separated: version, key, mask,
    /// trigger, replace text, step count, then per step the type and its fields.
    /// </summary>
    public sealed record GestureFile(byte Key, uint Mask, string Trigger, string ReplaceText, IReadOnlyList<GestureStep> Steps)
    {
        public const int Version = 2;

        public override string ToString()
        {
            return nameof(GestureFile);
        }
    }

    public static class GestureCodec
    {
        public const int MaximumAssetBytes = 65536;
        /// <summary>The viewer refuses to save a gesture whose serialized size exceeds 1000 bytes (llpreviewgesture.cpp:1069-1077).</summary>
        public const int MaximumSavedBytes = 1000;
        public const int MaximumStringBytes = 255;

        public static byte[] Encode(GestureFile gesture)
        {
            ArgumentNullException.ThrowIfNull(gesture);
            var builder = new StringBuilder();
            AppendInt(builder, GestureFile.Version);
            AppendInt(builder, gesture.Key);
            AppendUInt(builder, gesture.Mask);
            AppendString(builder, gesture.Trigger);
            AppendString(builder, gesture.ReplaceText);
            AppendInt(builder, gesture.Steps.Count);
            foreach (var step in gesture.Steps)
            {
                AppendInt(builder, (int)step.Kind);
                switch (step)
                {
                    case GestureAnimationStep animation:
                        AppendString(builder, animation.AnimationName);
                        AppendString(builder, animation.AnimationAssetId.ToString("D"));
                        AppendUInt(builder, animation.Flags);
                        break;
                    case GestureSoundStep sound:
                        AppendString(builder, sound.SoundName);
                        AppendString(builder, sound.SoundAssetId.ToString("D"));
                        AppendUInt(builder, sound.Flags);
                        break;
                    case GestureChatStep chat:
                        AppendString(builder, chat.ChatText);
                        AppendUInt(builder, chat.Flags);
                        break;
                    case GestureWaitStep wait:
                        AppendReal(builder, wait.WaitSeconds);
                        AppendUInt(builder, wait.Flags);
                        break;
                    default:
                        throw new ArgumentException("Unknown gesture step.", nameof(gesture));
                }
            }

            // Stored assets end with a single NUL after the last newline.
            builder.Append('\0');
            var bytes = Encoding.UTF8.GetBytes(builder.ToString());
            if (bytes.Length > MaximumSavedBytes)
            {
                throw new ArgumentException("Gesture asset exceeds the viewer's save limit.", nameof(gesture));
            }

            return bytes;
        }

        public static GestureFile Decode(ReadOnlySpan<byte> asset)
        {
            var text = Encoding.UTF8.GetString(asset);
            var trimmed = text.TrimEnd('\0');
            if (trimmed.StartsWith("<?", StringComparison.Ordinal))
            {
                throw new FormatException("GestureAssetNotAsciiPacker");
            }

            var lines = trimmed.Split('\n');
            var index = 0;
            var version = ReadInt(lines, ref index);
            if (version != GestureFile.Version)
            {
                throw new FormatException("GestureAssetVersionUnsupported");
            }

            var key = (byte)ReadInt(lines, ref index);
            var mask = (uint)ReadUInt(lines, ref index);
            var trigger = ReadString(lines, ref index);
            var replace = ReadString(lines, ref index);
            var count = ReadInt(lines, ref index);
            if (count is < 0 or > 1024)
            {
                throw new FormatException("GestureAssetStepCountInvalid");
            }

            var steps = new List<GestureStep>(count);
            for (var step = 0; step < count; step++)
            {
                var kind = (GestureStepKind)ReadInt(lines, ref index);
                switch (kind)
                {
                    case GestureStepKind.Animation:
                        // Old viewers left a carriage return at the end of the name (llmultigesture.cpp:270-276)
                        steps.Add(new GestureAnimationStep(ReadString(lines, ref index).TrimEnd('\r'), ReadUuid(lines, ref index), (uint)ReadUInt(lines, ref index)));
                        break;
                    case GestureStepKind.Sound:
                        steps.Add(new GestureSoundStep(ReadString(lines, ref index), ReadUuid(lines, ref index), (uint)ReadUInt(lines, ref index)));
                        break;
                    case GestureStepKind.Chat:
                        steps.Add(new GestureChatStep(ReadString(lines, ref index), (uint)ReadUInt(lines, ref index)));
                        break;
                    case GestureStepKind.Wait:
                        steps.Add(new GestureWaitStep(ReadReal(lines, ref index), (uint)ReadUInt(lines, ref index)));
                        break;
                    default:
                        throw new FormatException("GestureAssetStepTypeInvalid");
                }
            }

            return new GestureFile(key, mask, trigger, replace, steps.AsReadOnly());
        }

        private static void AppendInt(StringBuilder builder, int value)
        {
            builder.Append(value.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }

        private static void AppendUInt(StringBuilder builder, uint value)
        {
            builder.Append(value.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }

        private static void AppendReal(StringBuilder builder, float value)
        {
            // The viewer writes F32 with "%f", which is six decimals and invariant culture.
            builder.Append(value.ToString("F6", CultureInfo.InvariantCulture)).Append('\n');
        }

        private static void AppendString(StringBuilder builder, string value)
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Contains('\n') || value.Contains('\0') || Encoding.UTF8.GetByteCount(value) > MaximumStringBytes)
            {
                throw new ArgumentException("Gesture text must be one line and within the field limit.", nameof(value));
            }

            builder.Append(value).Append('\n');
        }

        private static string ReadString(string[] lines, ref int index)
        {
            if (index >= lines.Length)
            {
                throw new FormatException("GestureAssetTruncated");
            }

            var value = lines[index++];
            if (Encoding.UTF8.GetByteCount(value) > MaximumStringBytes)
            {
                throw new FormatException("GestureAssetStringTooLong");
            }

            return value;
        }

        private static Guid ReadUuid(string[] lines, ref int index)
        {
            var text = ReadString(lines, ref index);
            return Guid.TryParseExact(text, "D", out var value) ? value : throw new FormatException("GestureAssetUuidInvalid");
        }

        private static int ReadInt(string[] lines, ref int index)
        {
            var text = ReadString(lines, ref index);
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? value
                : throw new FormatException("GestureAssetIntegerInvalid");
        }

        private static uint ReadUInt(string[] lines, ref int index)
        {
            var text = ReadString(lines, ref index);
            return uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? value
                : throw new FormatException("GestureAssetIntegerInvalid");
        }

        private static float ReadReal(string[] lines, ref int index)
        {
            var text = ReadString(lines, ref index);
            return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                ? value
                : throw new FormatException("GestureAssetRealInvalid");
        }
    }
}
