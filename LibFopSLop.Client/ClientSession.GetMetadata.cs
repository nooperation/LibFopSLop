using System.Text;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        /// <summary>
        /// LLLSLExperienceCache::fetchAssociatedExperienceCoro (llexperiencecache.cpp:571-620): POSTs
        /// {object-id, item-id, fields:["experience"]} to the GetMetadata capability and reads the associated
        /// experience id. The viewer treats a response without "experience" as "this script has no experience".
        /// </summary>
        internal async Task<Guid?> GetScriptExperienceAsync(Guid objectId, Guid itemId, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            var body = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["object-id"] = new LlsdXml.Scalar<Guid>(objectId),
                ["item-id"] = new LlsdXml.Scalar<Guid>(itemId),
                ["fields"] = new LlsdXml.Array([new LlsdXml.Scalar<string>("experience")]),
            });
            var bytes = Encoding.UTF8.GetBytes(LlsdXml.Write(body));
            // Asked of the region the object is in, which may be a neighbour (llpreviewscript.cpp:2329-2335)
            var reply = await SendObjectCapabilityAsync(objectId, "GetMetadata", HttpMethod.Post, token, bytes, LlsdXml.MediaType, null,
                regionUnavailable: static () => new GridException(GridErrorCode.CapabilityNotGranted))
                .ConfigureAwait(false);
            var document = reply.ReadLlsdXml();
            if (document is LlsdXml.Undefined)
            {
                // The grid answers <llsd><undef /></llsd> for a plain script; the viewer only checks
                // result.has("experience"), so a response without it means "no associated experience".
                return null;
            }

            if (document is not LlsdXml.Map map)
            {
                throw new ObjectException("GetMetadataResponseInvalid", objectId);
            }

            return map.Entries.GetValueOrDefault("experience") switch
            {
                LlsdXml.Scalar<Guid> id => id.Data,
                LlsdXml.Scalar<string> text when Guid.TryParseExact(text.Data, "D", out var parsed) == true => parsed,
                _ => null,
            };
        }
    }
}
