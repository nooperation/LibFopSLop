using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    /// <summary>One abuse-report category from the AbuseCategories capability.</summary>
    public sealed record AbuseCategory(string Category, string Description);

    /// <summary>One land/product row from the ProductInfoRequest capability (sku, name and description).</summary>
    public sealed record CapabilityProductInfo(string Sku, string Name, string Description);

    /// <summary>The ServerReleaseNotes capability answer: the HTTP status (3xx is expected) and any body served.</summary>
    public sealed record ServerReleaseNotes(int Status, string Body)
    {
        /// <summary>The redirect target the viewer opens when ServerReleaseNotes answers with a Location header.</summary>
        public Uri? Location { get; init; }
    }
    /// <summary>The account's directory settings from the UserInfo capability.</summary>
    public sealed record AccountUserInfo(bool ImViaEmail, string DirectoryVisibility, string Email);

    internal sealed partial class ClientSession
    {
        /// <summary>Reads the abuse-report categories the simulator offers (AbuseCategories capability).</summary>
        public async Task<IReadOnlyList<AbuseCategory>> GetAbuseCategoriesAsync(string? language, CancellationToken token)
        {
            var resource = string.IsNullOrWhiteSpace(language) ? null : "?lc=" + Uri.EscapeDataString(language.Trim());
            var reply = await SendCapabilityAsync("AbuseCategories", HttpMethod.Get, token, null, null, resource).ConfigureAwait(false);
            var root = reply.ReadLlsdXml();
            if (root is not LlsdXml.Map map || map.Entries.GetValueOrDefault("categories") is not LlsdXml.Array categories)
            {
                throw new RegionException("AbuseCategoriesUnavailable");
            }

            var rows = new List<AbuseCategory>(categories.Items.Count);
            foreach (var item in categories.Items)
            {
                if (item is not LlsdXml.Map entry)
                {
                    continue;
                }

                rows.Add(new AbuseCategory(ReadScalarString(entry, "category"), ReadScalarString(entry, "description_localized")));
            }

            return rows;
        }

        /// <summary>Reads the product/land sku descriptions (ProductInfoRequest capability).</summary>
        public async Task<IReadOnlyList<CapabilityProductInfo>> GetProductInfoAsync(CancellationToken token)
        {
            var reply = await SendCapabilityAsync("ProductInfoRequest", HttpMethod.Get, token, null, null, null).ConfigureAwait(false);
            if (reply.ReadLlsdXml() is not LlsdXml.Array rows)
            {
                throw new RegionException("ProductInfoUnavailable");
            }

            var products = new List<CapabilityProductInfo>(rows.Items.Count);
            foreach (var item in rows.Items)
            {
                if (item is not LlsdXml.Map entry)
                {
                    continue;
                }

                products.Add(new CapabilityProductInfo(ReadScalarString(entry, "sku"), ReadScalarString(entry, "name"),
                    ReadScalarString(entry, "description")));
            }

            return products;
        }

        /// <summary>
        /// Fetches the simulator release-notes page through the ServerReleaseNotes capability. The viewer requests it without
        /// following redirects because the capability redirects to a page behind an untrusted certificate, so the status is
        /// part of the result: a 3xx answer is the expected shape and carries no body.
        /// </summary>
        public async Task<ServerReleaseNotes> GetServerReleaseNotesAsync(CancellationToken token)
        {
            var reply = await SendCapabilityAsync("ServerReleaseNotes", HttpMethod.Get, token, null, null, null, allowRedirect: true)
                .ConfigureAwait(false);
            return new ServerReleaseNotes(reply.Status, reply.ReadText()) { Location = reply.Location };
        }

        /// <summary>Reads the account directory settings through the UserInfo capability.</summary>
        public async Task<AccountUserInfo> GetUserInfoAsync(CancellationToken token)
        {
            var reply = await SendCapabilityAsync("UserInfo", HttpMethod.Get, token, null, null, null).ConfigureAwait(false);
            if (reply.ReadLlsdXml() is not LlsdXml.Map map)
            {
                throw new RegionException("UserInfoUnavailable");
            }
            if (map.Entries.GetValueOrDefault("success") is LlsdXml.Scalar<bool> { Data: false }
                || map.Entries.GetValueOrDefault("success") is LlsdXml.Scalar<string> { Data: "false" })
            {
                throw new RegionException("UserInfoRejected");
            }

            return new AccountUserInfo(
                map.Entries.GetValueOrDefault("im_via_email") is LlsdXml.Scalar<bool> im && im.Data,
                ReadScalarString(map, "directory_visibility"),
                ReadScalarString(map, "email"));
        }

        /// <summary>Changes the account's directory visibility through the UserInfo capability and returns the grid's answer.</summary>
        public async Task<bool> SetDirectoryVisibilityAsync(string visibility, CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(visibility);
            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["dir_visibility"] = new LlsdXml.Scalar<string>(visibility.Trim()),
            })));
            var reply = await SendCapabilityAsync("UserInfo", HttpMethod.Post, token, body, LlsdXml.MediaType, null).ConfigureAwait(false);
            if (reply.ReadLlsdXml() is not LlsdXml.Map map)
            {
                return false;
            }

            return map.Entries.GetValueOrDefault("success") switch
            {
                LlsdXml.Scalar<bool> typed => typed.Data,
                LlsdXml.Scalar<string> text => string.Equals(text.Data, "true", StringComparison.OrdinalIgnoreCase),
                _ => false,
            };
        }

        private static string ReadScalarString(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) is LlsdXml.Scalar<string> scalar ? scalar.Data : string.Empty;
        }
    }
}