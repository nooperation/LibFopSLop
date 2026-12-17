namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Gate for the automation hooks driven by <c>LIBFOPSLOP_VIEWER_TEST_*</c> environment variables
    /// (auto-login, isolated settings file, theme and neighbour overrides). They are always available in
    /// Debug builds. Release builds honour them only when the loopback diagnostics server was explicitly
    /// enabled by environment, so benchmarks can run optimised code; a normally started viewer ignores them.
    /// </summary>
    internal static class ViewerTestHooks
    {
        public static bool Enabled
        {
            get
            {
#if DEBUG
                return true;
#else
                return DiagnosticsHub.IsEnabled == true || DiagnosticsRequestedByEnvironment() == true;
#endif
            }
        }

#if !DEBUG
        // The settings path can be read before DiagnosticsHub.ConfigureFromEnvironment runs.
        private static bool DiagnosticsRequestedByEnvironment()
        {
            return string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LIBFOPSLOP_DIAGNOSTICS_PORT")) == false
                || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LIBFOPSLOP_DIAGNOSTICS")) == false;
        }
#endif
    }
}
