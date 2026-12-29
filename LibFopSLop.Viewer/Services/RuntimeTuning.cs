namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Reads back the runtime settings the viewer is built with, for diagnostics.
    /// <para>
    /// Dynamic PGO is off in the project file (<c>TieredPGO</c>): with it the runtime compiles every hot method a
    /// second time with instrumentation and a third time with the profile, on its normal-priority tiering thread.
    /// During a cold start on two processors that thread took 13-14 s of CPU in the first minute against 5-6 s
    /// without, and the frames it displaced were 10.5-13.6 s of hitches against 5.9-8.6 s (three interleaved pairs,
    /// lite Bonifacio, 2026-12-22). <c>DOTNET_TieredPGO=1</c> in the environment turns it back on for an A/B.
    /// </para>
    /// </summary>
    internal static class RuntimeTuning
    {
        /// <summary>Whether dynamic PGO is on for this process: the environment wins over the built-in setting.</summary>
        public static bool TieredPgoEnabled => ResolveTieredPgo(
            Environment.GetEnvironmentVariable("DOTNET_TieredPGO"),
            AppContext.GetData("System.Runtime.TieredPGO"));

        internal static bool ResolveTieredPgo(string? environmentValue, object? configuredValue)
        {
            if (string.IsNullOrWhiteSpace(environmentValue) == false)
            {
                // The runtime reads the variable as a hexadecimal number; anything but zero is on.
                return environmentValue.Trim().TrimStart('0').Length != 0;
            }

            return configuredValue switch
            {
                bool value => value,
                string text when bool.TryParse(text, out var parsed) => parsed,
                // The runtime's own default.
                _ => true
            };
        }
    }
}
