using System.Reflection;
using System.Runtime.Loader;

namespace LibFopSLop.Phone;

/// <summary>
/// Libraries that lie in the package as files of their own (MappedLibrary in the project file) and are read where they lie.
/// From the common store each is copied into memory by Android's loader and once more by the runtime: 180 MB that way.
/// </summary>
internal static class MappedLibraries
{
    private const string Runtime = "/libcoreclr.so";

    private static string? s_directory;

    internal static void Attach() => AssemblyLoadContext.Default.Resolving += Find;

    private static Assembly? Find(AssemblyLoadContext context, AssemblyName name)
    {
        s_directory ??= RuntimeDirectory();
        // Android unpacks only what is named like a native library
        var path = Path.Combine(s_directory, $"lib{name.Name}.dll.so");
        return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
    }

    /// <summary>
    /// Where Android unpacked the package, by the runtime that runs from there. Android itself would tell, but only through the class
    /// of the app, which is what is being looked for.
    /// </summary>
    private static string RuntimeDirectory()
    {
        foreach (var line in File.ReadLines("/proc/self/maps"))
        {
            if (line.EndsWith(Runtime, StringComparison.Ordinal) && line.IndexOf('/') is var start and >= 0)
            {
                return line[start..^Runtime.Length];
            }
        }

        return string.Empty;
    }
}
