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

            // The viewer schedules keyword fetching only when SimulatorFeatures publishes LSLSyntaxId, preferring
            // ScriptDefinitions over the legacy LSLSyntax document.
            var features = await client.Features.GetAsync(token);
            var keywords = await client.Scripts.GetKeywordsAsync(token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "region-reads",
                code = keywords is null ? "ScriptKeywordsNotScheduled" : "ScriptKeywordsResolved",
                syntaxId = features.LslSyntaxId,
                resolvedSyntaxId = keywords?.SyntaxId,
                files = keywords?.Files.Count,
                usesDefinitions = keywords?.UsesDefinitionsCapability,
            }));
            if (features.LslSyntaxId is { } expectedSyntax && (keywords is null || keywords.SyntaxId != expectedSyntax))
            {
                throw new LiveCheckException("ScriptKeywordsNotResolvedForSyntaxId");
            }

            // Exercise the viewer's depth, subset and links AIS routes on a plain personal folder.
            var skeleton = client.Inventory.GetSkeleton();
            var plainFolder = skeleton?.Folders.FirstOrDefault(folder => folder.PreferredType == 10 && folder.Id != skeleton.RootId)
                ?? skeleton?.Folders.FirstOrDefault(folder => folder.PreferredType == -1 && folder.Id != skeleton.RootId);
            if (plainFolder is not null)
            {
                InventoryContents depthOne;
                InventoryContents links;
                try
                {
                    depthOne = await client.Inventory.FetchFolderAsync(plainFolder.Id, InventorySource.Personal, depth: 1, token);
                }
                catch (LibFopSLop.Protocol.Http.GridException error)
                {
                    throw new LiveCheckException("InventoryDepthFetchFailed" + error.Code);
                }

                try
                {
                    links = await client.Inventory.FetchLinksAsync(plainFolder.Id, InventorySource.Personal, token);
                }
                catch (LibFopSLop.Protocol.Http.GridException error)
                {
                    throw new LiveCheckException("InventoryLinksFetchFailed" + error.Code);
                }
                var named = depthOne.Items.Take(2).Select(item => item.Id).ToArray();
                var subsetCount = 0;
                if (named.Length > 0)
                {
                    try
                    {
                        var subset = await client.Inventory.FetchSubsetAsync(plainFolder.Id, named, InventorySource.Personal, depth: 0, token);
                        subsetCount = subset.Items.Count;
                    }
                    catch (LibFopSLop.Protocol.Http.GridException error)
                    {
                        throw new LiveCheckException("InventorySubsetFetchFailed" + error.Code);
                    }
                }

                var orphans = await client.Inventory.FetchOrphansAsync(token);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "region-reads",
                    code = "InventoryOrphansAnswered",
                    count = orphans.Count,
                }));

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "region-reads",
                    code = "InventoryDepthSubsetAndLinksAnswered",
                    folders = depthOne.Folders.Count,
                    items = depthOne.Items.Count,
                    links = links.Links.Count,
                    requestedChildren = named.Length,
                    subsetItems = subsetCount,
                }));
            }
        }
    }
}
