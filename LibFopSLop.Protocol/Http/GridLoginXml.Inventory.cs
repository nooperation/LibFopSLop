using System.Globalization;
using System.Xml.Linq;

namespace LibFopSLop.Protocol.Http
{
    internal static partial class GridLoginXml
    {
        private static readonly string[] s_loginOptions =
        [
            "login-flags",
            "inventory-root",
            "inventory-skeleton",
            "inventory-lib-root",
            "inventory-skel-lib",
            "inventory-lib-owner",
            "initial-outfit",
            "gestures",
            "display_names",
            "event_categories",
            "event_notifications",
            "classified_categories",
            "adult_compliant",
            "buddy-list",
            "newuser-config",
            "ui-config",
            "advanced-mode",
            "max-agent-groups",
            "map-server-url",
            "voice-config",
            "tutorial_setting",
            "global-textures",
        ];

        /// <summary>Reads the active gesture rows; the viewer ignores null item or asset ids (llstartup.cpp:2368-2379).</summary>
        private static IReadOnlyList<LoginGesture>? ReadGestures(Dictionary<string, XElement> fields)
        {
            if (fields.TryGetValue("gestures", out var gestures) == false)
            {
                return null;
            }

            var rows = new List<LoginGesture>();
            foreach (var entry in ReadArray(gestures))
            {
                var row = ReadStruct(entry);
                if (Guid.TryParseExact(RequireScalar(row, "item_id", "string"), "D", out var itemId) == false
                    || Guid.TryParseExact(RequireScalar(row, "asset_id", "string"), "D", out var assetId) == false)
                {
                    throw InvalidResponse();
                }

                if (itemId != Guid.Empty && assetId != Guid.Empty)
                {
                    rows.Add(new LoginGesture(itemId, assetId));
                }
            }

            return rows.AsReadOnly();
        }

        /// <summary>Reads the login buddy-list rows that seed LLAvatarTracker (llstartup.cpp:2122-2152).</summary>
        private static IReadOnlyList<LoginBuddy>? ReadBuddyList(Dictionary<string, XElement> fields)
        {
            if (fields.TryGetValue("buddy-list", out var value) == false)
            {
                return null;
            }

            var rows = new List<LoginBuddy>();
            foreach (var entry in ReadArray(value))
            {
                var row = ReadStruct(entry);
                if (Guid.TryParseExact(OptionalScalar(row, "buddy_id"), "D", out var agentId) == false || agentId == Guid.Empty)
                {
                    continue;
                }

                _ = uint.TryParse(OptionalScalar(row, "buddy_rights_has"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rightsHas);
                _ = uint.TryParse(OptionalScalar(row, "buddy_rights_given"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rightsGiven);
                rows.Add(new LoginBuddy(agentId, rightsHas, rightsGiven));
            }

            return rows.AsReadOnly();
        }

        private static IReadOnlyList<LoginEventCategory>? ReadEventCategories(Dictionary<string, XElement> fields)
        {
            if (fields.TryGetValue("event_categories", out var value) == false)
            {
                return null;
            }

            var rows = new List<LoginEventCategory>();
            foreach (var entry in ReadArray(value))
            {
                var row = ReadStruct(entry);
                var name = OptionalScalar(row, "category_name");
                if (int.TryParse(OptionalScalar(row, "category_id"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
                    && string.IsNullOrEmpty(name) == false)
                {
                    rows.Add(new LoginEventCategory(id, name));
                }
            }

            return rows.AsReadOnly();
        }

        private static IReadOnlyList<LoginClassifiedCategory>? ReadClassifiedCategories(Dictionary<string, XElement> fields)
        {
            if (fields.TryGetValue("classified_categories", out var value) == false)
            {
                return null;
            }

            var rows = new List<LoginClassifiedCategory>();
            foreach (var entry in ReadArray(value))
            {
                var row = ReadStruct(entry);
                var name = OptionalScalar(row, "category_name");
                if (int.TryParse(OptionalScalar(row, "category_id"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
                    && string.IsNullOrEmpty(name) == false)
                {
                    rows.Add(new LoginClassifiedCategory(id, name));
                }
            }

            return rows.AsReadOnly();
        }

        private static IReadOnlyList<LoginEventNotification>? ReadEventNotifications(Dictionary<string, XElement> fields)
        {
            if (fields.TryGetValue("event_notifications", out var value) == false)
            {
                return null;
            }

            var rows = new List<LoginEventNotification>();
            foreach (var entry in ReadArray(value))
            {
                var row = ReadStruct(entry);
                _ = uint.TryParse(OptionalScalar(row, "event_id"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var eventId);
                _ = uint.TryParse(OptionalScalar(row, "event_date_ut"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var eventDateUt);
                rows.Add(new LoginEventNotification(eventId, OptionalScalar(row, "event_name") ?? string.Empty, OptionalScalar(row, "event_date") ?? string.Empty, eventDateUt));
            }

            return rows.AsReadOnly();
        }

        private static string? OptionalScalar(Dictionary<string, XElement> row, string key)
        {
            return row.TryGetValue(key, out var value) ? value.Elements().FirstOrDefault()?.Value : null;
        }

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

        /// <summary>
        /// Reads inventory-lib-owner[0].agent_id (llstartup.cpp:2010-2022). The option is optional and the viewer
        /// tolerates its absence, so an absent value yields <see cref="Guid.Empty"/>.
        /// </summary>
        private static Guid ReadLibraryOwner(Dictionary<string, XElement> fields)
        {
            if (fields.TryGetValue("inventory-lib-owner", out var owner) == false)
            {
                return Guid.Empty;
            }

            foreach (var entry in ReadArray(owner))
            {
                return ReadGuid(ReadStruct(entry), "agent_id");
            }

            return Guid.Empty;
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
