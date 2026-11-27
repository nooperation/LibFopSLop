namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        /// <summary>
        /// AgentPause: the viewer's main loop is blocked. SerialNum is shared with AgentResume and the simulator ignores
        /// non-increasing values, so the caller must keep one counter for both messages.
        /// </summary>
        internal static byte[] AgentPause(Guid agent, Guid session, uint serialNumber)
        {
            return AgentPauseResumeBody(agent, session, serialNumber);
        }

        /// <summary>AgentResume: the main loop is running again; shares AgentPause's SerialNum counter.</summary>
        internal static byte[] AgentResume(Guid agent, Guid session, uint serialNumber)
        {
            return AgentPauseResumeBody(agent, session, serialNumber);
        }

        /// <summary>AgentFOV carries the vertical field of view in radians plus the circuit code.</summary>
        internal static byte[] AgentFOV(Guid agent, Guid session, uint circuitCode, float verticalAngle)
        {
            var body = AgentCircuitBody(agent, session, circuitCode, sizeof(uint) + sizeof(float));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize + sizeof(uint)));
            writer.UInt32(0);
            writer.Float32(verticalAngle);
            return body;
        }

        /// <summary>AgentHeightWidth reports the world view size; the viewer sends height before width.</summary>
        internal static byte[] AgentHeightWidth(Guid agent, Guid session, uint circuitCode, ushort height, ushort width)
        {
            var body = AgentCircuitBody(agent, session, circuitCode, sizeof(uint) + sizeof(ushort) + sizeof(ushort));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize + sizeof(uint)));
            writer.UInt32(0);
            writer.UInt16(height);
            writer.UInt16(width);
            return body;
        }

        /// <summary>VelocityInterpolateOn and VelocityInterpolateOff share the AgentData-only body.</summary>
        internal static byte[] VelocityInterpolate(Guid agent, Guid session)
        {
            return AgentBody(agent, session, 0);
        }

        private static byte[] AgentPauseResumeBody(Guid agent, Guid session, uint serialNumber)
        {
            var body = AgentBody(agent, session, sizeof(uint));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt32(serialNumber);
            return body;
        }

        private static byte[] AgentCircuitBody(Guid agent, Guid session, uint circuitCode, int extraBytes)
        {
            var body = AgentBody(agent, session, sizeof(uint) + extraBytes);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt32(circuitCode);
            return body;
        }
    }
}
