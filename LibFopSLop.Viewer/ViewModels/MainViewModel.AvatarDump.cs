using System.Text;
using System.Xml.Linq;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        public sealed record AvatarXmlDump(
            Guid AvatarId,
            string Name,
            string Xml,
            string? Path,
            int ParameterCount,
            int TextureCount);

        /// <summary>
        /// Dumps an avatar's appearance as the official "Dump XML" menu action does
        /// (LLVOAvatar::dumpArchetypeXML, llvoavatar.cpp:10553): a linden_genepool document with the
        /// received visual-parameter bytes and the texture-entry faces. The client has no
        /// LLVisualParam dictionary (names/min/max/wearables), so parameters are emitted by
        /// transmission index and raw u8 value instead of id/name/display.
        /// </summary>
        public AvatarXmlDump? DumpAvatarXml(Guid avatarId, bool writeFile)
        {
            lock (_avatarStateLock)
            {
                return DumpAvatarXmlCore(avatarId, writeFile);
            }
        }

        private AvatarXmlDump? DumpAvatarXmlCore(Guid avatarId, bool writeFile)
        {
            if (avatarId == Guid.Empty)
            {
                return null;
            }

            var scene = RenderScene.Capture();
            var avatar = scene.Objects.FirstOrDefault(candidate =>
                candidate.Id == avatarId && candidate.Shape == WorldPrimitiveShape.Avatar);
            if (avatar is null)
            {
                DiagnosticsHub.Record("avatar-dump", "Avatar XML dump skipped; avatar not in the scene.", new
                {
                    avatarId,
                });
                return null;
            }

            var name = DisplayNameFor(avatarId, avatarId.ToString("D"));
            if (_avatarAppearanceParameters.TryGetValue(avatarId, out var parameters) == false)
            {
                parameters = [];
            }

            var textures = _avatarAppearanceMaterials.TryGetValue(avatarId, out var materials)
                ? materials
                : Array.Empty<WorldSurfaceMaterial>();
            var textureRows = textures
                .Select((material, face) => (Face: face, material.TextureId))
                .Where(row => row.TextureId != Guid.Empty)
                .ToArray();

            var root = new XElement(
                "linden_genepool",
                new XAttribute("version", "1.0"),
                new XElement(
                    "archetype",
                    new XAttribute("name", name),
                    new XAttribute("avatar_id", avatarId.ToString("D")),
                    parameters.Select((value, index) => new XElement(
                        "param",
                        new XAttribute("index", index),
                        new XAttribute("u8", value))),
                    textureRows.Select(row => new XElement(
                        "texture",
                        new XAttribute("te", row.Face),
                        new XAttribute("uuid", row.TextureId.ToString("D"))))));
            var document = new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root);
            var xml = document.ToString();

            string? path = null;
            if (writeFile)
            {
                try
                {
                    var directory = ViewerPaths.LogsDirectory(_settings.PathAccountName);
                    Directory.CreateDirectory(directory);
                    path = System.IO.Path.Combine(
                        directory,
                        $"avatar_{SanitizeFilePart(name)}_{avatarId.ToString("D")[..8]}.xml");
                    File.WriteAllText(path, xml, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    DiagnosticsHub.Record("avatar-dump", "Avatar XML file write failed.", new
                    {
                        avatarId,
                        error = exception.Message,
                    });
                    path = null;
                }
            }

            DiagnosticsHub.Record("avatar-dump", "Avatar XML dumped.", new
            {
                avatarId,
                name,
                parameters = parameters.Length,
                textures = textureRows.Length,
                path,
                written = path is not null,
            });
            return new AvatarXmlDump(avatarId, name, xml, path, parameters.Length, textureRows.Length);
        }

        private static string SanitizeFilePart(string value)
        {
            var invalid = System.IO.Path.GetInvalidFileNameChars();
            var builder = new StringBuilder(value.Length);
            foreach (var character in value)
            {
                builder.Append(invalid.Contains(character) || char.IsWhiteSpace(character) ? '_' : character);
            }

            return builder.Length == 0 ? "avatar" : builder.ToString().ToLowerInvariant();
        }
    }
}
