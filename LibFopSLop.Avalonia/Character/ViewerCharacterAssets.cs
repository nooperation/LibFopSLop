using System.Reflection;

namespace LibFopSLop.Avalonia.Character
{
    /// <summary>
    /// Locates the viewer character files embedded in this assembly. The files are only opened when an avatar is
    /// first rendered, so a client that never enables the World tab does not pay for parsing them.
    /// </summary>
    internal static class ViewerCharacterAssets
    {
        private const string ResourcePrefix = "LibFopSLop.Avalonia.Character.Assets.";
        private static readonly Assembly s_assembly = typeof(ViewerCharacterAssets).Assembly;
        private static readonly Lazy<string[]> s_resourceNames = new(() => s_assembly.GetManifestResourceNames());

        public static bool Exists(string fileName)
        {
            return TryResolveResourceName(fileName, out _);
        }

        public static Stream Open(string fileName)
        {
            if (TryResolveResourceName(fileName, out var resourceName) == false)
            {
                throw new FileNotFoundException($"The embedded viewer character asset '{fileName}' was not found.", fileName);
            }

            return s_assembly.GetManifestResourceStream(resourceName)
                ?? throw new FileNotFoundException($"The embedded viewer character asset '{fileName}' could not be opened.", fileName);
        }

        public static byte[] ReadAllBytes(string fileName)
        {
            using var stream = Open(fileName);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }

        private static bool TryResolveResourceName(string fileName, out string resourceName)
        {
            var expected = ResourcePrefix + fileName;
            var names = s_resourceNames.Value;
            foreach (var candidate in names)
            {
                if (string.Equals(candidate, expected, StringComparison.Ordinal) == true)
                {
                    resourceName = candidate;
                    return true;
                }
            }

            // Resource naming can drop dots and folder separators in custom build layouts. Match the file name
            // suffix instead of relying on one exact logical name.
            var suffix = "." + fileName;
            foreach (var candidate in names)
            {
                if (candidate.EndsWith(suffix, StringComparison.Ordinal) == true)
                {
                    resourceName = candidate;
                    return true;
                }
            }

            resourceName = string.Empty;
            return false;
        }
    }
}
