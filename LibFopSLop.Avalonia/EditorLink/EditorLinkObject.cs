using System.Text.Json.Nodes;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.EditorLink
{
    /// <summary>One part of a shared object: its name, its rights and what is in it.</summary>
    internal sealed record EditorLinkPart(Guid Id, ObjectProperties? Properties, IReadOnlyList<ObjectInventoryItem> Items);

    /// <summary>An object as the other program shows it (LLPublishedObjectMgr::buildPublishedObjectLLSD); the root comes first.</summary>
    internal static class EditorLinkObject
    {
        private const int Script = 10;
        private const int Notecard = 7;

        public static bool IsShown(ObjectInventoryItem item) => item.Details.Item.AssetType is Script or Notecard;

        public static bool IsScript(ObjectInventoryItem item) => item.Details.Item.AssetType == Script;

        public static bool IsLua(ObjectInventoryItem item) => ((item.Details.Item.Flags ?? 0) & 0xFF) == 1;

        public static JsonObject Describe(IReadOnlyList<EditorLinkPart> parts, string region, bool canSaveBack)
        {
            var root = parts[0];
            var result = new JsonObject
            {
                ["object_id"] = root.Id.ToString("D"),
                ["object_name"] = NameOf(root, "Object"),
                ["object_description"] = root.Properties?.Description ?? string.Empty,
                ["region"] = region,
                ["can_save_back"] = canSaveBack,
                ["inventory"] = Inventory(root),
            };
            if (root.Properties is { } properties)
            {
                result["owner_id"] = properties.OwnerId.ToString("D");
                result["permissions"] = Rights(properties.OwnerMask, properties.NextOwnerMask);
            }

            var links = new JsonArray();
            for (var index = 1; index < parts.Count; index++)
            {
                var part = parts[index];
                var link = new JsonObject
                {
                    ["link_id"] = part.Id.ToString("D"),
                    ["link_number"] = index + 1,
                    ["link_name"] = NameOf(part, $"Link #{index + 1}"),
                    ["link_description"] = part.Properties?.Description ?? string.Empty,
                    ["inventory"] = Inventory(part),
                };
                if (part.Properties is { } own)
                {
                    link["permissions"] = Rights(own.OwnerMask, own.NextOwnerMask);
                }

                links.Add(link);
            }

            result["linked_objects"] = links;
            return result;
        }

        public static JsonObject DescribeItem(ObjectInventoryItem item)
        {
            var details = item.Details;
            var result = new JsonObject
            {
                ["item_id"] = details.Item.Id.ToString("D"),
                ["name"] = details.Item.Name,
                ["description"] = details.Item.Description,
                ["type"] = IsScript(item) ? "script" : "notecard",
                ["permissions"] = Rights(details.OwnerMask ?? 0, details.NextOwnerMask ?? 0),
            };
            if (details.CreatorId is { } creator)
            {
                result["creator_id"] = creator.ToString("D");
            }

            if (IsScript(item))
            {
                result["subtype"] = IsLua(item) ? 1 : 0;
                if (string.IsNullOrEmpty(item.Runtime) == false)
                {
                    result["vm"] = item.Runtime;
                }

                if (item.Running is { } running)
                {
                    result["running"] = running;
                }

                if (item.Faulted is { } faulted)
                {
                    result["faulted"] = faulted;
                }
            }

            return result;
        }

        private static JsonArray Inventory(EditorLinkPart part) => new([.. part.Items.Where(IsShown).Select(DescribeItem)]);

        private static string NameOf(EditorLinkPart part, string otherwise) => part.Properties is { Name.Length: > 0 } known ? known.Name : otherwise;

        private static JsonObject Rights(uint owner, uint nextOwner) => new() { ["owner"] = owner, ["next_owner"] = nextOwner };
    }
}
