using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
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
                if (outfit.Links.Any(link => link.IsFolderLink == false) == false)
                {
                    result = new OutfitInitializationEvent(OutfitInitializationStage.CurrentOutfitEmpty, version);
                }
                else
                {
                    var stage = await RequestOutfitBakeAsync(version.Value, context.Token).ConfigureAwait(false);
                    result = new OutfitInitializationEvent(stage, version);
                }
            }
            catch (GridException error)
            {
                var stage = version is null ? OutfitInitializationStage.CurrentOutfitFetchFailed : OutfitInitializationStage.BakeFailed;
                result = new OutfitInitializationEvent(stage, version, error.Code);
            }

            _inbox.Writer.TryWrite(new OutfitBaked(context, result));
        }

        private async Task<OutfitInitializationStage> RequestOutfitBakeAsync(int version, CancellationToken token)
        {
            var body = InventoryBody("cof_version", new LlsdXml.Scalar<int>(version));
            var response = await SendCapabilityAsync("UpdateAvatarAppearance", HttpMethod.Post, token, body, LlsdXml.MediaType, null).ConfigureAwait(false);
            var data = InventoryAis.Map(response.ReadLlsdXml());
            return InventoryAis.Field(data, "success") switch
            {
                LlsdXml.Scalar<bool> { Data: true } => OutfitInitializationStage.BakeAccepted,
                LlsdXml.Scalar<bool> when InventoryAis.Number(data, "expected") is not null => OutfitInitializationStage.VersionMismatch,
                LlsdXml.Scalar<bool> => OutfitInitializationStage.BakeRejected,
                _ => throw InventoryAis.Invalid(),
            };
        }

        /// <summary>Latest accepted self appearance; null until the simulator sends one for this agent.</summary>
        public SelfAppearance? SelfAppearanceSnapshot { get; private set; }

        private void ObserveSelfAppearance(Packet packet, Guid agent)
        {
            if (SimMessages.TryReadSelfAppearance(packet.Body, agent, out var appearance) == false
                || appearance.CofVersion <= _latestSelfAppearance)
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

            return new SelfAppearance(appearance.AppearanceVersion, appearance.CofVersion, appearance.Flags,
                appearance.HoverHeight, Array.AsReadOnly(attachments));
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
