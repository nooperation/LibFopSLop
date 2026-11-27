using System.Text;

namespace LibFopSLop.Protocol.Http
{
    public sealed record ResidentSearchResult(IReadOnlyList<AvatarDisplayName> Matches)
    {
        public bool MayHaveMore => Matches.Count == GridHttp.ResidentSearchPageSize;
    }

    public sealed partial class GridHttp
    {
        public const int ResidentSearchPageSize = 100;
        public const int MaximumResidentSearchQueryBytes = 255;

        public async Task<ResidentSearchResult> SearchResidentsAsync(RegionCapabilities grants, string query, CancellationToken token)
        {
            ValidateResidentSearchQuery(query);
            var escaped = Uri.EscapeDataString(query.Trim().Replace('.', ' '));
            var endpoint = grants.Find("AvatarPickerSearch") ?? throw new GridException(GridErrorCode.CapabilityNotGranted);
            var uri = new UriBuilder(endpoint)
            {
                Path = endpoint.AbsolutePath.TrimEnd('/') + "/",
                Query = $"page_size={ResidentSearchPageSize}&names={escaped}",
            };
            if (endpoint.Query.Length > 0)
            {
                uri.Query = endpoint.Query.TrimStart('?') + "&" + uri.Query.TrimStart('?');
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, uri.Uri);
            var (document, status) = await SendXmlAsync(request, LlsdXml.MediaType, GridErrorCode.InvalidCapabilityResponse, token).ConfigureAwait(false);
            var map = ReadCapability(document!, status) as LlsdXml.Map ?? throw InvalidCapability(status);
            if (Field(map, "failure_reason") is { } failure)
            {
                if (failure is not LlsdXml.Scalar<string>)
                {
                    throw InvalidCapability(status);
                }

                throw new GridException(GridErrorCode.ResidentSearchRejected, httpStatus: status);
            }
            if (Field(map, "agents") is not LlsdXml.Array agents || agents.Items.Count > ResidentSearchPageSize)
            {
                throw InvalidCapability(status);
            }

            var matches = new List<AvatarDisplayName>();
            var ids = new HashSet<Guid>();
            foreach (var entry in agents.Items)
            {
                if (entry is not LlsdXml.Map row
                    || AgentId(row, "id") is not { } id
                    || ids.Add(id) == false
                    || ReadName(row, id) is not { } name)
                {
                    throw InvalidCapability(status);
                }

                matches.Add(name);
            }

            return new ResidentSearchResult(matches.AsReadOnly());
        }

        internal static void ValidateResidentSearchQuery(string query)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(query);
            if (query.Any(char.IsControl) == true)
            {
                throw new ArgumentException("Resident search queries cannot contain control characters.", nameof(query));
            }

            try
            {
                var bytes = new UTF8Encoding(false, true).GetByteCount(query);
                ArgumentOutOfRangeException.ThrowIfGreaterThan(bytes, MaximumResidentSearchQueryBytes, nameof(query));
            }
            catch (EncoderFallbackException error)
            {
                throw new ArgumentException("Use valid Unicode for resident search.", nameof(query), error);
            }
        }
    }
}
