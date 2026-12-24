using LibFopSLop.Rlv;

namespace LibFopSLop.Client
{
    /// <summary>A script permission request RLV answered without asking (<c>@acceptpermission</c>, <c>@denypermission</c>).</summary>
    public sealed record RlvScriptPermissionAnswer(ScriptPermissionRequest Request, ScriptPermissions Granted, bool OwnedByOthers);

    public sealed partial class RlvClient
    {
        private const ScriptPermissions AutoAnswered = ScriptPermissions.TakeControls | ScriptPermissions.Attach;

        /// <summary>Raised after a permission request was answered without a dialog; the reference tells the user when the object is not theirs.</summary>
        public event Action<RlvScriptPermissionAnswer>? ScriptPermissionAnswered;

        /// <summary>
        /// Permissions RLV removes from a request: attach while no attachment point may take a new attachment, teleport
        /// under <c>@tploc</c> (RlvUtil::filterScriptQuestions), and attach and take-controls under
        /// <c>@denypermission</c>. A grant never includes them, so a dialog for the rest of a request cannot grant them.
        /// </summary>
        public ScriptPermissions BlockedScriptPermissions(ScriptPermissionRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (IsEnforcing == false)
            {
                return ScriptPermissions.None;
            }

            var blocked = ScriptPermissions.None;
            if ((request.Requested & ScriptPermissions.Attach) != 0
                && Enum.GetValues<RlvAttachmentPoint>().Where(point => point != RlvAttachmentPoint.Default).Any(Permissions.CanAttachToPoint) == false)
            {
                blocked |= ScriptPermissions.Attach;
            }

            if ((request.Requested & ScriptPermissions.Teleport) != 0 && Permissions.CanTpLoc() == false)
            {
                blocked |= ScriptPermissions.Teleport;
            }

            if (Permissions.IsAutoDenyPermissions() == true)
            {
                blocked |= request.Requested & AutoAnswered;
            }

            return blocked;
        }

        /// <summary>
        /// What RLV grants for a request without asking, or null when the user must still be asked. Under
        /// <c>@acceptpermission</c> take-controls is granted, and attach too from an object the wearer owns that is not
        /// worn; a request that has nothing left to ask, and no experience, is answered with what RLV allows
        /// (llviewermessage.cpp process_script_question). Under <c>@denypermission</c> attach and take-controls are
        /// refused instead.
        /// </summary>
        public ScriptPermissions? AutomaticScriptPermissionAnswer(ScriptPermissionRequest request, out bool ownedByOthers)
        {
            ArgumentNullException.ThrowIfNull(request);
            ownedByOthers = false;
            if (IsEnforcing == false)
            {
                return null;
            }

            // Under @denypermission the blocked set already holds attach and take-controls
            var allowed = request.Requested & ~BlockedScriptPermissions(request);
            var toAsk = allowed;
            if (Permissions.IsAutoDenyPermissions() == false && Permissions.IsAutoAcceptPermissions() == true
                && _client.GetActiveSessionOrNull() is { } session
                && session.Objects.TryGetObserved(request.ObjectId, out var source) == true)
            {
                // permYouOwner() reads the object's own flags, which every update carries; ObjectProperties is only
                // fetched on selection. isAttachment() is true on anyone's avatar (llviewermessage.cpp:7607)
                var ownedByWearer = (source.Flags & ObjectFlags.OwnedByYou) != 0;
                var root = GetRoot(session, source);
                var attachment = root.ParentLocalId != 0
                    || (root.AttachmentState is { } state && AttachmentStateCodec.IsAttachment(state) == true);
                toAsk &= ownedByWearer == true && attachment == false ? ~AutoAnswered : ~ScriptPermissions.TakeControls;
                ownedByOthers = ownedByWearer == false;
            }

            if (toAsk != ScriptPermissions.None || request.ExperienceId != Guid.Empty)
            {
                return null;
            }

            return allowed;
        }

        private async Task PumpScriptPermissionsAsync(CancellationToken token)
        {
            while (token.IsCancellationRequested == false)
            {
                try
                {
                    using var subscription = _client.Subscribe<ScriptPermissionRequestEvent>(64).BufferOnOverflow();
                    await foreach (var permission in subscription.ReadAllAsync(token).ConfigureAwait(false))
                    {
                        if (AutomaticScriptPermissionAnswer(permission.Request, out var ownedByOthers) is not { } granted)
                        {
                            continue;
                        }

                        await RunForcedAsync(() => _client.Scripts.AnswerPermissionsAsync(permission.Request.Id, granted, token)).ConfigureAwait(false);
                        ScriptPermissionAnswered?.Invoke(new RlvScriptPermissionAnswer(permission.Request, granted, ownedByOthers));
                    }

                    return;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    ActionFailed?.Invoke("permission", exception);
                    await DelayQuietlyAsync(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
                }
            }
        }
    }
}
