using System.Collections.Concurrent;
using System.Numerics;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>Header row from AvatarClassifiedReply; the viewer fills the classified tabs with these.</summary>
    public sealed record AvatarClassifiedSummary(Guid ClassifiedId, string Name);

    /// <summary>Classified detail from ClassifiedInfoReply.</summary>
    public sealed record AvatarClassified(
        Guid ClassifiedId,
        Guid CreatorId,
        uint CreationDate,
        uint ExpirationDate,
        uint Category,
        string Name,
        string Description,
        Guid ParcelId,
        uint ParentEstate,
        Guid SnapshotId,
        string SimName,
        double PositionX,
        double PositionY,
        double PositionZ,
        string ParcelName,
        byte Flags,
        int PriceForListing);

    /// <summary>Pick detail from PickInfoReply, read through the pickinforequest generic method.</summary>
    public sealed record AvatarPick(
        Guid PickId,
        Guid CreatorId,
        Guid ParcelId,
        string Name,
        string Description,
        Guid SnapshotId,
        string User,
        string OriginalName,
        string SimName,
        double PositionX,
        double PositionY,
        double PositionZ,
        int SortOrder,
        bool Enabled,
        bool TopPick);

    /// <summary>Editable pick fields accepted by PickInfoUpdate, matching the viewer pick save path.</summary>
    public sealed record AvatarPickDraft(string Name, string Description, Guid SnapshotId, double PositionX, double PositionY, double PositionZ, bool Enabled = true, Guid ParcelId = default);

    /// <summary>The ClassifiedInfoUpdate fields the viewer sends; the simulator fills ParcelID and ParentEstate when null.</summary>
    public sealed record ClassifiedDraft(
        uint Category,
        string Name,
        string Description,
        Guid ParcelId,
        Guid SnapshotId,
        double PositionX,
        double PositionY,
        double PositionZ,
        byte Flags,
        int PriceForListing);

    public sealed record AvatarClassifiedsReceivedEvent(Guid TargetId, IReadOnlyList<AvatarClassifiedSummary> Classifieds) : ClientEvent;

    public sealed record AvatarPickReceivedEvent(AvatarPick Pick) : ClientEvent;

    public sealed record AvatarClassifiedReceivedEvent(AvatarClassified Classified) : ClientEvent;

    public sealed class AvatarPropertiesException : Exception
    {
        public AvatarPropertiesException(string code) : base(code)
        {
            Code = code;
        }

        public string Code { get; }
    }

    internal sealed partial class ClientSession
    {
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource<IReadOnlyList<AvatarClassifiedSummary>>> _classifiedsRequests = new();
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource<AvatarPick>> _pickRequests = new();
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource<AvatarClassified>> _classifiedRequests = new();
        private static readonly TimeSpan ClassifiedReadPatience = TimeSpan.FromSeconds(4);
        private static readonly TimeSpan ClassifiedSavePatience = TimeSpan.FromSeconds(30);

        public Task<IReadOnlyList<AvatarClassifiedSummary>> GetAvatarClassifiedsAsync(Guid avatarId, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(avatarId, Guid.Empty);
            return SendClassifiedsRequestAsync(avatarId, token);
        }

        public Task<AvatarPick> GetAvatarPickAsync(Guid creatorId, Guid pickId, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(creatorId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(pickId, Guid.Empty);
            return SendPickInfoRequestAsync(creatorId, pickId, token);
        }

        public Task<AvatarClassified> GetAvatarClassifiedAsync(Guid classifiedId, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(classifiedId, Guid.Empty);
            return SendClassifiedInfoRequestAsync(classifiedId, token);
        }

        /// <summary>Creates or edits a pick through PickInfoUpdate and confirms it with a pickinforequest readback.</summary>
        public async Task<AvatarPick> SaveAvatarPickAsync(Guid? pickId, AvatarPickDraft draft, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(draft);
            ValidatePickDraft(draft);
            var login = _login!;
            var targetPickId = pickId ?? Guid.NewGuid();
            if (pickId is not null)
            {
                ArgumentOutOfRangeException.ThrowIfEqual(pickId.Value, Guid.Empty);
            }

            await Objects.SendAsync(
                MessageId.PickInfoUpdate,
                SimMessages.PickInfoUpdate(
                    login.Agent,
                    login.Session,
                    targetPickId,
                    login.Agent,
                    await ResolvePickParcelIdAsync(pickId, draft, token).ConfigureAwait(false),
                    draft.Name,
                    draft.Description,
                    draft.SnapshotId,
                    draft.PositionX,
                    draft.PositionY,
                    draft.PositionZ,
                    0,
                    draft.Enabled),
                token).ConfigureAwait(false);

            // The dataserver stores the row after the update leaves the simulator, so retry the readback until what was sent appears.
            var deadline = TimeSpan.FromSeconds(6);
            var elapsed = TimeSpan.Zero;
            var interval = TimeSpan.FromMilliseconds(500);
            while (true)
            {
                var read = await SendPickInfoRequestAsync(login.Agent, targetPickId, token).ConfigureAwait(false);
                if (read.Name == draft.Name && read.SnapshotId == draft.SnapshotId && SameText(read.Description, draft.Description) && IsSamePlace(read, draft))
                {
                    return read;
                }

                if (elapsed >= deadline)
                {
                    return read;
                }

                await Task.Delay(interval, _services.Time, token).ConfigureAwait(false);
                elapsed += interval;
            }
        }

        /// <summary>Sends PickDelete and confirms the pick is gone by failing to read it back.</summary>
        public async Task DeleteAvatarPickAsync(Guid pickId, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(pickId, Guid.Empty);
            var login = _login!;
            await Objects.SendAsync(MessageId.PickDelete, SimMessages.PickDelete(login.Agent, login.Session, pickId), token).ConfigureAwait(false);
            try
            {
                await SendPickInfoRequestAsync(login.Agent, pickId, token).ConfigureAwait(false);
            }
            catch (AvatarPropertiesException error) when (error.Code == "AvatarPickInfoTimeout")
            {
                return;
            }

            throw new AvatarPropertiesException("AvatarPickStillReadable");
        }

        /// <summary>
        /// Creates (null id) or edits a classified with ClassifiedInfoUpdate, then reads it back through ClassifiedInfoRequest.
        /// Creating a classified costs L$50 on the live grid, exactly as the viewer's profile panel does
        /// (llavatarpropertiesprocessor.cpp:620-669; llpanelprofileclassifieds.cpp:1303-1339).
        /// </summary>
        public async Task<AvatarClassified> SaveClassifiedAsync(Guid? classifiedId, ClassifiedDraft draft, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(draft);
            if (draft.Name.Contains('\0') == true || draft.Description.Contains('\0') == true)
            {
                throw new ArgumentException("Classified text cannot contain NUL.", nameof(draft));
            }

            var login = _login ?? throw new InvalidOperationException("Saving a classified requires a ready session.");
            var id = classifiedId ?? Guid.NewGuid();
            ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
            await Objects.SendAsync(
                MessageId.ClassifiedInfoUpdate,
                SimMessages.ClassifiedInfoUpdate(
                    login.Agent,
                    login.Session,
                    id,
                    draft.Category,
                    draft.Name,
                    draft.Description,
                    draft.ParcelId,
                    draft.SnapshotId,
                    draft.PositionX,
                    draft.PositionY,
                    draft.PositionZ,
                    draft.Flags,
                    draft.PriceForListing),
                token).ConfigureAwait(false);

            // As with picks, the row is stored after the update leaves the simulator. An ad that is not stored yet gets no
            // reply at all, so a read without an answer is asked again
            var started = _services.Time.GetTimestamp();
            while (true)
            {
                try
                {
                    var read = await SendClassifiedInfoRequestAsync(id, token, ClassifiedReadPatience).ConfigureAwait(false);
                    if (_services.Time.GetElapsedTime(started) >= ClassifiedSavePatience
                        || (read.Name == draft.Name && read.SnapshotId == draft.SnapshotId && SameText(read.Description, draft.Description)))
                    {
                        return read;
                    }
                }
                catch (AvatarPropertiesException error)
                    when (error.Code == "AvatarClassifiedInfoTimeout" && _services.Time.GetElapsedTime(started) < ClassifiedSavePatience)
                {
                }

                await Task.Delay(TimeSpan.FromMilliseconds(500), _services.Time, token).ConfigureAwait(false);
            }
        }

        // The grid stores line ends as one character
        private static bool IsSamePlace(AvatarPick stored, AvatarPickDraft sent) =>
            Math.Abs(stored.PositionX - sent.PositionX) < 1.0
            && Math.Abs(stored.PositionY - sent.PositionY) < 1.0
            && Math.Abs(stored.PositionZ - sent.PositionZ) < 1.0;

        private static bool SameText(string stored, string sent) => stored.TrimEnd() == sent.ReplaceLineEndings("\n").TrimEnd();

        /// <summary>Sends ClassifiedDelete; the dataserver has no direct reply, so completion means queued.</summary>
        public Task DeleteClassifiedAsync(Guid classifiedId, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(classifiedId, Guid.Empty);
            var login = _login ?? throw new InvalidOperationException("Deleting a classified requires a ready session.");
            return Objects.SendAsync(MessageId.ClassifiedDelete, SimMessages.ClassifiedDelete(login.Agent, login.Session, classifiedId), token);
        }

        /// <summary>Reads a classified's click counters through SearchStatRequest.</summary>
        public async Task<ClassifiedStats> GetClassifiedStatsAsync(Guid classifiedId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var stats = await (_services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured."))
                .GetClassifiedStatsAsync(context.Grants, classifiedId, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return stats;
        }

        /// <summary>Reports a classified click through SearchStatTracking.</summary>
        public async Task TrackClassifiedClickAsync(
            string type,
            bool fromSearch,
            Guid classifiedId,
            Guid parcelId,
            (double X, double Y, double Z) destination,
            string regionName,
            CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await (_services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured."))
                .TrackClassifiedClickAsync(context.Grants, type, fromSearch, classifiedId, parcelId, destination, regionName, stop.Token)
                .ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
        }

        private async Task<IReadOnlyList<AvatarClassifiedSummary>> SendClassifiedsRequestAsync(Guid avatarId, CancellationToken token)
        {
            var received = new TaskCompletionSource<IReadOnlyList<AvatarClassifiedSummary>>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_classifiedsRequests.TryAdd(avatarId, received) == false)
            {
                throw new AvatarPropertiesException("AvatarClassifiedsRequestInProgress");
            }

            try
            {
                var login = _login!;
                await SendAvatarPropertiesRequestAsync("avatarclassifiedsrequest", avatarId, token).ConfigureAwait(false);
                return await AwaitAvatarPropertiesReplyAsync(received.Task, "AvatarClassifiedsTimeout", token).ConfigureAwait(false);
            }
            finally
            {
                _classifiedsRequests.TryRemove(avatarId, out _);
            }
        }

        /// <summary>
        /// Editing a pick preserves its stored parcel id: the viewer's pick panel keeps mParcelId from the
        /// pickinforequest readback and sends it back in PickInfoUpdate (llpanelprofilepicks.cpp:690-700,975-990).
        /// </summary>
        private async Task<Guid> ResolvePickParcelIdAsync(Guid? pickId, AvatarPickDraft draft, CancellationToken token)
        {
            if (draft.ParcelId != Guid.Empty)
            {
                return draft.ParcelId;
            }

            if (pickId is not { } existing)
            {
                return await FindParcelIdAsync(draft, token).ConfigureAwait(false);
            }

            try
            {
                return (await SendPickInfoRequestAsync(AgentId, existing, token).ConfigureAwait(false)).ParcelId;
            }
            catch (AvatarPropertiesException)
            {
                return Guid.Empty;
            }
        }

        /// <summary>
        /// The parcel at the new pick's position, asked from the grid. The avatar may have left it while the text was being
        /// written, and the local numbers of parcels repeat in every region.
        /// </summary>
        private async Task<Guid> FindParcelIdAsync(AvatarPickDraft draft, CancellationToken token)
        {
            const double RegionMetres = 256.0;
            var west = Math.Floor(draft.PositionX / RegionMetres) * RegionMetres;
            var south = Math.Floor(draft.PositionY / RegionMetres) * RegionMetres;
            if (west < 0 || south < 0 || west > uint.MaxValue || south > uint.MaxValue)
            {
                return Guid.Empty;
            }

            try
            {
                var handle = ((ulong)west << 32) | (ulong)south;
                var position = new Vector3((float)(draft.PositionX - west), (float)(draft.PositionY - south), (float)draft.PositionZ);
                return await GetRemoteParcelIdAsync(Guid.Empty, handle, position, token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is GridException or InvalidOperationException
                || (exception is OperationCanceledException && token.IsCancellationRequested == false))
            {
                // The pick is worth more than its parcel's name
                return Guid.Empty;
            }
        }

        private async Task<AvatarPick> SendPickInfoRequestAsync(Guid creatorId, Guid pickId, CancellationToken token)
        {
            var received = new TaskCompletionSource<AvatarPick>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_pickRequests.TryAdd(pickId, received) == false)
            {
                throw new AvatarPropertiesException("AvatarPickInfoRequestInProgress");
            }

            try
            {
                await SendAvatarPropertiesRequestAsync("pickinforequest", creatorId, pickId, token).ConfigureAwait(false);
                return await AwaitAvatarPropertiesReplyAsync(received.Task, "AvatarPickInfoTimeout", token).ConfigureAwait(false);
            }
            finally
            {
                _pickRequests.TryRemove(pickId, out _);
            }
        }

        private async Task<AvatarClassified> SendClassifiedInfoRequestAsync(Guid classifiedId, CancellationToken token, TimeSpan? patience = null)
        {
            var received = new TaskCompletionSource<AvatarClassified>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_classifiedRequests.TryAdd(classifiedId, received) == false)
            {
                throw new AvatarPropertiesException("AvatarClassifiedInfoRequestInProgress");
            }

            try
            {
                var login = _login!;
                await Objects.SendAsync(MessageId.ClassifiedInfoRequest, SimMessages.ClassifiedInfoRequest(login.Agent, login.Session, classifiedId), token).ConfigureAwait(false);
                return await AwaitAvatarPropertiesReplyAsync(received.Task, "AvatarClassifiedInfoTimeout", token, patience).ConfigureAwait(false);
            }
            finally
            {
                _classifiedRequests.TryRemove(classifiedId, out _);
            }
        }

        private Task SendAvatarPropertiesRequestAsync(string method, Guid parameter, CancellationToken token)
        {
            return SendAvatarPropertiesRequestAsync(method, parameter, null, token);
        }

        private Task SendAvatarPropertiesRequestAsync(string method, Guid firstParameter, Guid? secondParameter, CancellationToken token)
        {
            var login = _login!;
            var parameters = secondParameter is { } second
                ? new[] { firstParameter.ToString("D"), second.ToString("D") }
                : new[] { firstParameter.ToString("D") };
            return Objects.SendAsync(MessageId.GenericMessage, SimMessages.GenericMessage(login.Agent, login.Session, method, parameters), token);
        }

        private async Task<T> AwaitAvatarPropertiesReplyAsync<T>(Task<T> reply, string timeoutCode, CancellationToken token, TimeSpan? patience = null)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(patience ?? TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
            try
            {
                return await reply.WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
            {
                throw new AvatarPropertiesException(timeoutCode);
            }
        }

        private void ObserveAvatarProperties(Packet packet)
        {
            switch (packet.Message)
            {
                case MessageId.AvatarClassifiedReply
                    when SimMessages.TryReadAvatarClassifiedReply(packet.Body, out _, out var targetId, out var classifieds) == true:
                    var summaries = classifieds.Select(classified => new AvatarClassifiedSummary(classified.ClassifiedId, classified.Name)).ToArray();
                    if (_classifiedsRequests.TryGetValue(targetId, out var classifiedsWaiter) == true)
                    {
                        classifiedsWaiter.TrySetResult(summaries);
                        return;
                    }

                    _events.TryWrite(new AvatarClassifiedsReceivedEvent(targetId, Array.AsReadOnly(summaries)));
                    break;
                case MessageId.PickInfoReply when SimMessages.TryReadPickInfoReply(packet.Body, out var pick) == true:
                    var readPick = new AvatarPick(
                        pick.PickId,
                        pick.CreatorId,
                        pick.ParcelId,
                        pick.Name,
                        pick.Description,
                        pick.SnapshotId,
                        pick.User,
                        pick.OriginalName,
                        pick.SimName,
                        pick.PositionX,
                        pick.PositionY,
                        pick.PositionZ,
                        pick.SortOrder,
                        pick.Enabled,
                        pick.TopPick);
                    if (_pickRequests.TryGetValue(readPick.PickId, out var pickWaiter) == true)
                    {
                        pickWaiter.TrySetResult(readPick);
                        return;
                    }

                    _events.TryWrite(new AvatarPickReceivedEvent(readPick));
                    break;
                case MessageId.ClassifiedInfoReply when SimMessages.TryReadClassifiedInfoReply(packet.Body, out var classifiedInfo) == true:
                    var readClassified = new AvatarClassified(
                        classifiedInfo.ClassifiedId,
                        classifiedInfo.CreatorId,
                        classifiedInfo.CreationDate,
                        classifiedInfo.ExpirationDate,
                        classifiedInfo.Category,
                        classifiedInfo.Name,
                        classifiedInfo.Description,
                        classifiedInfo.ParcelId,
                        classifiedInfo.ParentEstate,
                        classifiedInfo.SnapshotId,
                        classifiedInfo.SimName,
                        classifiedInfo.PositionX,
                        classifiedInfo.PositionY,
                        classifiedInfo.PositionZ,
                        classifiedInfo.ParcelName,
                        classifiedInfo.Flags,
                        classifiedInfo.PriceForListing);
                    if (_classifiedRequests.TryGetValue(readClassified.ClassifiedId, out var classifiedWaiter) == true)
                    {
                        classifiedWaiter.TrySetResult(readClassified);
                        return;
                    }

                    _events.TryWrite(new AvatarClassifiedReceivedEvent(readClassified));
                    break;
            }
        }

        private static void ValidatePickDraft(AvatarPickDraft draft)
        {
            ArgumentNullException.ThrowIfNull(draft.Name);
            ArgumentNullException.ThrowIfNull(draft.Description);
            if (draft.Name.Length == 0)
            {
                throw new AvatarPropertiesException("AvatarPickNameRequired");
            }

            if (System.Text.Encoding.UTF8.GetByteCount(draft.Name) > byte.MaxValue - 1)
            {
                throw new AvatarPropertiesException("AvatarPickNameTooLong");
            }

            if (System.Text.Encoding.UTF8.GetByteCount(draft.Description) > ushort.MaxValue - 1)
            {
                throw new AvatarPropertiesException("AvatarPickDescriptionTooLong");
            }

            if (double.IsFinite(draft.PositionX) == false || double.IsFinite(draft.PositionY) == false || double.IsFinite(draft.PositionZ) == false)
            {
                throw new AvatarPropertiesException("AvatarPickPositionInvalid");
            }
        }
    }
}
