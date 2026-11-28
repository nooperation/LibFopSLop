using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class RegionReadChecks
    {
        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            var location = client.Avatar.Location ?? throw new LiveCheckException("AvatarPositionUnavailable");

            // RemoteParcelRequest resolves the parcel the avatar stands on; the UUID form must be stable per position.
            var parcelId = await client.Parcels.GetParcelIdAsync(location.Position, token);
            if (parcelId == Guid.Empty)
            {
                throw new LiveCheckException("ParcelIdNotResolved");
            }

            var again = await client.Parcels.GetParcelIdAsync(location.Position, token);
            if (again != parcelId)
            {
                throw new LiveCheckException("ParcelIdNotStable");
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "region-reads", code = "ParcelIdResolved", parcelId }));

            var land = await client.Parcels.GetLandResourcesAsync(parcelId, token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "region-reads",
                code = "LandResourcesAnswered",
                hasSummary = land.Summary is not null,
                hasDetails = land.Details is not null,
            }));

            if (land.Summary is { } summary)
            {
                var document = await client.Parcels.GetDocumentAsync(summary, token);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "region-reads",
                    code = "LandResourceDocumentRead",
                    type = document.GetType().Name,
                }));
            }

            var mesh = await client.Uploads.GetMeshUploadPermissionAsync(token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "region-reads",
                code = "MeshUploadPermissionRead",
                allowed = mesh.Allowed,
                status = mesh.Status,
                keys = mesh.Document.Entries.Count,
            }));

            var definitions = await client.Scripts.GetDefinitionsAsync(token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "region-reads",
                code = "ScriptDefinitionsRead",
                files = definitions.Count,
                bytes = definitions.Values.Sum(file => (long)file.Length),
            }));
            var syntax = await client.Scripts.GetLslSyntaxAsync(token);
            if (syntax.Version <= 0)
            {
                throw new LiveCheckException("LslSyntaxVersionUnexpected");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "region-reads",
                code = "LslSyntaxRead",
                version = syntax.Version,
                keys = syntax.Document.Entries.Count,
            }));
        }
    }
}