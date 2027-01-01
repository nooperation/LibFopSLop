using LibFopSLop.Phone;

/// <summary>
/// Called by the runtime at the end of its own start (DOTNET_STARTUP_HOOKS in Environment.txt), which looks for this name without
/// a namespace. Android asks for the class of the app right after it, and that needs Avalonia: any later is too late for it.
/// </summary>
internal static class StartupHook
{
    public static void Initialize() => MappedLibraries.Attach();
}
