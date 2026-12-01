namespace LibFopSLop.Protocol.Http
{
    public sealed partial class GridHttp
    {
        /// <summary>
        /// Copies a library category with an AIS COPY to LibraryAPIv3 (<c>/category/{source}?tid=...</c>, appending
        /// <c>,depth=0</c> for a single folder) and the destination in the <c>Destination</c> header
        /// (llaisapi.cpp:255-299). Returns the new category id from the response map.
        /// </summary>
        public async Task<Guid> CopyLibraryCategoryAsync(RegionCapabilities grants, Guid sourceId, Guid destinationId,
            bool copySubfolders, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(grants);
            ArgumentOutOfRangeException.ThrowIfEqual(sourceId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(destinationId, Guid.Empty);
            token.ThrowIfCancellationRequested();
            var transactionId = Guid.NewGuid();
            var resource = $"category/{sourceId:D}?tid={transactionId:D}" + (copySubfolders ? string.Empty : ",depth=0");
            var response = await SendCapabilityAsync(grants, "LibraryAPIv3", new HttpMethod("COPY"), token,
                resource: resource,
                headers: new Dictionary<string, string> { ["Destination"] = destinationId.ToString("D") }).ConfigureAwait(false);
            var categoryId = response.ReadLlsdXml() is LlsdXml.Map map
                ? map.Entries.GetValueOrDefault("category_id") switch
                {
                    LlsdXml.Scalar<Guid> uuid => uuid.Data,
                    LlsdXml.Scalar<string> text when Guid.TryParse(text.Data, out var parsed) => parsed,
                    _ => Guid.Empty,
                }
                : Guid.Empty;
            if (categoryId == Guid.Empty)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
            }

            return categoryId;
        }
    }
}
