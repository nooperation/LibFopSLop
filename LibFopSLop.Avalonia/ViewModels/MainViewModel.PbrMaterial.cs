using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        /// <summary>One face's base PBR material merged with the simulator's current override delta.</summary>
        public sealed record PbrFaceMaterial(
            int Face,
            Guid MaterialId,
            PbrMaterialOverride Material,
            bool HasOverride);

        /// <summary>
        /// Loads the document LLMaterialEditor would edit: the face's base material asset with the
        /// streamed override delta applied. Returns null when the face has no base PBR material
        /// (the official editor refuses those faces).
        /// </summary>
        public async Task<PbrFaceMaterial?> LoadPbrFaceMaterialAsync(Guid objectId, int face, CancellationToken cancellationToken)
        {
            var client = _session.Client;
            if (client is null)
            {
                return null;
            }

            var faceInfo = client.Objects.GetPbrMaterialFaces(objectId)
                .FirstOrDefault(candidate => candidate.Face == face);
            if (faceInfo is null)
            {
                DiagnosticsHub.Record("pbr-material", "PBR face has no base material.", new
                {
                    objectId,
                    face,
                });
                return null;
            }

            var baseMaterial = PbrMaterialOverride.Default;
            if (faceInfo.MaterialId != Guid.Empty && faceInfo.MaterialId != MaterialCodec.BlankAssetId)
            {
                var json = await LoadDiagnosticMaterialAssetAsync(faceInfo.MaterialId, cancellationToken)
                    .ConfigureAwait(true);
                if (string.IsNullOrWhiteSpace(json) == false)
                {
                    baseMaterial = PbrMaterialOverrideCodec.Decode(json);
                }
            }

            var delta = client.Objects.GetMaterialOverride(objectId)?.Faces
                .FirstOrDefault(candidate => candidate.Face == face);
            var material = PbrMaterialMerge.Apply(baseMaterial, delta);
            DiagnosticsHub.Record("pbr-material", "PBR face loaded.", new
            {
                objectId,
                face,
                materialId = faceInfo.MaterialId,
                hasOverride = delta is not null,
                alphaMode = material.AlphaMode.ToString(),
                doubleSided = material.DoubleSided,
            });
            return new PbrFaceMaterial(face, faceInfo.MaterialId, material, delta is not null);
        }

        /// <summary>Writes a full override document to one face of every selected object.</summary>
        public async Task<ObjectEditOutcome> ApplyPbrFaceMaterialAsync(
            IReadOnlyList<Guid> objectIds,
            int face,
            PbrMaterialOverride material,
            CancellationToken cancellationToken)
        {
            var client = _session.Client;
            if (client is null)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            string json;
            try
            {
                json = PbrMaterialOverrideCodec.Encode(material);
            }
            catch (Exception exception) when (exception is ArgumentException or FormatException)
            {
                return new ObjectEditOutcome(false, Error: exception.Message);
            }

            var ids = objectIds.Where(id => id != Guid.Empty).Distinct().ToArray();
            var applied = 0;
            string? error = null;
            foreach (var id in ids)
            {
                // The official editor only edits faces with a base material; the simulator would
                // silently ignore the override otherwise.
                if (client.Objects.GetPbrMaterialFaces(id).Any(candidate => candidate.Face == face) == false)
                {
                    error ??= "The face has no base PBR material.";
                    continue;
                }

                try
                {
                    await client.Objects.SetMaterialOverrideAsync(id, face, json, cancellationToken)
                        .ConfigureAwait(true);
                    applied++;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    error ??= exception.Message;
                }
            }

            DiagnosticsHub.Record("pbr-material", "PBR override applied.", new
            {
                objects = ids,
                face,
                applied,
                jsonLength = json.Length,
                success = applied > 0,
            });
            return new ObjectEditOutcome(applied > 0, applied, error);
        }

        /// <summary>
        /// Assigns an inventory material asset to a face (the material editor's material picker). This
        /// replaces the base material and clears any override on the face. No face means every face, an empty material takes it off,
        /// and the outcome waits for the region to show the change (up to five seconds).
        /// </summary>
        public async Task<ObjectEditOutcome> AssignPbrBaseMaterialAsync(
            IReadOnlyList<Guid> objectIds,
            int? face,
            Guid materialAssetId,
            CancellationToken cancellationToken)
        {
            var client = _session.Client;
            if (client is null)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            var ids = objectIds.Where(id => id != Guid.Empty).Distinct().ToArray();
            if (ids.Length == 0)
            {
                return new ObjectEditOutcome(false, Error: "Select an object first.");
            }

            try
            {
                var updates = new List<ObjectMaterialAssetUpdate>();
                foreach (var id in ids)
                {
                    int[] faces = face is { } one
                        ? [one]
                        : [.. Enumerable.Range(0, (await client.Objects.GetSurfaceFacesAsync(id, cancellationToken).ConfigureAwait(true)).Count)];
                    updates.AddRange(faces.Select(index => new ObjectMaterialAssetUpdate(id, index, materialAssetId)));
                }

                foreach (var chunk in updates.Chunk(255))
                {
                    await client.Objects.ApplyMaterialAssetsAsync(chunk, cancellationToken).ConfigureAwait(true);
                }

                for (var attempt = 0; attempt < 25 && updates.Exists(update => HasPbrMaterial(client, update) == false); attempt++)
                {
                    await Task.Delay(200, cancellationToken).ConfigureAwait(true);
                }

                DiagnosticsHub.Record("pbr-material", "PBR base material assigned.", new
                {
                    objects = ids,
                    face,
                    materialAssetId,
                });
                return new ObjectEditOutcome(true, ids.Length);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DiagnosticsHub.Record("pbr-material", "PBR base material assignment rejected.", new
                {
                    objects = ids,
                    face,
                    materialAssetId,
                    error = exception.Message,
                });
                return new ObjectEditOutcome(false, Error: exception.Message);
            }
        }

        private static bool HasPbrMaterial(SecondLifeClient client, ObjectMaterialAssetUpdate update)
        {
            var current = client.Objects.GetPbrMaterialFaces(update.ObjectId).FirstOrDefault(face => face.Face == update.Face)?.MaterialId ?? Guid.Empty;
            return current == update.AssetId;
        }

        /// <summary>Clears the face override, returning it to the base material.</summary>
        public async Task<ObjectEditOutcome> ClearPbrFaceMaterialAsync(
            IReadOnlyList<Guid> objectIds,
            int face,
            CancellationToken cancellationToken)
        {
            var client = _session.Client;
            if (client is null)
            {
                return new ObjectEditOutcome(false, Error: "Not connected.");
            }

            var ids = objectIds.Where(id => id != Guid.Empty).Distinct().ToArray();
            var applied = 0;
            string? error = null;
            foreach (var id in ids)
            {
                try
                {
                    await client.Objects.ClearMaterialOverrideAsync(id, face, cancellationToken)
                        .ConfigureAwait(true);
                    applied++;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    error ??= exception.Message;
                }
            }

            for (var attempt = 0; attempt < 25 && error is null
                && ids.Any(id => client.Objects.GetMaterialOverride(id)?.Faces.Any(row => row.Face == face) == true); attempt++)
            {
                await Task.Delay(200, cancellationToken).ConfigureAwait(true);
            }

            DiagnosticsHub.Record("pbr-material", "PBR override cleared.", new
            {
                objects = ids,
                face,
                applied,
                success = applied > 0,
            });
            return new ObjectEditOutcome(applied > 0, applied, error);
        }
    }
}
