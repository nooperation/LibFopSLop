using System.Text;
using LibFopSLop.Client.Models;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    /// <summary>
    /// Whole-model upload (LLMeshUploadThread, llmeshrepository.cpp): the model without its textures goes to
    /// NewFileAgentInventory, which answers with a price and a one-time uploader; its resources, now with the textures,
    /// go to that uploader.
    /// </summary>
    internal sealed partial class ClientSession
    {
        private const int ObjectFolderType = 6;
        private const int WoodMaterial = 3; // LL_MCODE_WOOD
        private const int PrimPhysicsShape = 0; // LLViewerObject::PHYSICS_SHAPE_PRIM
        private const int HullPhysicsShape = 2; // LLViewerObject::PHYSICS_SHAPE_CONVEX_HULL

        // MeshUploadTimeOut, settings.xml.
        private static readonly TimeSpan s_modelUploadTimeout = TimeSpan.FromSeconds(600);

        public async Task<ModelUploadQuote> GetModelQuoteAsync(ModelUpload upload, CancellationToken token)
        {
            ValidateModel(upload);
            if (GetRegionContext().Grants.Contains(AssetUploadCapability) == false)
            {
                throw new ModelUploadException("ModelUploadCapabilityNotGranted");
            }

            var assets = upload.Meshes.Select(MeshAssetWriter.Write).ToArray();
            var document = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["folder_id"] = new LlsdXml.Scalar<Guid>(upload.FolderId ?? ModelFolder(ObjectFolderType)),
                ["texture_folder_id"] = new LlsdXml.Scalar<Guid>(upload.TextureFolderId ?? upload.FolderId ?? ModelFolder(TextureFolderType)),
                ["asset_type"] = new LlsdXml.Scalar<string>("mesh"),
                ["inventory_type"] = new LlsdXml.Scalar<string>("object"),
                ["name"] = new LlsdXml.Scalar<string>(ModelName(upload.Name, "mesh model")),
                ["description"] = new LlsdXml.Scalar<string>("(No Description)"),
                ["next_owner_mask"] = new LlsdXml.Scalar<int>(upload.Permissions.NextOwnerMask),
                ["group_mask"] = new LlsdXml.Scalar<int>(upload.Permissions.GroupMask),
                ["everyone_mask"] = new LlsdXml.Scalar<int>(upload.Permissions.EveryoneMask),
                ["asset_resources"] = ModelResources(upload, assets, includeTextures: false),
            });
            var response = await SendCapabilityAsync(AssetUploadCapability, HttpMethod.Post, token,
                Encoding.UTF8.GetBytes(LlsdXml.Write(document)), LlsdXml.MediaType, null, timeout: s_modelUploadTimeout).ConfigureAwait(false);
            var answer = ReadModelAnswer(response, "upload", "ModelQuoteRefused");
            var uploader = ReadAssetUploader(response);
            var data = answer.Entries.GetValueOrDefault("data") as LlsdXml.Map ?? new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>());
            return new ModelUploadQuote(upload, (int)ReadModelNumber(answer, "upload_price"), ReadModelNumber(data, "resource_cost"),
                ReadModelNumber(data, "model_streaming_cost"), ReadModelNumber(data, "physics_cost"), ReadModelNumber(data, "simulation_cost"), data)
            {
                Uploader = uploader,
                MeshAssets = assets,
            };
        }

        public async Task<UploadedModel> UploadModelAsync(ModelUploadQuote quote, CancellationToken token)
        {
            var uploader = quote.Uploader ?? throw new ArgumentException("The quote did not come from the simulator.", nameof(quote));
            if (quote.Price > 0)
            {
                var balance = GetObservedMoneyBalance() ?? await GetBalanceForUploadAsync(token).ConfigureAwait(false);
                if (balance.Amount < quote.Price)
                {
                    throw new ModelUploadException("InsufficientFunds", detail: $"required={quote.Price}; available={balance.Amount}");
                }
            }

            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(ModelResources(quote.Upload, quote.MeshAssets, includeTextures: true)));
            await _assetUploads.WaitAsync(token).ConfigureAwait(false);
            LlsdXml.Map answer;
            try
            {
                // One attempt only: after a lost answer the money may be spent and the object made.
                var response = await http.PostBinaryAsync(uploader, body, LlsdXml.MediaType, token, s_modelUploadTimeout).ConfigureAwait(false);
                answer = ReadModelAnswer(response, "complete", "ModelUploadRefused");
            }
            finally
            {
                _assetUploads.Release();
            }

            if (quote.Price > 0)
            {
                try
                {
                    _ = await QueueMoneyBalanceQueryAsync(token).ConfigureAwait(false);
                }
                catch (MoneyException)
                {
                }
            }

            return new UploadedModel(ReadUuid(answer, "new_inventory_item"), ReadUuid(answer, "new_asset"), quote.Price, answer);
        }

        private static void ValidateModel(ModelUpload upload)
        {
            if (upload.Meshes.Count == 0 || upload.Instances.Count == 0)
            {
                throw new ArgumentException("A model needs at least one mesh and one instance.", nameof(upload));
            }

            foreach (var mesh in upload.Meshes)
            {
                var faces = mesh.High.Faces.Count;
                if (faces is 0 or > ModelGeometry.MaximumFaces
                    || mesh.Medium.Faces.Count != faces || mesh.Low.Faces.Count != faces || mesh.Lowest.Faces.Count != faces)
                {
                    throw new ArgumentException($"Every level of a mesh needs the same 1 to {ModelGeometry.MaximumFaces} faces.", nameof(upload));
                }
            }

            foreach (var instance in upload.Instances)
            {
                if (instance.Mesh < 0 || instance.Mesh >= upload.Meshes.Count
                    || instance.Faces.Any(face => face.Texture is { } texture && (texture < 0 || texture >= upload.Textures.Count)))
                {
                    throw new ArgumentException("An instance names a mesh or texture the model does not have.", nameof(upload));
                }
            }
        }

        /// <summary>LLMeshUploadThread::wholeModelToLLSD and packModelIntance.</summary>
        private static LlsdXml.Map ModelResources(ModelUpload upload, IReadOnlyList<byte[]> assets, bool includeTextures)
        {
            var resources = new Dictionary<string, LlsdXml.Value>
            {
                ["mesh_list"] = new LlsdXml.Array([.. assets.Select(MeshAssetWriter.Binary)]),
                ["texture_list"] = new LlsdXml.Array([.. upload.Textures.Select(texture =>
                    new LlsdXml.Scalar<ReadOnlyMemory<byte>>(includeTextures ? texture.Jpeg2000 : ReadOnlyMemory<byte>.Empty))]),
                ["instance_list"] = new LlsdXml.Array([.. upload.Instances.Select(instance => ModelInstanceRow(upload, instance))]),
                ["source_format"] = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value> { ["high"] = new LlsdXml.Scalar<int>(0) }),
                ["metric"] = new LlsdXml.Scalar<string>("MUT_Unspecified"),
            };
            if (includeTextures == false && upload.Textures.Count > 0)
            {
                // Without sizes the simulator prices every texture as 1024 x 1024.
                resources["texture_info"] = new LlsdXml.Array([.. upload.Textures.Select(static texture => new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                {
                    ["width"] = new LlsdXml.Scalar<int>(texture.Width),
                    ["height"] = new LlsdXml.Scalar<int>(texture.Height),
                }))]);
            }

            return new LlsdXml.Map(resources);
        }

        private static LlsdXml.Map ModelInstanceRow(ModelUpload upload, ModelInstance instance)
        {
            var mesh = upload.Meshes[instance.Mesh];
            var rotation = instance.Rotation;
            return new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["position"] = MeshAssetWriter.Reals(instance.Position),
                ["rotation"] = MeshAssetWriter.Reals(rotation.X, rotation.Y, rotation.Z, rotation.W),
                ["scale"] = MeshAssetWriter.Reals(instance.Scale),
                ["material"] = new LlsdXml.Scalar<int>(WoodMaterial),
                ["physics_shape_type"] = new LlsdXml.Scalar<int>(mesh.Physics.IsDetailed ? PrimPhysicsShape : HullPhysicsShape),
                ["mesh"] = new LlsdXml.Scalar<int>(instance.Mesh),
                ["mesh_name"] = new LlsdXml.Scalar<string>(ModelName(instance.Name, mesh.Name)),
                ["face_list"] = new LlsdXml.Array([.. instance.Faces.Take(mesh.High.Faces.Count).Select(ModelFaceRow)]),
            });
        }

        private static LlsdXml.Map ModelFaceRow(ModelFaceLook face)
        {
            var row = new Dictionary<string, LlsdXml.Value>
            {
                ["diffuse_color"] = MeshAssetWriter.Reals(face.Color.X, face.Color.Y, face.Color.Z, face.Color.W),
                ["fullbright"] = new LlsdXml.Scalar<bool>(face.FullBright),
            };
            if (face.Texture is { } texture)
            {
                row["image"] = new LlsdXml.Scalar<int>(texture);
                row["scales"] = new LlsdXml.Scalar<double>(1);
                row["scalet"] = new LlsdXml.Scalar<double>(1);
                row["offsets"] = new LlsdXml.Scalar<double>(0);
                row["offsett"] = new LlsdXml.Scalar<double>(0);
                row["imagerot"] = new LlsdXml.Scalar<double>(0);
            }

            return new LlsdXml.Map(row);
        }

        private Guid ModelFolder(int preferredType)
        {
            return _login?.Inventory?.Folders.FirstOrDefault(folder => folder.PreferredType == preferredType)?.Id
                ?? throw new ModelUploadException("ModelUploadFolderUnavailable");
        }

        private static string ModelName(string name, string fallback)
        {
            var kept = StripNonprintable(name).Trim();
            return kept.Length == 0 ? fallback : kept[..Math.Min(kept.Length, 63)];
        }

        /// <summary>Reads an answer that says it reached <paramref name="state"/>, or throws with the simulator's reasons.</summary>
        private static LlsdXml.Map ReadModelAnswer(CapabilityResponse response, string state, string refusal)
        {
            LlsdXml.Map? map;
            try
            {
                map = response.ReadLlsdXml() as LlsdXml.Map;
            }
            catch (GridException)
            {
                map = null;
            }

            if (map is null)
            {
                throw new ModelUploadException("ModelUploadResponseInvalid");
            }

            var reached = ReadModelText(map, "state");
            if (reached == state)
            {
                return map;
            }

            // log_upload_error (llmeshrepository.cpp): one message, and often a list with the actual causes.
            var error = map.Entries.GetValueOrDefault("error") as LlsdXml.Map ?? map;
            var messages = new List<string?> { ReadModelText(error, "message") };
            if (error.Entries.GetValueOrDefault("errors") is LlsdXml.Array causes)
            {
                messages.AddRange(causes.Items.OfType<LlsdXml.Map>().Select(static cause => ReadModelText(cause, "message")));
            }

            var detail = string.Join(" ", messages.Where(static text => string.IsNullOrWhiteSpace(text) == false).Distinct());
            throw new ModelUploadException(refusal, ReadModelText(error, "identifier"), detail.Length > 0 ? detail : $"state={reached ?? "missing"}");
        }

        private static string? ReadModelText(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) is LlsdXml.Scalar<string> text ? text.Data : null;
        }

        private static double ReadModelNumber(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<int> integer => integer.Data,
                LlsdXml.Scalar<double> real => real.Data,
                _ => 0,
            };
        }
    }
}
