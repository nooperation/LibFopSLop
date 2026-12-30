using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace LibFopSLop.Phone;

/// <summary>
/// Libraries that lie in the package as files of their own (MappedLibrary in the project file) and are read where they lie.
/// From the common store each is copied into memory by Android's loader and once more by the runtime: 180 MB that way.
/// </summary>
internal static class MappedLibraries
{
    private static string? s_directory;

    // Before the first line of the app: it needs them at once
#pragma warning disable CA2255
    [ModuleInitializer]
    internal static void Attach() => AssemblyLoadContext.Default.Resolving += Find;
#pragma warning restore CA2255

    private static Assembly? Find(AssemblyLoadContext context, AssemblyName name)
    {
        s_directory ??= Android.App.Application.Context.ApplicationInfo?.NativeLibraryDir ?? string.Empty;
        // Android unpacks only what is named like a native library
        var path = Path.Combine(s_directory, $"lib{name.Name}.dll.so");
        return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
    }
}
