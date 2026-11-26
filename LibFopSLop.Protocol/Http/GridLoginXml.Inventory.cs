using System.Globalization;
using System.Xml.Linq;

namespace LibFopSLop.Protocol.Http
{
    internal static partial class GridLoginXml
    {
        private static readonly string[] s_loginOptions = ["login-flags", "inventory-root", "inventory-skeleton", "inventory-lib-root", "inventory-skel-lib"];

        private static LoginInventory? ReadInventory(Dictionary<string, XElement> fields, string rootKey, string skeletonKey)
        {
            if (fields.TryGetValue(rootKey, out var root) == false)
            {
                return null;
            }

            var roots = ReadArray(root).Take(2).ToArray();
            if (roots.Length != 1)
            {
                throw InvalidResponse();
            }

            var rootId = ReadGuid(ReadStruct(roots[0]), "folder_id");
            var folders = new Dictionary<Guid, LoginInventoryFolder>();
            if (fields.TryGetValue(skeletonKey, out var skeleton))
            {
                foreach (var entry in ReadArray(skeleton))
                {
                    var row = ReadStruct(entry);
                    var id = ReadGuid(row, "folder_id");
                    var name = RequireScalar(row, "name", "string");
                    if (Guid.TryParseExact(RequireScalar(row, "parent_id", "string"), "D", out var parent) == false
                        || int.TryParse(RequireScalar(row, "type_default", "int", "i4", "string"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var type) == false
                        || int.TryParse(RequireScalar(row, "version", "int", "i4", "string"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var version) == false
                        || folders.TryAdd(id, new LoginInventoryFolder(id, parent, name, type, version)) == false)
                    {
                        throw InvalidResponse();
                    }
                }
            }

            return new LoginInventory(rootId, Array.AsReadOnly(folders.Values.ToArray()));
        }

        private static IEnumerable<XElement> ReadArray(XElement value)
        {
            var data = RequireOnlyChild(RequireOnlyChild(value, "array"), "data");
            if (HasOnlyChildElements(data) == false || data.Elements().Any(element => element.Name != "value"))
            {
                throw InvalidResponse();
            }

            return data.Elements();
        }
    }
}
