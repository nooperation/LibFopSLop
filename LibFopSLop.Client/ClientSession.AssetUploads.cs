using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public enum AssetUploadKind
    {
        Texture,
        Sound,
        Animation,
        Snapshot,
    }

    public sealed record AssetUploadPermissions(int EveryoneMask, int GroupMask, int NextOwnerMask)
    {
        /// <summary>The viewer's fallback creation permissions when the server reports none: move and transfer.</summary>
        public static AssetUploadPermissions Default { get; } = new(0, 0, 0x00082000);
    }

    public sealed record AssetUploadRequest(AssetUploadKind Kind, ReadOnlyMemory<byte> Data)
    {
        public Guid? FolderId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public AssetUploadPermissions Permissions { get; init; } = AssetUploadPermissions.Default;
        public int? ExpectedUploadCost { get; init; }
    }

    public sealed record UploadedAsset(Guid ItemId, Guid AssetId, AssetUploadKind Kind, int UploadPrice, InventoryItemDetails Item);

    public sealed class AssetUploadException : Exception
    {
        public AssetUploadException(string code, string? detail = null) : base(code)
        {
            Code = code;
            Detail = detail;
        }

        public string Code { get; }
        public string? Detail { get; }
    }

    public sealed record AssetUploadUnconfirmedEvent(string Code) : ClientEvent
    {
        public AssetUploadKind Kind { get; init; }
    }

    internal sealed partial class ClientSession
    {
        private const string AssetUploadCapability = "NewFileAgentInventory";
        private const int MaximumAssetUploadAttempts = 3;
        // 2048 × 2048 with alpha takes 2 MB as the official viewer encodes it, a normal map without loss several times that
        private const int MaximumUploadedImageBytes = 16 * 1024 * 1024;
        private const int MaximumUploadedSoundBytes = 10 * 1024 * 1024;
        private const int MaximumUploadedAnimationBytes = 1024 * 1024;
        private const int TextureFolderType = 0;
        private const int SoundFolderType = 1;
        private const int SnapshotFolderType = 15;
        private const int AnimationFolderType = 20;
        private const int LegacyInlineUploadLimit = 1100; // asset_size + 100 < MTU 1200 (llviewerassetstorage.cpp:201).
        private readonly SemaphoreSlim _assetUploads = new(1, 1);
        private readonly Lock _legacyUploadGate = new();
        private readonly Dictionary<(Guid AssetId, sbyte AssetType), TaskCompletionSource<bool>> _legacyUploads = [];

        internal ViewerBenefits? LoginBenefits => _login?.Benefits;

        public async Task<UploadedAsset> UploadAssetAsync(AssetUploadRequest request, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(request);
            ValidateAssetUpload(request);
            // LLResourceUploadInfo::assignDefaults strips nonprintable bytes and substitutes the viewer's defaults
            // before the capability body is built (llviewerassetupload.cpp:284-298).
            request = NormalizeAssetUpload(request);
            var agentId = _login!.Agent;
            try
            {
                await _assetUploads.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    return await RunAssetUploadAsync(request, agentId, token).ConfigureAwait(false);
                }
                finally
                {
                    _assetUploads.Release();
                }
            }
            catch (AssetUploadException error)
            {
                _events.TryWrite(new AssetUploadUnconfirmedEvent(error.Code) { Kind = request.Kind });
                throw;
            }
            catch (GridException error)
            {
                _events.TryWrite(new AssetUploadUnconfirmedEvent(error.Code.ToString()) { Kind = request.Kind });
                throw;
            }
        }

        private async Task<UploadedAsset> RunAssetUploadAsync(AssetUploadRequest request, Guid agentId, CancellationToken token)
        {
            var benefits = LoginBenefits;
            var expectedCost = request.ExpectedUploadCost ?? ExpectedUploadCost(request, benefits);
            if (expectedCost > 0)
            {
                var balance = GetObservedMoneyBalance() ?? await GetBalanceForUploadAsync(token).ConfigureAwait(false);
                if (balance.Amount < expectedCost)
                {
                    throw new AssetUploadException("InsufficientFunds", $"required={expectedCost}; available={balance.Amount}");
                }
            }

            var folderId = request.FolderId ?? DefaultUploadFolder(request.Kind);
            var context = GetRegionContext();
            if (context.Grants.Contains(AssetUploadCapability) == false)
            {
                return await RunLegacyAssetUploadAsync(request, folderId, expectedCost, token).ConfigureAwait(false);
            }

            var body = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["folder_id"] = new LlsdXml.Scalar<Guid>(folderId),
                ["asset_type"] = new LlsdXml.Scalar<string>(AssetTypeName(request.Kind)),
                ["inventory_type"] = new LlsdXml.Scalar<string>(InventoryTypeName(request.Kind)),
                ["name"] = new LlsdXml.Scalar<string>(request.Name),
                ["description"] = new LlsdXml.Scalar<string>(request.Description),
                ["next_owner_mask"] = new LlsdXml.Scalar<int>(request.Permissions.NextOwnerMask),
                ["group_mask"] = new LlsdXml.Scalar<int>(request.Permissions.GroupMask),
                ["everyone_mask"] = new LlsdXml.Scalar<int>(request.Permissions.EveryoneMask),
                ["expected_upload_cost"] = new LlsdXml.Scalar<int>(expectedCost),
            });
            var requestBody = Encoding.UTF8.GetBytes(LlsdXml.Write(body));
            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            var (itemId, assetId, uploadPrice) = await PostAssetUploadAsync(http, requestBody, request.Data, expectedCost, token).ConfigureAwait(false);
            var item = await FetchInventoryItemDetailsAsync(itemId, InventorySource.Personal, token).ConfigureAwait(false);
            if (item.AssetId != assetId
                || item.Item.ParentId != folderId
                || item.Item.Name != request.Name
                || item.Item.Description != request.Description)
            {
                throw new AssetUploadException("AssetUploadReadbackMismatch", $"item={itemId:D}; asset={assetId:D}");
            }

            if (uploadPrice > 0)
            {
                // The viewer requests a fresh balance after a paid upload without blocking the upload result
                // (llviewerassetupload.cpp:958-966).
                try
                {
                    _ = await QueueMoneyBalanceQueryAsync(token).ConfigureAwait(false);
                }
                catch (MoneyException)
                {
                }
            }

            return new UploadedAsset(itemId, assetId, request.Kind, uploadPrice, item);
        }

        /// <summary>
        /// Legacy upload fallback when NewFileAgentInventory is absent (llviewermenufile.cpp:1440-1491): derive the
        /// asset id from the transaction and session, send AssetUploadRequest with inline data or a registered VFile,
        /// wait for AssetUploadComplete, then create the inventory item with the transaction id and read it back.
        /// </summary>
        private async Task<UploadedAsset> RunLegacyAssetUploadAsync(AssetUploadRequest request, Guid folderId, int expectedCost, CancellationToken token)
        {
            var login = _login ?? throw new AssetUploadException("AssetUploadSessionRequired");
            var (assetType, inventoryType) = LegacyUploadTypes(request.Kind);
            var transactionId = Guid.NewGuid();
            var assetId = MakeLegacyAssetId(transactionId, LegacyAssetSession(login));
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var key = (assetId, (sbyte)assetType);
            lock (_legacyUploadGate)
            {
                if (_legacyUploads.TryAdd(key, completion) == false)
                {
                    throw new InvalidOperationException("A legacy upload for this asset is already pending.");
                }
            }

            var servesAsset = false;
            try
            {
                var inline = request.Data.Length < LegacyInlineUploadLimit;
                if (inline == false)
                {
                    ServeAsset(assetId, assetType, request.Data.ToArray());
                    servesAsset = true;
                }

                await SendRawAsync(MessageId.AssetUploadRequest,
                    SimMessages.AssetUploadRequest(transactionId, (sbyte)assetType, tempFile: false, storeLocal: false,
                        inline ? request.Data.Span : ReadOnlySpan<byte>.Empty), reliable: true, zeroCode: false, token)
                    .ConfigureAwait(false);

                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60), _services.Time);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token, _stopToken);
                bool success;
                try
                {
                    success = await completion.Task.WaitAsync(linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
                {
                    throw new AssetUploadException("LegacyAssetUploadTimeout");
                }

                if (success == false)
                {
                    throw new AssetUploadException("LegacyAssetUploadRejected");
                }

                var item = await CreatePersonalInventoryItemAsync(
                    folderId,
                    request.Name,
                    request.Description,
                    assetType,
                    inventoryType,
                    linked.Token,
                    readContent: false,
                    transactionId,
                    unchecked((uint)request.Permissions.NextOwnerMask),
                    0).ConfigureAwait(false);
                var details = await FetchInventoryItemDetailsAsync(item.Id, InventorySource.Personal, linked.Token).ConfigureAwait(false);
                if (details.Item.ParentId != folderId || details.Item.Name != request.Name
                    || details.Item.Description != request.Description || details.AssetId != assetId)
                {
                    throw new AssetUploadException("AssetUploadReadbackMismatch", $"item={item.Id:D}; asset={assetId:D}");
                }

                return new UploadedAsset(item.Id, assetId, request.Kind, expectedCost, details);
            }
            finally
            {
                lock (_legacyUploadGate)
                {
                    _legacyUploads.Remove(key);
                }

                if (servesAsset == true)
                {
                    ForgetServedAsset(assetId, assetType);
                }
            }
        }

        private static (byte AssetType, byte InventoryType) LegacyUploadTypes(AssetUploadKind kind)
        {
            return kind switch
            {
                AssetUploadKind.Texture => (0, 0),
                AssetUploadKind.Sound => (1, 1),
                AssetUploadKind.Animation => (20, 19),
                AssetUploadKind.Snapshot => (0, 15),
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            };
        }

        /// <summary>The session the simulator hashes upload asset ids with: the secure session id, falling back to the session id
        /// for logins that did not return one.</summary>
        private static Guid LegacyAssetSession(LoginData login)
        {
            return login.SecureSession != Guid.Empty ? login.SecureSession : login.Session;
        }

        /// <summary>LLTransactionID::makeAssetID: MD5 of the transaction UUID bytes followed by the secure session UUID bytes.</summary>
        private static Guid MakeLegacyAssetId(Guid transactionId, Guid session)
        {
            Span<byte> input = stackalloc byte[32];
            transactionId.TryWriteBytes(input[..16], bigEndian: true, out _);
            session.TryWriteBytes(input[16..], bigEndian: true, out _);
            Span<byte> digest = stackalloc byte[16];
            System.Security.Cryptography.MD5.HashData(input, digest);
            return new Guid(digest, bigEndian: true);
        }

        /// <summary>Completes a pending legacy upload with the simulator's AssetUploadComplete result.</summary>
        internal void ObserveLegacyAssetUploadComplete(Guid assetId, sbyte assetType, bool success)
        {
            TaskCompletionSource<bool>? completion;
            lock (_legacyUploadGate)
            {
                _legacyUploads.TryGetValue((assetId, assetType), out completion);
            }

            completion?.TrySetResult(success);
        }

        private async Task<(Guid ItemId, Guid AssetId, int UploadPrice)> PostAssetUploadAsync(GridHttp http, byte[] requestBody, ReadOnlyMemory<byte> data, int expectedCost, CancellationToken token)
        {
            string? lastDetail = null;
            for (var attempt = 1; attempt <= MaximumAssetUploadAttempts; attempt++)
            {
                CapabilityResponse issued;
                try
                {
                    issued = await SendCapabilityAsync(AssetUploadCapability, HttpMethod.Post, token, requestBody, LlsdXml.MediaType, null).ConfigureAwait(false);
                }
                catch (GridException error) when (error.Code == GridErrorCode.CapabilityNotGranted)
                {
                    throw new AssetUploadException("AssetUploadCapabilityNotGranted");
                }

                var uploader = ReadAssetUploader(issued);
                CapabilityResponse uploaded;
                try
                {
                    uploaded = await http.PostBinaryAsync(uploader, data, "application/octet-stream", token).ConfigureAwait(false);
                }
                catch (GridException error) when (error.Code == GridErrorCode.HttpFailure && attempt < MaximumAssetUploadAttempts)
                {
                    lastDetail = error.HttpStatus is { } status ? $"HTTP {status}" : error.Code.ToString();
                    await Task.Delay(TimeSpan.FromSeconds(1), _services.Time, token).ConfigureAwait(false);
                    continue;
                }
                catch (GridException error) when (error.Code == GridErrorCode.HttpFailure)
                {
                    lastDetail = error.HttpStatus is { } status ? $"HTTP {status}" : error.Code.ToString();
                    break;
                }

                var result = ReadAssetUploadResult(uploaded);
                if (result.Complete == true)
                {
                    return (result.ItemId, result.AssetId, result.UploadPrice);
                }

                lastDetail = result.Detail;
                if (attempt < MaximumAssetUploadAttempts)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), _services.Time, token).ConfigureAwait(false);
                }
            }

            throw new AssetUploadException("AssetUploadFailed", lastDetail);
        }

        private static Uri ReadAssetUploader(CapabilityResponse issued)
        {
            LlsdXml.Value document;
            try
            {
                document = issued.ReadLlsdXml();
            }
            catch (GridException error)
            {
                throw new AssetUploadException("AssetUploadResponseInvalid", error.Code.ToString());
            }

            // HandleUploadError (llviewerassetupload.cpp:1010): the grid's own words, as message or error.message
            if (document is LlsdXml.Map reply && reply.Entries.ContainsKey("uploader") == false && ReadRefusal(reply) is { } reason)
            {
                throw new AssetUploadException("AssetUploadRefused", reason);
            }

            if (document is not LlsdXml.Map map
                || map.Entries.GetValueOrDefault("uploader") is not LlsdXml.Scalar<string> uploader
                || Uri.TryCreate(uploader.Data, UriKind.Absolute, out var endpoint) == false
                || endpoint.Scheme != Uri.UriSchemeHttps
                || endpoint.UserInfo.Length != 0
                || endpoint.Fragment.Length != 0)
            {
                throw new AssetUploadException("AssetUploadUploaderInvalid");
            }

            return endpoint;
        }

        private static string? ReadRefusal(LlsdXml.Map map)
        {
            foreach (var source in new[] { map, map.Entries.GetValueOrDefault("error") as LlsdXml.Map })
            {
                foreach (var key in new[] { "message", "identifier" })
                {
                    if (source?.Entries.GetValueOrDefault(key) is LlsdXml.Scalar<string> { Data: { Length: > 0 } text })
                    {
                        return text;
                    }
                }
            }

            return map.Entries.GetValueOrDefault("state") is LlsdXml.Scalar<string> { Data: { Length: > 0 } state } ? $"state={state}" : null;
        }

        private static AssetUploadResult ReadAssetUploadResult(CapabilityResponse response)
        {
            LlsdXml.Value document;
            try
            {
                document = response.ReadLlsdXml();
            }
            catch (GridException)
            {
                return AssetUploadResult.Failed("AssetUploadResponseInvalid");
            }

            if (document is not LlsdXml.Map map)
            {
                return AssetUploadResult.Failed("AssetUploadResponseInvalid");
            }

            var state = map.Entries.GetValueOrDefault("state") is LlsdXml.Scalar<string> value ? value.Data : null;
            var message = map.Entries.GetValueOrDefault("message") is LlsdXml.Scalar<string> detail ? detail.Data : null;
            var itemId = ReadUuid(map, "new_inventory_item");
            var assetId = ReadUuid(map, "new_asset");
            if (state != "complete" || itemId == Guid.Empty || assetId == Guid.Empty)
            {
                return AssetUploadResult.Failed(message ?? $"state={state ?? "missing"}");
            }

            var price = map.Entries.GetValueOrDefault("upload_price") switch
            {
                LlsdXml.Scalar<int> number => number.Data,
                _ => 0,
            };
            return new AssetUploadResult(true, itemId, assetId, price, null);
        }

        private static Guid ReadUuid(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<Guid> uuid => uuid.Data,
                LlsdXml.Scalar<string> text when Guid.TryParseExact(text.Data, "D", out var parsed) == true => parsed,
                _ => Guid.Empty,
            };
        }

        private static void ValidateAssetUpload(AssetUploadRequest request)
        {
            var maximum = request.Kind switch
            {
                AssetUploadKind.Texture => MaximumUploadedImageBytes,
                AssetUploadKind.Sound => MaximumUploadedSoundBytes,
                AssetUploadKind.Animation => MaximumUploadedAnimationBytes,
                AssetUploadKind.Snapshot => MaximumUploadedImageBytes,
                _ => throw new ArgumentOutOfRangeException(nameof(request)),
            };
            if (request.Data.IsEmpty == true)
            {
                throw new AssetUploadException("AssetUploadEmpty");
            }

            if (request.Data.Length > maximum)
            {
                throw new AssetUploadException("AssetUploadTooLarge", $"length={request.Data.Length}; maximum={maximum}");
            }

            if (request.Kind is AssetUploadKind.Texture or AssetUploadKind.Snapshot
                && Jpeg2000Image.TryReadDimensions(request.Data.Span, out _, out _) == false)
            {
                throw new AssetUploadException("AssetUploadNotJpeg2000");
            }

            if (request.ExpectedUploadCost is < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(request));
            }
        }

        /// <summary>
        /// Mirrors LLResourceUploadInfo::assignDefaults: strip bytes below the viewer's printable minimum (the
        /// viewer is built with -fsigned-char, so only 0x20..0x7F survive) and replace an empty name or
        /// description with the viewer's placeholders (llviewerassetupload.cpp:284-298). Accents become plain letters first.
        /// </summary>
        private static AssetUploadRequest NormalizeAssetUpload(AssetUploadRequest request)
        {
            var name = StripNonprintable(InventoryNames.Plain(request.Name));
            var description = StripNonprintable(InventoryNames.Plain(request.Description));
            return request with
            {
                Name = name.Length == 0 ? "(No Name)" : name,
                Description = description.Length == 0 ? "(No Description)" : description,
            };
        }

        private static string StripNonprintable(string text)
        {
            if (text.Length == 0)
            {
                return text;
            }

            var bytes = Encoding.UTF8.GetBytes(text);
            var kept = new byte[bytes.Length];
            var count = 0;
            foreach (var value in bytes)
            {
                if (value is >= 0x20 and <= 0x7F)
                {
                    kept[count++] = value;
                }
            }

            return Encoding.ASCII.GetString(kept, 0, count);
        }

        private static int ExpectedUploadCost(AssetUploadRequest request, ViewerBenefits? benefits)
        {
            return request.Kind switch
            {
                AssetUploadKind.Texture or AssetUploadKind.Snapshot => TextureUploadCost(request.Data, benefits),
                AssetUploadKind.Sound => benefits?.SoundUploadCost ?? 0,
                AssetUploadKind.Animation => benefits?.AnimationUploadCost ?? 0,
                _ => 0,
            };
        }

        private static int TextureUploadCost(ReadOnlyMemory<byte> data, ViewerBenefits? benefits)
        {
            const long LargeTextureArea = 1024L * 1024L + 1;
            var baseCost = benefits?.TextureUploadCost ?? 0;
            if (Jpeg2000Image.TryReadDimensions(data.Span, out var width, out var height) == false)
            {
                return baseCost;
            }

            var area = (long)width * height;
            if (area < LargeTextureArea)
            {
                return baseCost;
            }

            // The viewer bills any texture above 1024x1024 at the lowest published large-texture price.
            return benefits is { LargeTextureUploadCosts.Count: > 0 } published ? published.LargeTextureUploadCosts[0] : baseCost;
        }

        private Task<MoneyBalance> GetBalanceForUploadAsync(CancellationToken token)
        {
            return GetMoneyBalanceAsync(() => _events.Subscribe<MoneyBalanceUpdatedEvent>(512), token);
        }

        private Guid DefaultUploadFolder(AssetUploadKind kind)
        {
            var preferredType = kind switch
            {
                AssetUploadKind.Texture => TextureFolderType,
                AssetUploadKind.Sound => SoundFolderType,
                AssetUploadKind.Animation => AnimationFolderType,
                AssetUploadKind.Snapshot => SnapshotFolderType,
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            };
            var match = _login?.Inventory?.Folders.FirstOrDefault(folder => folder.PreferredType == preferredType)
                ?? throw new AssetUploadException("AssetUploadFolderUnavailable");
            return match.Id;
        }

        private static string AssetTypeName(AssetUploadKind kind)
        {
            return kind switch
            {
                AssetUploadKind.Texture => "texture",
                AssetUploadKind.Sound => "sound",
                // llassettype.cpp:90; the inventory type is spelled out, the asset type is not
                AssetUploadKind.Animation => "animatn",
                // The viewer uploads snapshots as AT_TEXTURE with inventory_type "snapshot"
                // (llsnapshotlivepreview.cpp:1060-1074).
                AssetUploadKind.Snapshot => "texture",
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            };
        }

        private static string InventoryTypeName(AssetUploadKind kind)
        {
            return kind switch
            {
                AssetUploadKind.Texture => "texture",
                AssetUploadKind.Sound => "sound",
                AssetUploadKind.Animation => "animation",
                AssetUploadKind.Snapshot => "snapshot",
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            };
        }

        private sealed record AssetUploadResult(bool Complete, Guid ItemId, Guid AssetId, int UploadPrice, string? Detail)
        {
            public static AssetUploadResult Failed(string detail)
            {
                return new AssetUploadResult(false, Guid.Empty, Guid.Empty, 0, detail);
            }
        }
    }
}
