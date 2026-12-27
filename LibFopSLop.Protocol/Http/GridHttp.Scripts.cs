using System.Text;

namespace LibFopSLop.Protocol.Http
{
    public sealed record TaskScriptUploadResult(Guid AssetId, bool Compiled, IReadOnlyList<string> Errors);
    public sealed record PersonalScriptUploadResult(Guid AssetId, bool Compiled, IReadOnlyList<string> Errors);

    public sealed partial class GridHttp
    {
        public const int MaximumScriptSourceBytes = 1024 * 1024;

        /// <summary>Uploads task-script source once to a server-issued same-origin HTTPS endpoint. Never accepts a paid upload.</summary>
        public Task<TaskScriptUploadResult> UploadTaskScriptAsync(RegionCapabilities grants, Guid objectId, Guid itemId, bool running, ReadOnlyMemory<byte> source, CancellationToken token)
        {
            return UploadTaskScriptAsync(grants, objectId, itemId, running, "mono", Guid.Empty, source, token);
        }

        /// <summary>
        /// Uploads task-script source with the editor's compile target and associated experience, as
        /// LLScriptAssetUpload::generatePostBody sends them (llviewerassetupload.cpp:838-847).
        /// </summary>
        public async Task<TaskScriptUploadResult> UploadTaskScriptAsync(
            RegionCapabilities grants,
            Guid objectId,
            Guid itemId,
            bool running,
            string target,
            Guid experience,
            ReadOnlyMemory<byte> source,
            CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(grants);
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ValidateScriptTarget(target);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(source.Length, MaximumScriptSourceBytes, nameof(source));
            token.ThrowIfCancellationRequested();
            const string Capability = "UpdateScriptTask";
            var metadata = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["task_id"] = new LlsdXml.Scalar<Guid>(objectId),
                ["item_id"] = new LlsdXml.Scalar<Guid>(itemId),
                ["is_script_running"] = new LlsdXml.Scalar<bool>(running),
                ["target"] = new LlsdXml.Scalar<string>(target),
                ["experience"] = new LlsdXml.Scalar<Guid>(experience),
            });
            var (response, status) = await UploadFreeInventoryAssetAsync(grants, Capability, metadata, source, token).ConfigureAwait(false);
            var result = ReadScriptUploadResult(response);
            return new TaskScriptUploadResult(result.AssetId, result.Compiled, result.Errors);
        }

        public Task<PersonalScriptUploadResult> UploadPersonalScriptAsync(RegionCapabilities grants, Guid itemId, ReadOnlyMemory<byte> source, CancellationToken token)
        {
            return UploadPersonalScriptAsync(grants, itemId, "mono", source, token);
        }

        /// <summary>Uploads personal-script source with the editor's selected compile target.</summary>
        public async Task<PersonalScriptUploadResult> UploadPersonalScriptAsync(RegionCapabilities grants, Guid itemId, string target, ReadOnlyMemory<byte> source, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(grants);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ValidateScriptTarget(target);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(source.Length, MaximumScriptSourceBytes, nameof(source));
            var metadata = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["item_id"] = new LlsdXml.Scalar<Guid>(itemId),
                ["target"] = new LlsdXml.Scalar<string>(target),
            });
            var (response, status) = await UploadFreeInventoryAssetAsync(grants, "UpdateScriptAgent", metadata, source, token).ConfigureAwait(false);
            var result = ReadScriptUploadResult(response);
            return new PersonalScriptUploadResult(result.AssetId, result.Compiled, result.Errors);
        }

        private static void ValidateScriptTarget(string target)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(target);
            if (target.Length > 32)
            {
                throw new ArgumentOutOfRangeException(nameof(target));
            }
        }

        /// <summary>
        /// Reads the compile answer. The viewer tests <c>response["compiled"]</c> for truth and reports
        /// <c>response["errors"]</c>; a missing compiled flag is a compile failure, not a malformed capability.
        /// </summary>
        private static (Guid AssetId, bool Compiled, IReadOnlyList<string> Errors) ReadScriptUploadResult(LlsdXml.Map response)
        {
            var compiled = Field(response, "compiled") switch
            {
                LlsdXml.Scalar<bool> value => value.Data,
                LlsdXml.Scalar<int> value => value.Data != 0,
                _ => false,
            };
            var assetId = Field(response, "new_asset") switch
            {
                LlsdXml.Scalar<Guid> id => id.Data,
                LlsdXml.Scalar<string> text when Guid.TryParseExact(text.Data, "D", out var id) => id,
                _ => Guid.Empty,
            };
            var errors = new List<string>();
            if (Field(response, "errors") is LlsdXml.Array entries)
            {
                foreach (var entry in entries.Items)
                {
                    if (entry is LlsdXml.Scalar<string> text)
                    {
                        errors.Add(text.Data);
                    }
                }
            }

            return (assetId, compiled, errors.AsReadOnly());
        }

        public async Task<Guid> UploadPersonalNotecardAsync(RegionCapabilities grants, Guid itemId, ReadOnlyMemory<byte> asset, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(grants);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(asset.Length, NotecardCodec.MaximumAssetBytes, nameof(asset));
            var metadata = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["item_id"] = new LlsdXml.Scalar<Guid>(itemId),
            });
            var (response, status) = await UploadFreeInventoryAssetAsync(grants, "UpdateNotecardAgentInventory", metadata, asset, token).ConfigureAwait(false);
            return ReadUploadedAssetId(response, status);
        }

        /// <summary>Uploads a gesture asset into an existing world gesture item through UpdateGestureTaskInventory.</summary>
        public async Task<Guid> UploadGestureTaskAsync(RegionCapabilities grants, Guid objectId, Guid itemId, ReadOnlyMemory<byte> asset, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(grants);
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(asset.Length, GestureCodec.MaximumAssetBytes, nameof(asset));
            var metadata = TaskMetadata(objectId, itemId);
            var (response, status) = await UploadFreeInventoryAssetAsync(grants, "UpdateGestureTaskInventory", metadata, asset, token).ConfigureAwait(false);
            return ReadUploadedAssetId(response, status);
        }

        /// <summary>Uploads a material asset into an existing world material item through UpdateMaterialTaskInventory.</summary>
        public async Task<Guid> UploadMaterialTaskAsync(RegionCapabilities grants, Guid objectId, Guid itemId, ReadOnlyMemory<byte> asset, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(grants);
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(asset.Length, MaterialCodec.MaximumAssetBytes, nameof(asset));
            var metadata = TaskMetadata(objectId, itemId);
            var (response, status) = await UploadFreeInventoryAssetAsync(grants, "UpdateMaterialTaskInventory", metadata, asset, token).ConfigureAwait(false);
            return ReadUploadedAssetId(response, status);
        }

        /// <summary>
        /// Uploads a settings asset into a settings item inside an object through UpdateSettingsTaskInventory. The official function
        /// posts to UpdateSettingsAgentInventory (llsettingsvo.cpp:262-292), but nothing calls it, and the grid answers that with
        /// error 500, as it looks for the item in the inventory of the resident.
        /// </summary>
        public async Task<Guid> UploadTaskSettingsAsync(RegionCapabilities grants, Guid objectId, Guid itemId, ReadOnlyMemory<byte> asset, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(grants);
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(asset.Length, SettingsCodec.MaximumAssetBytes, nameof(asset));
            var metadata = TaskMetadata(objectId, itemId);
            var (response, status) = await UploadFreeInventoryAssetAsync(grants, "UpdateSettingsTaskInventory", metadata, asset, token).ConfigureAwait(false);
            return ReadUploadedAssetId(response, status);
        }

        private static LlsdXml.Map TaskMetadata(Guid objectId, Guid itemId)
        {
            return new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["task_id"] = new LlsdXml.Scalar<Guid>(objectId),
                ["item_id"] = new LlsdXml.Scalar<Guid>(itemId),
            });
        }
        /// <summary>
        /// Uploads an environment settings asset to an existing settings item through UpdateSettingsAgentInventory, the
        /// endpoint the viewer environment editor uses (llsettingsvo.cpp:202-260). Free inventory upload.
        /// </summary>
        public async Task<Guid> UploadSettingsAgentAsync(RegionCapabilities grants, Guid itemId, ReadOnlyMemory<byte> asset, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(grants);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(asset.Length, SettingsCodec.MaximumAssetBytes, nameof(asset));
            var metadata = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["item_id"] = new LlsdXml.Scalar<Guid>(itemId),
            });
            var (response, status) = await UploadFreeInventoryAssetAsync(grants, "UpdateSettingsAgentInventory", metadata, asset, token).ConfigureAwait(false);
            return ReadUploadedAssetId(response, status);
        }
        /// <summary>
        /// Uploads a material asset to an existing material item through UpdateMaterialAgentInventory, the endpoint the
        /// viewer's material editor uses (llmaterialeditor.cpp:1554-1610). Free inventory upload, not a paid asset upload.
        /// </summary>
        public async Task<Guid> UploadMaterialAgentAsync(RegionCapabilities grants, Guid itemId, ReadOnlyMemory<byte> asset, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(grants);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(asset.Length, MaterialCodec.MaximumAssetBytes, nameof(asset));
            var metadata = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["item_id"] = new LlsdXml.Scalar<Guid>(itemId),
            });
            var (response, status) = await UploadFreeInventoryAssetAsync(grants, "UpdateMaterialAgentInventory", metadata, asset, token).ConfigureAwait(false);
            return ReadUploadedAssetId(response, status);
        }
        /// <summary>
        /// Uploads a gesture asset to an existing gesture item through UpdateGestureAgentInventory, which is the endpoint the
        /// viewer's gesture editor uses (llpreviewgesture.cpp:1101-1137). Free inventory upload, not a paid asset upload.
        /// </summary>
        public async Task<Guid> UploadGestureAgentAsync(RegionCapabilities grants, Guid itemId, ReadOnlyMemory<byte> asset, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(grants);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(asset.Length, GestureCodec.MaximumAssetBytes, nameof(asset));
            var metadata = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["item_id"] = new LlsdXml.Scalar<Guid>(itemId),
            });
            var (response, status) = await UploadFreeInventoryAssetAsync(grants, "UpdateGestureAgentInventory", metadata, asset, token).ConfigureAwait(false);
            return ReadUploadedAssetId(response, status);
        }
        /// <summary>
        /// Uploads task-notecard text to UpdateNotecardTaskInventory, the endpoint the viewer's notecard editor uses for
        /// an object's notecard (llpreviewnotecard.cpp:520-553). This is a free inventory upload, not a paid asset upload.
        /// </summary>
        public async Task<Guid> UploadTaskNotecardAsync(RegionCapabilities grants, Guid objectId, Guid itemId, ReadOnlyMemory<byte> asset, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(grants);
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(itemId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(asset.Length, NotecardCodec.MaximumAssetBytes, nameof(asset));
            var metadata = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["task_id"] = new LlsdXml.Scalar<Guid>(objectId),
                ["item_id"] = new LlsdXml.Scalar<Guid>(itemId),
            });
            var (response, status) = await UploadFreeInventoryAssetAsync(grants, "UpdateNotecardTaskInventory", metadata, asset, token).ConfigureAwait(false);
            return ReadUploadedAssetId(response, status);
        }
        private async Task<(LlsdXml.Map Response, int Status)> UploadFreeInventoryAssetAsync(
            RegionCapabilities grants, string capability, LlsdXml.Map metadata, ReadOnlyMemory<byte> source, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var endpoint = grants.Find(capability) ?? throw new GridException(GridErrorCode.CapabilityNotGranted);
            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(metadata));

            // The viewer allows three stage-1/stage-2 rounds, re-requesting a fresh one-time uploader after a failed
            // stage 2 and pausing one second between attempts (llviewerassetupload.cpp:896-947).
            const int MaximumUploadAttempts = 3;
            for (var attempt = 1; attempt <= MaximumUploadAttempts; attempt++)
            {
                if (attempt > 1)
                {
                    await DelayAsync(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
                }

                var first = await SendCapabilityAsync(grants, capability, HttpMethod.Post, token, body, LlsdXml.MediaType, throwOnHttpFailure: false).ConfigureAwait(false);
                var offer = TryReadUploadMap(first);
                if (first.Status is < 200 or > 299 || offer is null || offer.Entries.ContainsKey("error"))
                {
                    // The viewer reports the server's message/label from the failure body (llviewerassetupload.cpp:1010-1070).
                    throw UploadFailure(first.Status, offer);
                }

                RejectUploadCharge(offer, first.Status);
                if (Text(offer, "state") != "upload")
                {
                    throw UploadFailure(first.Status, offer);
                }

                var uploader = Field(offer, "uploader") switch
                {
                    LlsdXml.Scalar<Uri> uri => uri.Data,
                    LlsdXml.Scalar<string> text when Uri.TryCreate(text.Data, UriKind.Absolute, out var uri) => uri,
                    _ => null,
                };
                if (uploader is null || IsHttpsCapability(uploader) == false || uploader.Authority != endpoint.Authority)
                {
                    throw new GridException(GridErrorCode.InvalidUploadEndpoint);
                }

                LlsdXml.Map? response = null;
                var status = 0;
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, uploader)
                    {
                        Content = new ReadOnlyMemoryContent(source),
                    };
                    // The viewer posts the file through LLCore's default headers, so the uploader receives llsd+xml.
                    request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(LlsdXml.MediaType);
                    var uploaded = await SendAsync(request, LlsdXml.MediaType, token, throwOnHttpFailure: false).ConfigureAwait(false);
                    status = uploaded.Status;
                    response = TryReadUploadMap(uploaded.Body, uploaded.Status);
                }
                catch (GridException error) when (attempt < MaximumUploadAttempts && IsRetryableUploadFailure(error))
                {
                    continue;
                }

                if (status is >= 200 and <= 299 && response is not null && Text(response, "state") == "complete")
                {
                    RejectUploadCharge(response, status);
                    return (response, status);
                }

                if (attempt == MaximumUploadAttempts)
                {
                    throw UploadFailure(status, response);
                }
            }

            throw new GridException(GridErrorCode.InvalidCapabilityResponse);
        }

        private static bool IsRetryableUploadFailure(GridException error)
        {
            return error.Code is GridErrorCode.TransportFailure or GridErrorCode.HttpFailure
                or GridErrorCode.InvalidCapabilityResponse;
        }

        private static LlsdXml.Map? TryReadUploadMap(CapabilityResponse response)
        {
            return TryReadUploadMap(response.Body, response.Status);
        }

        private static LlsdXml.Map? TryReadUploadMap(ReadOnlyMemory<byte> body, int status)
        {
            if (body.Length == 0)
            {
                return null;
            }

            try
            {
                return ReadCapabilityBody(body.ToArray(), status) as LlsdXml.Map;
            }
            catch (GridException)
            {
                return null;
            }
        }

        private static GridException UploadFailure(int status, LlsdXml.Map? response)
        {
            return new GridException(GridErrorCode.InvalidCapabilityResponse, status == 0 ? null : status)
            {
                ServerMessage = response is null ? null : Text(response, "message"),
                ServerLabel = response is null ? null : Text(response, "label"),
            };
        }

        private static Guid ReadUploadedAssetId(LlsdXml.Map response, int status)
        {
            var assetId = Field(response, "new_asset") switch
            {
                LlsdXml.Scalar<Guid> id => id.Data,
                LlsdXml.Scalar<string> text when Guid.TryParseExact(text.Data, "D", out var id) => id,
                _ => Guid.Empty,
            };
            if (assetId == Guid.Empty)
            {
                throw InvalidCapability(status);
            }
            return assetId;
        }

        private static void RejectUploadCharge(LlsdXml.Map map, int status)
        {
            var charge = Field(map, "upload_price") switch
            {
                null => 0u,
                LlsdXml.Scalar<int> { Data: >= 0 } value => (uint)value.Data,
                LlsdXml.Scalar<uint> value => value.Data,
                _ => throw InvalidCapability(status),
            };
            if (charge != 0)
            {
                throw new GridException(GridErrorCode.UploadChargeNotAllowed, httpStatus: status);
            }
        }
    }
}
