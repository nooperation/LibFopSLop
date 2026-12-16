namespace LibFopSLop.Client
{
    /// <summary>
    /// Diagnostic trace switches, read once per process. The hot packet paths used to call
    /// <see cref="Environment.GetEnvironmentVariable(string)"/> per payload, which on Windows is a
    /// P/Invoke plus a string allocation for every datagram. Set the variables before the process starts.
    /// </summary>
    internal static class ClientTraceSwitches
    {
        /// <summary>LIBFOPSLOP_TRACE_PACKETS=1: per-packet routing traces.</summary>
        public static readonly bool Packets = IsSet("LIBFOPSLOP_TRACE_PACKETS");

        /// <summary>LIBFOPSLOP_TRACE_EQ=1: event-queue traces.</summary>
        public static readonly bool EventQueue = IsSet("LIBFOPSLOP_TRACE_EQ");

        /// <summary>LIBFOPSLOP_TRACE_GENERIC=1: GenericMessage traces.</summary>
        public static readonly bool Generic = IsSet("LIBFOPSLOP_TRACE_GENERIC");

        /// <summary>LIBFOPSLOP_TRACE_AVATAR_NV=1: avatar NameValue traces on full updates.</summary>
        public static readonly bool AvatarNameValues = IsSet("LIBFOPSLOP_TRACE_AVATAR_NV");

        private static bool IsSet(string name) => Environment.GetEnvironmentVariable(name) == "1";
    }
}
