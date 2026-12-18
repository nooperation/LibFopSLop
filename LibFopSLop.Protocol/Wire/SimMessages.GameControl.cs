namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        /// <summary>Canonical axes the server reads from GameControlData (message_template.msg:9314-9321).</summary>
        public const int GameControlCanonicalAxes = 6;

        /// <summary>
        /// GameControlData (High 33, NotTrusted, Zerocoded; message_template.msg:9302-9534), packed like
        /// <c>sendGameControlData</c> (llappviewer.cpp:1369-1426): AgentData(agent, session, Packet, ActionMode), then the
        /// Axes, Buttons, ModeAxes and ModeButtons variable blocks. Trailing zero axes are dropped and a zero button mask
        /// sends no block, since the server zeroes anything not packed. <paramref name="axes"/> beyond six are ignored by
        /// the server and are not sent.
        /// </summary>
        public static byte[] GameControlData(
            Guid agentId,
            Guid sessionId,
            byte packet,
            byte actionMode,
            ReadOnlySpan<short> axes,
            uint buttons,
            ReadOnlySpan<short> modeAxes,
            uint modeButtons)
        {
            var axisCount = TrimmedLength(axes.Length > GameControlCanonicalAxes ? axes[..GameControlCanonicalAxes] : axes);
            var modeAxisCount = TrimmedLength(modeAxes);
            if (modeAxisCount > byte.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(modeAxes), "Too many mode axes.");
            }

            var buttonBlocks = buttons != 0 ? 1 : 0;
            var modeButtonBlocks = modeButtons != 0 ? 1 : 0;
            var body = new byte[
                2 * GuidSize + 2
                + 1 + axisCount * sizeof(short)
                + 1 + buttonBlocks * sizeof(uint)
                + 1 + modeAxisCount * sizeof(short)
                + 1 + modeButtonBlocks * sizeof(uint)];
            var writer = new FieldWriter(body);
            writer.Guid(agentId);
            writer.Guid(sessionId);
            writer.UInt8(packet);
            writer.UInt8(actionMode);
            writer.BlockCount((byte)axisCount);
            for (var i = 0; i < axisCount; i++)
            {
                writer.UInt16(unchecked((ushort)axes[i]));
            }

            writer.BlockCount((byte)buttonBlocks);
            if (buttonBlocks != 0)
            {
                writer.UInt32(buttons);
            }

            writer.BlockCount((byte)modeAxisCount);
            for (var i = 0; i < modeAxisCount; i++)
            {
                writer.UInt16(unchecked((ushort)modeAxes[i]));
            }

            writer.BlockCount((byte)modeButtonBlocks);
            if (modeButtonBlocks != 0)
            {
                writer.UInt32(modeButtons);
            }

            return body;
        }

        private static int TrimmedLength(ReadOnlySpan<short> values)
        {
            var count = values.Length;
            while (count > 0 && values[count - 1] == 0)
            {
                count--;
            }

            return count;
        }
    }
}
