using System.Text.Json;

namespace LibFopSLop.Protocol.Http
{
    /// <summary>LLMarketplaceData's merchant status for the DirectDelivery /merchant route (llmarketplacefunctions.h:60-66).</summary>
    public enum MarketplaceMerchantState
    {
        Merchant,
        NotMerchant,
        NotMigratedMerchant,
        ConnectionFailure,
    }

    /// <summary>
    /// The result of GET DirectDelivery/merchant. NotMerchant is HTTP 404, NotMigratedMerchant is HTTP 503, and any
    /// other failure is ConnectionFailure with the observed status and any JSON error fields
    /// (llmarketplacefunctions.cpp:770-840).
    /// </summary>
    public sealed record MarketplaceMerchantStatus(MarketplaceMerchantState State, int? HttpStatus = null, string? ErrorCode = null, string? ErrorDescription = null);

    /// <summary>One SLM listing row; rows without a listing folder id are omitted like the viewer does.</summary>
    public sealed record MarketplaceListing(int Id, bool IsListed, string EditUrl, Guid ListingFolderId, Guid? VersionFolderId, int CountOnHand);

    internal static class MarketplaceJson
    {
        internal static byte[] CreateListingBody(string name, Guid listingFolderId, Guid versionFolderId, int countOnHand)
        {
            return JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object?>
            {
                ["listing"] = new Dictionary<string, object?>
                {
                    ["name"] = name,
                    ["inventory_info"] = InventoryInfo(listingFolderId, versionFolderId, countOnHand),
                },
            });
        }

        internal static byte[] UpdateListingBody(int listingId, Guid listingFolderId, Guid versionFolderId, bool isListed, int countOnHand)
        {
            return JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object?>
            {
                ["listing"] = new Dictionary<string, object?>
                {
                    ["id"] = listingId,
                    ["is_listed"] = isListed,
                    ["inventory_info"] = InventoryInfo(listingFolderId, versionFolderId, countOnHand),
                },
            });
        }

        internal static byte[] AssociateInventoryBody(int listingId, Guid listingFolderId, Guid versionFolderId)
        {
            return JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object?>
            {
                ["listing"] = new Dictionary<string, object?>
                {
                    ["id"] = listingId,
                    ["inventory_info"] = InventoryInfo(listingFolderId, versionFolderId, null),
                },
            });
        }

        private static Dictionary<string, object?> InventoryInfo(Guid listingFolderId, Guid versionFolderId, int? countOnHand)
        {
            var info = new Dictionary<string, object?>
            {
                ["listing_folder_id"] = listingFolderId.ToString("D"),
                ["version_folder_id"] = versionFolderId.ToString("D"),
            };
            if (countOnHand is { } count)
            {
                info["count_on_hand"] = count;
            }

            return info;
        }

        internal static IReadOnlyList<MarketplaceListing> ReadListings(ReadOnlyMemory<byte> body, int status)
        {
            if (body.Length == 0)
            {
                return Array.Empty<MarketplaceListing>();
            }

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(body);
            }
            catch (JsonException)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, status);
            }

            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object
                    || document.RootElement.TryGetProperty("listings", out var rows) == false
                    || rows.ValueKind != JsonValueKind.Array)
                {
                    return Array.Empty<MarketplaceListing>();
                }

                var listings = new List<MarketplaceListing>();
                foreach (var row in rows.EnumerateArray())
                {
                    if (row.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var info = row.TryGetProperty("inventory_info", out var value) && value.ValueKind == JsonValueKind.Object
                        ? value
                        : default;
                    var listingFolder = ReadGuid(info, "listing_folder_id");
                    if (listingFolder == Guid.Empty)
                    {
                        // The viewer ignores a listing that has no associated inventory folder.
                        continue;
                    }

                    var version = ReadGuid(info, "version_folder_id");
                    listings.Add(new MarketplaceListing(
                        ReadInt(row, "id"),
                        ReadBool(row, "is_listed"),
                        ReadString(row, "edit_url"),
                        listingFolder,
                        version == Guid.Empty ? null : version,
                        ReadInt(info, "count_on_hand")));
                }

                return listings.AsReadOnly();
            }
        }

        internal static (string? Code, string? Description) ReadError(ReadOnlyMemory<byte> body)
        {
            if (body.Length == 0)
            {
                return (null, null);
            }

            try
            {
                using var document = JsonDocument.Parse(body);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return (null, null);
                }

                return (ReadString(document.RootElement, "error_code"), ReadString(document.RootElement, "error_description"));
            }
            catch (JsonException)
            {
                return (null, null);
            }
        }

        private static string ReadString(JsonElement element, string property)
        {
            return element.ValueKind == JsonValueKind.Object
                && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;
        }

        private static bool ReadBool(JsonElement element, string property)
        {
            return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value)
                && value.ValueKind == JsonValueKind.True;
        }

        private static int ReadInt(JsonElement element, string property)
        {
            if (element.ValueKind != JsonValueKind.Object || element.TryGetProperty(property, out var value) == false)
            {
                return 0;
            }

            if (value.ValueKind == JsonValueKind.Number)
            {
                if (value.TryGetInt32(out var integer))
                {
                    return integer;
                }

                if (value.TryGetDouble(out var real))
                {
                    return (int)real;
                }
            }

            return 0;
        }

        private static Guid ReadGuid(JsonElement element, string property)
        {
            var text = ReadString(element, property);
            return Guid.TryParse(text, out var id) ? id : Guid.Empty;
        }
    }
}
