using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>A non-self avatar's AvatarAppearance: texture list, visual params, hover height and attached items.</summary>
    public sealed record AvatarAppearanceReceivedEvent(Guid AvatarId, SimSelfAppearance Appearance) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private static readonly TimeSpan s_outfitWait = TimeSpan.FromSeconds(25);
        private bool _supportsServerBake;
        private bool _waitingForOutfitAvatar;
        private TimeSpan _outfitDeadline;
        private int _latestSelfAppearance = -1;
        private int? _acceptedOutfitVersion;

        private void InitializeOutfit()
        {
            if (_regionContext is null && _services.CapabilitiesHttp is not null)
            {
                // The region's capabilities are still on their way; their arrival calls this again
                return;
            }

            if (_supportsServerBake == false
                || _regionContext is not { } context
                || context.Grants.Contains(AgentInventoryCapability) == false
                || context.Grants.Contains("UpdateAvatarAppearance") == false)
            {
                _events.TryWrite(new OutfitInitializationEvent(OutfitInitializationStage.Unavailable));
                return;
            }

            _waitingForOutfitAvatar = true;
            _outfitDeadline = Now + s_outfitWait;
            StartOutfitIfAvatarObserved();
        }

        private void StartOutfitIfAvatarObserved()
        {
            if (_waitingForOutfitAvatar == false || _avatarLocalId == 0 || _closing || _regionContext is not { } context)
            {
                return;
            }

            _waitingForOutfitAvatar = false;
            _ = Task.Run(() => BakeCurrentOutfitAsync(context));
        }

        private async Task BakeCurrentOutfitAsync(RegionContext context)
        {
            try
            {
                await _outfitEditGate.WaitAsync(context.Token).ConfigureAwait(false);
                try
                {
                    await BakeInitialOutfitAsync(context).ConfigureAwait(false);
                }
                finally
                {
                    _outfitEditGate.Release();
                }
            }
            catch (OperationCanceledException) when (context.Token.IsCancellationRequested)
            {
            }
        }

        private async Task BakeInitialOutfitAsync(RegionContext context)
        {
            int? version = null;
            OutfitInitializationEvent result;
            try
            {
                var outfit = await FetchCurrentOutfitAsync(context.Token).ConfigureAwait(false);
                version = outfit.Folder.Version!.Value;
                await WearCurrentOutfitAttachmentsAsync(outfit.Links, context.Token).ConfigureAwait(false);
                var bake = await RequestOutfitBakeAsync(version.Value, context.Token).ConfigureAwait(false);
                result = new OutfitInitializationEvent(bake.Stage, bake.Version, Message: bake.Error);
            }
            catch (GridException error)
            {
                var stage = version is null ? OutfitInitializationStage.CurrentOutfitFetchFailed : OutfitInitializationStage.BakeFailed;
                result = new OutfitInitializationEvent(stage, version, error.Code);
            }

            WriteInbox(new OutfitBaked(context, result));
        }

        /// <summary>
        /// The Current Outfit Folder records worn attachments as object links; the viewer rezzes each one with
        /// RezMultipleAttachmentsFromInv during login/outfit load (llappearancemgr.cpp:1569-1578). Without this
        /// pass, hair, flexi skirts, shoes and other attachment-only items never exist in the region.
        /// </summary>
        private async Task WearCurrentOutfitAttachmentsAsync(IReadOnlyList<InventoryLink> links, CancellationToken token)
        {
            foreach (var link in links)
            {
                if (link.IsFolderLink == true
                    || link.Item is not { } item
                    || item.AssetType != InventoryAis.Object
                    || item.InventoryType != InventoryAis.Object)
                {
                    continue;
                }

                try
                {
                    // Restore at the saved point without replacing another COF attachment at that point.
                    // Mesh bodies commonly share avatar center with clothing and other body parts.
                    await AttachInventoryObjectAsync(link.TargetId, AttachmentAddFlag, token).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is GridException or ObjectException or InvalidOperationException)
                {
                    // One broken attachment must not stop the rest of the outfit or the bake.
                }
            }
        }

        private const int MaximumBakeRetries = 5;
        private int _lastRequestedOutfitVersion = -1;

        /// <summary>
        /// Posts the bake request and applies the viewer's stale-version recovery: request avatar textures, wait
        /// 2^n-1 seconds and retry with the server's expected COF version up to five times
        /// (llappearancemgr.cpp:3899-4014).
        /// </summary>
        private async Task<(OutfitInitializationStage Stage, int Version, string? Error)> RequestOutfitBakeAsync(int version, CancellationToken token)
        {
            var current = version;
            for (var retry = 0; ; retry++)
            {
                if (current <= _latestSelfAppearance || _lastRequestedOutfitVersion >= current)
                {
                    // Already received or still in flight for this COF version; the viewer does not re-post.
                    return (OutfitInitializationStage.AlreadyCurrent, current, null);
                }

                _lastRequestedOutfitVersion = current;
                var body = InventoryBody("cof_version", new LlsdXml.Scalar<int>(current));
                var response = await SendCapabilityAsync("UpdateAvatarAppearance", HttpMethod.Post, token, body, LlsdXml.MediaType, null).ConfigureAwait(false);
                var data = InventoryAis.Map(response.ReadLlsdXml());
                var errorText = InventoryAis.Field(data, "error") is LlsdXml.Scalar<string> text ? text.Data : null;
                switch (InventoryAis.Field(data, "success"))
                {
                    case LlsdXml.Scalar<bool> { Data: true }:
                        return (OutfitInitializationStage.BakeAccepted, current, null);
                    case LlsdXml.Scalar<bool> when InventoryAis.Number(data, "expected") is { } expected:
                        await SendAvatarPropertiesRequestAsync("avatartexturesrequest", AgentId, token).ConfigureAwait(false);
                        if (retry >= MaximumBakeRetries)
                        {
                            return (OutfitInitializationStage.VersionMismatch, current, errorText);
                        }

                        await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, retry + 1) - 1), _services.Time, token).ConfigureAwait(false);
                        current = expected;
                        continue;
                    case LlsdXml.Scalar<bool>:
                        return (OutfitInitializationStage.BakeRejected, current, errorText);
                    default:
                        throw InventoryAis.Invalid();
                }
            }
        }

        /// <summary>Latest accepted self appearance; null until the simulator sends one for this agent.</summary>
        public SelfAppearance? SelfAppearanceSnapshot { get; private set; }

        private void ObserveAvatarAppearance(Packet packet, Guid agent)
        {
            if (SimMessages.TryReadAvatarAppearance(packet.Body, out var avatar, out var parsed) == false)
            {
                return;
            }

            if (avatar != agent)
            {
                // The viewer applies peer appearance to every known avatar; expose it without owning their bake state.
                _events.TryWrite(new AvatarAppearanceReceivedEvent(avatar, parsed));
                return;
            }

            var appearance = parsed;
            if (appearance.CofVersion <= _latestSelfAppearance)
            {
                return;
            }

            _latestSelfAppearance = appearance.CofVersion;
            SelfAppearanceSnapshot = ToSelfAppearance(appearance);
            _events.TryWrite(new SelfAppearanceReceivedEvent(SelfAppearanceSnapshot));
            CheckOutfitConfirmation();
        }

        private static SelfAppearance ToSelfAppearance(SimSelfAppearance appearance)
        {
            var attachments = new AvatarAttachment[appearance.Attachments.Count];
            for (var i = 0; i < attachments.Length; i++)
            {
                attachments[i] = new AvatarAttachment(appearance.Attachments[i].ItemId, appearance.Attachments[i].AttachmentPoint);
            }

            return new SelfAppearance(appearance.AppearanceVersion, appearance.CofVersion, appearance.Flags, appearance.HoverHeight, Array.AsReadOnly(attachments))
            {
                TextureEntry = appearance.TextureEntry,
                VisualParameters = appearance.VisualParameters,
            };
        }

        private void HandleOutfitBake(OutfitBaked input)
        {
            if (_closing || input.Context != _regionContext)
            {
                return;
            }

            _events.TryWrite(input.Result);
            if (input.Result.Stage == OutfitInitializationStage.BakeAccepted)
            {
                _acceptedOutfitVersion = input.Result.CofVersion;
                _outfitDeadline = Now + s_outfitWait;
                CheckOutfitConfirmation();
            }
        }

        private void CheckOutfitConfirmation()
        {
            if (_acceptedOutfitVersion == _latestSelfAppearance)
            {
                _events.TryWrite(new OutfitInitializationEvent(OutfitInitializationStage.SimulatorConfirmed, _acceptedOutfitVersion));
                _acceptedOutfitVersion = null;
            }
        }

        private void TickOutfit(TimeSpan now)
        {
            if (_closing || now < _outfitDeadline)
            {
                return;
            }

            if (_waitingForOutfitAvatar)
            {
                _waitingForOutfitAvatar = false;
                _events.TryWrite(new OutfitInitializationEvent(OutfitInitializationStage.AvatarNotObserved));
            }
            if (_acceptedOutfitVersion is { } version)
            {
                _acceptedOutfitVersion = null;
                _events.TryWrite(new OutfitInitializationEvent(OutfitInitializationStage.SimulatorConfirmationTimedOut, version));
            }
        }

        private sealed record OutfitBaked(RegionContext Context, OutfitInitializationEvent Result) : Input;
    }
}
