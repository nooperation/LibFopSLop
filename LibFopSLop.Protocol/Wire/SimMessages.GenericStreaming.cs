namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        /// <summary>Methods in the GenericStreamingMessage MethodData block.</summary>
        internal const ushort GenericStreamingGltfMaterialOverride = 0x4175;

        private const int GenericStreamingMaximumPayload = 7 * 1024;

        /// <summary>Reads the streaming method and its length-prefixed payload bytes.</summary>
        internal static bool TryReadGenericStreamingMessage(ReadOnlySpan<byte> body, out ushort method, out ReadOnlySpan<byte> data)
        {
            method = 0;
            data = default;
            var reader = new FieldReader(body);
            if (reader.TryUInt16(out var readMethod) == false || reader.TryUInt16(out var length) == false)
            {
                return false;
            }

            if (length > GenericStreamingMaximumPayload || body.Length < 4 + length)
            {
                return false;
            }

            var payload = body.Slice(4, length);
            // The template writes Data as a Variable 2 string, so a null terminator is part of the length.
            if (payload.Length > 0 && payload[^1] == 0)
            {
                payload = payload[..^1];
            }

            method = readMethod;
            data = payload;
            return true;
        }
    }
}
