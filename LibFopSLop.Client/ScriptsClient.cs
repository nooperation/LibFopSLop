using System.Text;

namespace LibFopSLop.Client
{
    [Flags]
    public enum ScriptPermissions : uint
    {
        None = 0,
        DebitMoney = 1 << 1,
        TakeControls = 1 << 2,
        RemapControls = 1 << 3,
        TriggerAnimation = 1 << 4,
        Attach = 1 << 5,
        ReleaseOwnership = 1 << 6,
        ChangeLinks = 1 << 7,
        AddRemoveJoints = 1 << 8,
        ChangePermissions = 1 << 9,
        TrackCamera = 1 << 10,
        ControlCamera = 1 << 11,
        Teleport = 1 << 12,
        OverrideAnimations = 1 << 15,
        ForceSit = 1 << 17,
        UseGameControls = 1 << 20,
    }

    public sealed record ScriptPermissionRequest(Guid Id, Guid ObjectId, Guid ItemId, string ObjectName, string OwnerName, ScriptPermissions Requested, Guid ExperienceId, DateTimeOffset ExpiresAt)
    {
        /// <summary>
        /// The region whose circuit delivered the prompt. The viewer replies to the sender host, which can be a
        /// neighbour circuit rather than the region that owns the object.
        /// </summary>
        public ulong SenderRegionHandle { get; init; }

        public override string ToString()
        {
            return nameof(ScriptPermissionRequest);
        }
    }

    /// <summary>
    /// Optional follow-ups the viewer applies after answering a script permission prompt: mute the object, block the
    /// prompting experience, or both. The answer itself is queued first; a follow-up failure is surfaced to the caller.
    /// </summary>
    public sealed record ScriptPermissionAnswerOptions(bool MuteObject = false, bool BlockExperience = false);

    public sealed record ScriptPermissionRequestEvent(ScriptPermissionRequest Request) : ClientEvent;
    public sealed record ScriptPermissionRequestClosedEvent(Guid RequestId, string Code) : ClientEvent;
    public sealed record ScriptPermissionDiagnosticEvent(string Code) : ClientEvent;
    public sealed record ScriptPermissionRevocationRequestedEvent(Guid ObjectId, ScriptPermissions Permissions) : ClientEvent;

    public sealed class ScriptPermissionException : Exception
    {
        public ScriptPermissionException(string code) : base(code)
        {
            Code = code;
        }

        public string Code { get; }
    }

    public sealed class ScriptsClient
    {
        public const ScriptPermissions SupportedPermissions = ScriptPermissions.DebitMoney | ScriptPermissions.TakeControls | ScriptPermissions.RemapControls
            | ScriptPermissions.TriggerAnimation | ScriptPermissions.Attach | ScriptPermissions.ReleaseOwnership | ScriptPermissions.ChangeLinks
            | ScriptPermissions.AddRemoveJoints | ScriptPermissions.ChangePermissions | ScriptPermissions.TrackCamera | ScriptPermissions.ControlCamera
            | ScriptPermissions.Teleport | ScriptPermissions.OverrideAnimations | ScriptPermissions.ForceSit | ScriptPermissions.UseGameControls;

        private readonly SecondLifeClient _client;

        /// <summary>Reads the ScriptDefinitions documents, which the viewer prefers over the legacy LSLSyntax capability.</summary>
        public Task<IReadOnlyDictionary<string, byte[]>> GetDefinitionsAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetScriptDefinitionsAsync(cancellationToken);
        }

        /// <summary>
        /// Reads the region's keyword files the way the viewer does: gated on SimulatorFeatures.LSLSyntaxId, preferring
        /// ScriptDefinitions, and cached per syntax id. Null when the region publishes no syntax id.
        /// </summary>
        public Task<ScriptKeywordFiles?> GetKeywordsAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetScriptKeywordsAsync(cancellationToken);
        }
        /// <summary>Reads the region's LSL keyword document (LSLSyntax capability) with its schema version.</summary>
        public Task<Protocol.Http.LslSyntaxDocument> GetLslSyntaxAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetLslSyntaxAsync(cancellationToken);
        }
        /// <summary>Requests release of this avatar's controls from all scripts. Submission is not release confirmation; observe ScriptControlsChangedEvent.</summary>
        public Task RequestControlReleaseAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().RequestScriptControlReleaseAsync(cancellationToken);
        }

        internal ScriptsClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>Returns an immutable snapshot. Display names are unverified labels, not proof of ownership.</summary>
        public IReadOnlyList<ScriptPermissionRequest> PendingPermissions => _client.GetConnectedSession().PendingScriptPermissions;
        public IReadOnlyList<ScriptDialogRequest> PendingDialogs => _client.GetConnectedSession().PendingScriptDialogs;

        /// <summary>True while any script holds or passes on a control, matching LLAgent::anyControlGrabbed.</summary>
        public bool AnyControlGrabbed => _client.GetConnectedSession().AnyControlGrabbed;

        /// <summary>True when a script holds this control without passing it to the agent, matching LLAgent::isControlGrabbed.</summary>
        public bool IsControlGrabbed(int controlIndex)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(controlIndex);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(controlIndex, 32);
            return _client.GetConnectedSession().IsControlGrabbed(controlIndex);
        }

        /// <summary>
        /// True when a script took the left mouse button for this camera mode (LLAgent::leftButtonGrabbed,
        /// llagent.cpp:3493-3501). A grabbed click is sent as the AgentUpdate button control instead of
        /// reaching the world/UI (llviewerinput.cpp:931-967); the click edge is sent with
        /// <see cref="MovementClient.SetMouseButtonAsync"/>.
        /// </summary>
        public bool LeftButtonGrabbed(bool mouselook)
        {
            return _client.GetConnectedSession().LeftButtonGrabbed(mouselook);
        }

        /// <summary>Queues revocation of this avatar's animation permissions on one object's scripts. Does not stop active animations or prove script readback.</summary>
        public Task RequestPermissionRevocationAsync(
            Guid objectId,
            ScriptPermissions permissions = ScriptPermissions.TriggerAnimation | ScriptPermissions.OverrideAnimations,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ValidateRevocablePermissions(permissions);
            return _client.GetConnectedSession().RequestScriptPermissionRevocationAsync(objectId, permissions, cancellationToken);
        }

        /// <summary>
        /// Queues revocation of this avatar's animation permissions on every script in the current region,
        /// matching the viewer's region-id target. Does not stop active animations or prove script readback.
        /// </summary>
        public Task RequestRegionPermissionRevocationAsync(
            ScriptPermissions permissions = ScriptPermissions.TriggerAnimation | ScriptPermissions.OverrideAnimations,
            CancellationToken cancellationToken = default)
        {
            ValidateRevocablePermissions(permissions);
            return _client.GetConnectedSession().RequestRegionScriptPermissionRevocationAsync(permissions, cancellationToken);
        }

        private static void ValidateRevocablePermissions(ScriptPermissions permissions)
        {
            const ScriptPermissions Revocable = ScriptPermissions.TriggerAnimation | ScriptPermissions.OverrideAnimations;
            if (permissions == ScriptPermissions.None || (permissions & ~Revocable) != ScriptPermissions.None)
            {
                throw new ArgumentOutOfRangeException(nameof(permissions), "The server supports revocation only for animation and animation-override permissions.");
            }
        }

        /// <summary>Replies using the original button index and exact server label. Completion means reply queued, not script-observed chat.</summary>
        public Task ReplyDialogAsync(Guid requestId, int buttonIndex, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(requestId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfNegative(buttonIndex);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(buttonIndex, 11);
            var session = _client.GetConnectedSession();
            if (IsRlvBlockedDialog(session, requestId) == true)
            {
                return DismissBlockedDialogAsync(session, requestId, cancellationToken);
            }

            return session.AnswerScriptDialogAsync(requestId, buttonIndex, null, dismiss: false, cancellationToken);
        }

        /// <summary>Submits a text-box answer, including an empty string. Text is limited to 250 UTF-8 bytes and is never silently truncated.</summary>
        public Task SubmitTextAsync(Guid requestId, string text, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(requestId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(text);
            if (text.Contains('\0') == true)
            {
                throw new ArgumentException("Text-box replies cannot contain null characters.", nameof(text));
            }
            try
            {
                ArgumentOutOfRangeException.ThrowIfGreaterThan(new UTF8Encoding(false, true).GetByteCount(text), 250, nameof(text));
            }
            catch (EncoderFallbackException)
            {
                throw new ArgumentException("Text-box replies must contain valid Unicode.", nameof(text));
            }

            var session = _client.GetConnectedSession();
            if (IsRlvBlockedDialog(session, requestId) == true)
            {
                return DismissBlockedDialogAsync(session, requestId, cancellationToken);
            }

            return session.AnswerScriptDialogAsync(requestId, 0, text, dismiss: false, cancellationToken);
        }

        private bool IsRlvBlockedDialog(ClientSession session, Guid requestId)
        {
            var dialog = session.PendingScriptDialogs.FirstOrDefault(pending => pending.Id == requestId);
            return dialog is not null && _client.Rlv.IsDialogReplyBlocked(dialog) == true;
        }

        /// <summary>The dialog closes with no reply, then the caller hears why, as a refused RLV action.</summary>
        private async Task DismissBlockedDialogAsync(ClientSession session, Guid requestId, CancellationToken cancellationToken)
        {
            await session.AnswerScriptDialogAsync(requestId, 0, null, dismiss: true, cancellationToken).ConfigureAwait(false);
            throw _client.Rlv.Announce(new RlvRestrictedException("sendchat", "Answering this dialog would speak in nearby chat, which is blocked by an RLV restriction."));
        }

        /// <summary>
        /// The viewer's Mute button: adds an OBJECT mute for the dialog's object and sends no ScriptDialogReply.
        /// </summary>
        public Task MuteDialogAsync(Guid requestId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(requestId, Guid.Empty);
            return _client.GetConnectedSession().MuteScriptDialogAsync(requestId, cancellationToken);
        }

        /// <summary>Locally dismisses a pending dialog without sending a reply, matching the viewer's Ignore action.</summary>
        public Task DismissDialogAsync(Guid requestId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(requestId, Guid.Empty);
            return _client.GetConnectedSession().AnswerScriptDialogAsync(requestId, 0, null, dismiss: true, cancellationToken);
        }

        /// <summary>
        /// Makes a dialog that was answered, dismissed or ran out pending again, under a new id. The answer goes to the region
        /// the object is in now, as far as that is known. Whether the script still listens cannot be known.
        /// </summary>
        public Task<ScriptDialogRequest> ReopenDialogAsync(ScriptDialogRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            var session = _client.GetConnectedSession();
            var region = _client.Objects.FindObserved(request.ObjectId)?.RegionHandle ?? request.SenderRegionHandle;
            return session.ReopenScriptDialogAsync(request with { SenderRegionHandle = region }, cancellationToken);
        }

        /// <summary>
        /// The viewer's Mute button on a script question: adds an OBJECT mute for the task and drops every queued
        /// question from the same source.
        /// </summary>
        public Task MuteRequestAsync(Guid requestId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(requestId, Guid.Empty);
            return _client.GetConnectedSession().MuteScriptQuestionAsync(requestId, cancellationToken);
        }

        /// <summary>Explicitly grants a requested subset, or denies with None. Completion means reliable reply queued, not script-confirmed consent.</summary>
        public Task AnswerPermissionsAsync(Guid requestId, ScriptPermissions permissions, CancellationToken cancellationToken = default)
        {
            return AnswerPermissionsAsync(requestId, permissions, new ScriptPermissionAnswerOptions(), cancellationToken);
        }

        /// <summary>
        /// Answers a permission prompt and then applies the viewer's optional Mute/BlockExperience follow-ups. The mute is
        /// written to the grid mute list as an object mute; BlockExperience writes the experience preference "Block".
        /// </summary>
        public async Task AnswerPermissionsAsync(Guid requestId, ScriptPermissions permissions, ScriptPermissionAnswerOptions options, CancellationToken cancellationToken = default)
        {
            if (requestId == Guid.Empty)
            {
                throw new ArgumentException("A pending request ID is required.", nameof(requestId));
            }
            if ((permissions & ~SupportedPermissions) != ScriptPermissions.None)
            {
                throw new ArgumentOutOfRangeException(nameof(permissions), "Only supported ordinary script permissions may be granted.");
            }
            ArgumentNullException.ThrowIfNull(options);
            var request = PendingPermissions.SingleOrDefault(item => item.Id == requestId);
            if (request is not null)
            {
                // RLV never lets a grant include attach under a full attach lock or teleport under @tploc
                permissions &= ~_client.Rlv.BlockedScriptPermissions(request);
            }

            await _client.GetConnectedSession().AnswerScriptPermissionsAsync(requestId, permissions, cancellationToken)
                .ConfigureAwait(false);
            if (options.MuteObject == true || options.BlockExperience == true)
            {
                if (request is null)
                {
                    throw new ScriptPermissionException("ScriptPermissionRequestDetailsUnavailable");
                }
                if (options.MuteObject == true)
                {
                    await _client.Chat.AddServerMuteAsync(request.ObjectId, request.ObjectName, ObjectMuteType.Object, 0, cancellationToken).ConfigureAwait(false);
                }
                if (options.BlockExperience == true && request.ExperienceId != Guid.Empty)
                {
                    await _client.Experiences.SetPreferenceAsync(request.ExperienceId, "Block", cancellationToken)
                        .ConfigureAwait(false);
                }
            }
        }
    }
}
