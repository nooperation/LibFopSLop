using System.Diagnostics;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    /// <summary>One gesture currently active through the Current Outfit Folder, with its parsed step list.</summary>
    public sealed record ActiveGesture(
        Guid ItemId,
        Guid AssetId,
        string Name,
        string Trigger,
        string ReplaceText,
        byte Key,
        uint Mask,
        IReadOnlyList<GestureStep> Steps)
    {
        public override string ToString()
        {
            return Name;
        }
    }

    /// <summary>
    /// The result of matching an outgoing chat line against active gesture triggers. <see cref="Text"/> is
    /// the official revised line (the matched token replaced by the gesture's replace text, or dropped when
    /// the replace text is empty); the caller sends it and starts <see cref="Gesture"/>.
    /// </summary>
    public sealed record GestureTriggerMatch(bool Found, string Text, ActiveGesture? Gesture);

    /// <summary>One row of the nearby-chat gesture autocomplete list: the trigger to insert and the gesture's name.</summary>
    public readonly record struct GestureAutocompleteRow(string Trigger, string Name);

    public sealed record GestureStartedEvent(Guid ItemId, string Name, bool FromKeyPress) : ClientEvent;
    public sealed record GestureFinishedEvent(Guid ItemId, string Name, string? ErrorCode) : ClientEvent;

    /// <summary>
    /// LLGestureMgr: load the gestures linked into the Current Outfit Folder, match their chat triggers and
    /// function keys, and play their step lists (llgesturemgr.cpp:534-620,631-722,841-1120).
    /// Gestures are client-side input; playing one sends animations, one-shot sounds and nearby chat.
    /// </summary>
    public sealed class GestureClient
    {
        private const int GestureAssetType = 21;
        private const int MaximumActiveGestures = 512;
        /// <summary>KEY_NONE (indra_constants.h:153): 0xFF marks a gesture with no key binding.</summary>
        public const byte NoKey = 0xFF;

        // llmultigesture.h: ANIM_FLAG_STOP 0x01; WAIT_FLAG_TIME 0x01, WAIT_FLAG_ALL_ANIM 0x02,
        // WAIT_FLAG_KEY_RELEASE 0x04.
        /// <summary>An animation step that stops the animation instead of starting it.</summary>
        public const uint AnimFlagStop = 0x01;

        /// <summary>A wait step that waits for its number of seconds.</summary>
        public const uint WaitFlagTime = 0x01;

        /// <summary>A wait step that waits until the animations started so far have ended.</summary>
        public const uint WaitFlagAllAnimations = 0x02;

        /// <summary>A wait step that waits until the key that started the gesture is let go.</summary>
        public const uint WaitFlagKeyRelease = 0x04;

        // llgesturemgr.cpp:60-63.
        private static readonly TimeSpan AnimationPollInterval = TimeSpan.FromMilliseconds(100);
        private static readonly TimeSpan EndPollInterval = TimeSpan.FromMilliseconds(500);
        private static readonly TimeSpan MaximumAnimationWait = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan MaximumKeyReleaseWait = TimeSpan.FromSeconds(600);

        private readonly SecondLifeClient _client;
        private readonly SemaphoreSlim _loadGate = new(1, 1);
        private readonly object _gate = new();
        private readonly List<Playback> _playbacks = [];
        private ActiveGesture[] _active = [];

        // Parsed gestures by item id, so a refresh after one activation re-downloads only the new gesture (each load
        // is an item read plus an asset download, serialized with notecards: ~1 s apiece). Saves drop their entry.
        private readonly Dictionary<Guid, ActiveGesture> _parsed = [];
        // Ids of the outfit's links to gestures seen in this session; only used while _loadGate is held.
        private readonly HashSet<Guid> _outfitLinks = [];
        private bool _loaded;
        private volatile bool _loading;

        internal GestureClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>The gestures loaded from the Current Outfit Folder; a stable snapshot per refresh.</summary>
        public IReadOnlyList<ActiveGesture> Active
        {
            get
            {
                lock (_gate)
                {
                    return _active;
                }
            }
        }

        /// <summary>True once a refresh has completed (even when the avatar has no active gestures).</summary>
        public bool IsLoaded
        {
            get
            {
                lock (_gate)
                {
                    return _loaded;
                }
            }
        }

        public bool IsLoading => _loading;

        /// <summary>True when the last refresh lacked something because of a passing trouble; another one asks only for that.</summary>
        public bool IsIncomplete { get; private set; }

        /// <summary>True while one of this gesture's playbacks is running.</summary>
        public bool IsPlaying(Guid itemId)
        {
            lock (_gate)
            {
                return _playbacks.Any(playback => playback.Gesture.ItemId == itemId);
            }
        }

        /// <summary>
        /// Loads the active gesture set: the gestures the login response listed plus gesture links in the
        /// Current Outfit Folder (a gesture activated later appears there). Each asset is fetched and parsed
        /// independently; a failing item is skipped so one broken gesture cannot hide the rest. Returns the
        /// number of active gestures.
        /// </summary>
        public async Task<int> RefreshActiveAsync(CancellationToken cancellationToken = default)
        {
            await _loadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                _loading = true;
                var itemIds = new HashSet<Guid>();
                var isIncomplete = false;
                try
                {
                    var contents = await _client.Appearance.FetchCurrentOutfitAsync(cancellationToken).ConfigureAwait(false);
                    foreach (var link in contents.Links)
                    {
                        if (link.IsFolderLink == false && link.Item?.AssetType == GestureAssetType)
                        {
                            itemIds.Add(link.TargetId);
                            _outfitLinks.Add(link.Id);
                        }
                    }
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    // The login list still lets the session play its gestures when AIS is unavailable.
                    isIncomplete = IsPassing(error);
                    itemIds.UnionWith(Active.Select(static gesture => gesture.ItemId));
                    _client.GetConnectedSession().PublishGestureEvent(new GestureLoadFailedEvent(Guid.Empty, error.GetType().Name, isIncomplete));
                }

                // The login reply names a gesture by its item or by a link to it (activateGestureWithAsset takes the
                // linked item, llgesturemgr.cpp:255). What a link of the outfit means was read above, also when it is gone by now.
                foreach (var loginGesture in _client.Appearance.GetLoginActiveGestures())
                {
                    if (loginGesture.AssetId != Guid.Empty && _outfitLinks.Contains(loginGesture.ItemId) == false)
                    {
                        itemIds.Add(loginGesture.ItemId);
                    }
                }

                var loaded = new List<ActiveGesture>();
                var waiting = new Queue<Guid>(itemIds);
                while (waiting.TryDequeue(out var itemId))
                {
                    if (loaded.Count >= MaximumActiveGestures)
                    {
                        break;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        loaded.Add(await LoadOneAsync(itemId, cancellationToken).ConfigureAwait(false));
                    }
                    catch (InventoryLinkException link) when (link.TargetId != Guid.Empty)
                    {
                        if (itemIds.Add(link.TargetId))
                        {
                            waiting.Enqueue(link.TargetId);
                        }
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        isIncomplete |= IsPassing(error);
                        _client.GetConnectedSession().PublishGestureEvent(new GestureLoadFailedEvent(itemId, error switch
                        {
                            GridException grid => grid.Code.ToString(),
                            InvalidOperationException => error.Message,
                            _ => error.GetType().Name,
                        }, IsPassing(error)));
                    }
                }

                lock (_gate)
                {
                    _active = loaded.ToArray();
                    _loaded = true;
                    IsIncomplete = isIncomplete;
                }

                return loaded.Count;
            }
            finally
            {
                _loading = false;
                _loadGate.Release();
            }
        }

        private static bool IsPassing(Exception error) => error is GridException { IsPassing: true } or HttpRequestException;

        /// <summary>
        /// Loads one gesture that was just activated and adds it to <see cref="Active"/> without reloading the rest, so
        /// it can play at once (<c>LLGestureMgr::setGestureLoadedCallback</c> → <c>playGesture</c>, as the inventory's
        /// Play does for an inactive gesture). A later <see cref="RefreshActiveAsync"/> settles the full set.
        /// </summary>
        public async Task<ActiveGesture> LoadActivatedAsync(Guid itemId, CancellationToken cancellationToken = default)
        {
            var gesture = await LoadOneAsync(itemId, cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                // A new array: readers hold Active as a stable snapshot.
                var index = Array.FindIndex(_active, active => active.ItemId == itemId);
                if (index >= 0)
                {
                    var copy = (ActiveGesture[])_active.Clone();
                    copy[index] = gesture;
                    _active = copy;
                }
                else
                {
                    _active = [.. _active, gesture];
                }
            }

            return gesture;
        }

        /// <summary>The parsed copy of a gesture this client has loaded, or null (for the session's similar-gesture check).</summary>
        internal Protocol.GestureFile? FindParsed(Guid itemId)
        {
            lock (_gate)
            {
                return _parsed.TryGetValue(itemId, out var gesture)
                    ? new Protocol.GestureFile(gesture.Key, gesture.Mask, gesture.Trigger, gesture.ReplaceText, gesture.Steps)
                    : null;
            }
        }

        /// <summary>A new login, perhaps of another account: parsed copies may predate edits made elsewhere, so they are read again.</summary>
        internal void ResetForSession()
        {
            lock (_gate)
            {
                _parsed.Clear();
                _active = [];
                _loaded = false;
                IsIncomplete = false;
            }
        }

        /// <summary>Takes a gesture that was just deactivated out of <see cref="Active"/>, so it no longer plays.</summary>
        public void ForgetActive(Guid itemId)
        {
            lock (_gate)
            {
                if (Array.Exists(_active, active => active.ItemId == itemId) == true)
                {
                    _active = Array.FindAll(_active, active => active.ItemId != itemId);
                }
            }
        }

        /// <summary>Drops a gesture's parsed copy (its asset is being replaced).</summary>
        public void Forget(Guid itemId)
        {
            lock (_gate)
            {
                _parsed.Remove(itemId);
            }
        }

        private async Task<ActiveGesture> LoadOneAsync(Guid itemId, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                if (_parsed.TryGetValue(itemId, out var cached))
                {
                    return cached;
                }
            }

            var (item, assetId, gesture) = await _client.Inventory.GetGestureItemAsync(itemId, cancellationToken).ConfigureAwait(false);
            var active = new ActiveGesture(
                itemId,
                assetId,
                item.Name,
                gesture.Trigger,
                gesture.ReplaceText,
                gesture.Key,
                gesture.Mask,
                gesture.Steps);
            lock (_gate)
            {
                _parsed[itemId] = active;
            }

            return active;
        }

        /// <summary>Loads the active set once; later calls return the cached set.</summary>
        public async Task EnsureLoadedAsync(CancellationToken cancellationToken = default)
        {
            if (IsLoaded)
            {
                return;
            }

            await RefreshActiveAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// LLGestureMgr::triggerAndReviseString (llgesturemgr.cpp:631-722): the first space-delimited token
        /// matching an active trigger fires one matching gesture (chosen randomly) and is replaced by its
        /// replace text — or removed when the replace text is empty. Matching is case-insensitive.
        /// </summary>
        public GestureTriggerMatch MatchTrigger(string text)
        {
            return MatchTrigger(Active, text);
        }

        /// <summary>The official cap on autocomplete rows (MAX_GESTURE_AUTOCOMPLETE_ROWS, llfloaterimnearbychat.cpp:83).</summary>
        public const int MaxAutocompleteRows = 50;

        /// <summary>
        /// buildGestureAutocompleteRows (llfloaterimnearbychat.cpp:87-140): for a chat line that starts with '/', has at
        /// least one character after it and no space or tab, fills <paramref name="rows"/> with the active gestures whose
        /// '/' trigger starts with the line (case-insensitive). Rows are unique by trigger (the first gesture wins) and sorted
        /// by trigger; at most <see cref="MaxAutocompleteRows"/> are kept, and <paramref name="total"/> counts every match.
        /// Returns false when the line does not qualify or nothing matches. Allocation-free apart from growing the list.
        /// </summary>
        public static bool BuildAutocompleteRows(
            IReadOnlyList<ActiveGesture> active,
            ReadOnlySpan<char> line,
            List<GestureAutocompleteRow> rows,
            out int total)
        {
            ArgumentNullException.ThrowIfNull(active);
            ArgumentNullException.ThrowIfNull(rows);
            rows.Clear();
            total = 0;
            if (line.Length < 2 || line[0] != '/' || line.IndexOfAny(' ', '\t') >= 0)
            {
                return false;
            }

            for (var i = 0; i < active.Count; i++)
            {
                var gesture = active[i];
                var trigger = gesture.Trigger;
                if (trigger.Length == 0 || trigger[0] != '/' || trigger.AsSpan().StartsWith(line, StringComparison.OrdinalIgnoreCase) == false)
                {
                    continue;
                }

                var duplicate = false;
                for (var j = 0; j < rows.Count; j++)
                {
                    if (string.Equals(rows[j].Trigger, trigger, StringComparison.Ordinal))
                    {
                        duplicate = true;
                        break;
                    }
                }

                if (duplicate == false)
                {
                    rows.Add(new GestureAutocompleteRow(trigger, gesture.Name));
                }
            }

            total = rows.Count;
            if (total == 0)
            {
                return false;
            }

            // std::map<std::string, ...> orders by byte comparison.
            rows.Sort(static (left, right) => string.CompareOrdinal(left.Trigger, right.Trigger));
            if (rows.Count > MaxAutocompleteRows)
            {
                rows.RemoveRange(MaxAutocompleteRows, rows.Count - MaxAutocompleteRows);
            }

            return true;
        }

        /// <summary>The pure trigger-token revision, exposed for tests and agents without a session.</summary>
        public static GestureTriggerMatch MatchTrigger(IReadOnlyList<ActiveGesture> active, string text)
        {
            ArgumentNullException.ThrowIfNull(active);
            ArgumentNullException.ThrowIfNull(text);
            if (active.Count == 0 || text.Length == 0)
            {
                return new GestureTriggerMatch(false, text, null);
            }

            var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (var index = 0; index < tokens.Length; index++)
            {
                List<ActiveGesture>? matches = null;
                foreach (var gesture in active)
                {
                    if (gesture.Trigger.Length > 0 && string.Equals(gesture.Trigger, tokens[index], StringComparison.OrdinalIgnoreCase))
                    {
                        (matches ??= []).Add(gesture);
                    }
                }

                if (matches is null)
                {
                    continue;
                }

                var chosen = matches[Random.Shared.Next(matches.Count)];
                var revised = new System.Text.StringBuilder(text.Length);
                var firstToken = true;
                for (var tokenIndex = 0; tokenIndex < tokens.Length; tokenIndex++)
                {
                    var output = tokenIndex == index
                        ? chosen.ReplaceText.Length == 0
                            ? null
                            : string.Equals(chosen.ReplaceText, tokens[tokenIndex], StringComparison.OrdinalIgnoreCase)
                                ? tokens[tokenIndex]
                                : chosen.ReplaceText
                        : tokens[tokenIndex];
                    if (output is null)
                    {
                        continue;
                    }

                    if (firstToken == false)
                    {
                        revised.Append(' ');
                    }

                    revised.Append(output);
                    firstToken = false;
                }

                return new GestureTriggerMatch(true, revised.ToString(), chosen);
            }

            return new GestureTriggerMatch(false, text, null);
        }

        /// <summary>
        /// LLGestureMgr::triggerGesture (llgesturemgr.cpp:724-757): one active gesture whose stored key and
        /// modifier mask match, excluding gestures already waiting for that key's release. The caller
        /// starts the returned gesture with <see cref="PlayAsync"/>.
        /// </summary>
        public ActiveGesture? MatchKey(byte key, uint mask)
        {
            lock (_gate)
            {
                return MatchKey(Active, key, mask, gesture => _playbacks.Any(playback => ReferenceEquals(playback.Gesture, gesture) && playback.WaitingKeyRelease));
            }
        }

        /// <summary>The pure key match, exposed for tests and agents without a session.</summary>
        public static ActiveGesture? MatchKey(
            IReadOnlyList<ActiveGesture> active,
            byte key,
            uint mask,
            Func<ActiveGesture, bool>? isWaitingForKeyRelease = null)
        {
            ArgumentNullException.ThrowIfNull(active);
            // KEY_NONE is 0xFF, which no physical key produces; a stored no-key gesture never matches.
            if (key == 0 || key == NoKey)
            {
                return null;
            }

            List<ActiveGesture>? matches = null;
            foreach (var gesture in active)
            {
                if (gesture.Key == NoKey || gesture.Key != key || gesture.Mask != mask)
                {
                    continue;
                }

                if (isWaitingForKeyRelease?.Invoke(gesture) == true)
                {
                    continue;
                }

                (matches ??= []).Add(gesture);
            }

            return matches is null ? null : matches[Random.Shared.Next(matches.Count)];
        }

        /// <summary>
        /// LLGestureMgr::triggerGestureRelease (llgesturemgr.cpp:759-780): unblocks every playing gesture
        /// waiting for this key's release. The official also tracks this on non-playing gestures; only the
        /// waiting playbacks matter here.
        /// </summary>
        public void NotifyKeyReleased(byte key, uint mask)
        {
            lock (_gate)
            {
                foreach (var playback in _playbacks)
                {
                    if (playback.Gesture.Key == key && playback.Gesture.Mask == mask)
                    {
                        playback.KeyReleased = true;
                    }
                }
            }
        }

        /// <summary>
        /// <c>LLGestureMgr::stopGesture</c> (llgesturemgr.cpp:1378-1415): ends every playback of this gesture and stops the
        /// animations it started. False when it was not playing.
        /// </summary>
        public bool Stop(Guid itemId)
        {
            Playback[] stopping;
            lock (_gate)
            {
                stopping = _playbacks.Where(playback => playback.Gesture.ItemId == itemId).ToArray();
            }

            foreach (var playback in stopping)
            {
                playback.Stop();
            }

            return stopping.Length > 0;
        }

        /// <summary>
        /// Plays one gesture's steps in order (LLGestureMgr::playGesture/stepGesture/runStep,
        /// llgesturemgr.cpp:534-620,841-1120). Animation and sound steps queue their packets and continue;
        /// wait steps delay, wait for the key release when the gesture was key-triggered, or wait until the
        /// requested animations have started and stopped (capped at 30 s like the official). After the last step the gesture
        /// counts as playing until its animations end (mWaitingAtEnd), so <see cref="Stop"/> also ends a looping dance.
        /// </summary>
        public async Task PlayAsync(ActiveGesture gesture, bool fromKeyPress = false, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(gesture);
            _client.Rlv.DemandPlayGesture();
            using var playback = new Playback(gesture, fromKeyPress, cancellationToken);
            lock (_gate)
            {
                _playbacks.Add(playback);
            }

            var session = _client.GetConnectedSession();
            session.PublishGestureEvent(new GestureStartedEvent(gesture.ItemId, gesture.Name, fromKeyPress));
            string? errorCode = null;
            try
            {
                await RunStepsAsync(playback, playback.Token).ConfigureAwait(false);
                await WaitForAnimationsAsync(playback, atEnd: true, playback.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (playback.IsStopped && cancellationToken.IsCancellationRequested == false)
            {
                foreach (var animationId in playback.Requested.Concat(playback.Playing).Distinct())
                {
                    await session.SendAnimationRequestAsync(animationId, false, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                errorCode = "Canceled";
                throw;
            }
            catch (Exception error)
            {
                errorCode = error.GetType().Name;
                throw;
            }
            finally
            {
                lock (_gate)
                {
                    _playbacks.Remove(playback);
                }

                session.PublishGestureEvent(new GestureFinishedEvent(gesture.ItemId, gesture.Name, errorCode));
            }
        }

        private async Task RunStepsAsync(Playback playback, CancellationToken cancellationToken)
        {
            var requestedAnimations = playback.Requested;
            var playingAnimations = playback.Playing;
            var keyReleaseWaitUsed = false;
            foreach (var step in playback.Gesture.Steps)
            {
                cancellationToken.ThrowIfCancellationRequested();
                switch (step)
                {
                    case GestureAnimationStep animation:
                        if (animation.AnimationAssetId == Guid.Empty)
                        {
                            continue;
                        }

                        var stop = (animation.Flags & AnimFlagStop) != 0;
                        if (stop == false)
                        {
                            // Before the send, so that Stop ends it even when it comes in between.
                            requestedAnimations.Add(animation.AnimationAssetId);
                        }

                        await _client.GetConnectedSession()
                            .SendAnimationRequestAsync(animation.AnimationAssetId, stop == false, cancellationToken)
                            .ConfigureAwait(false);
                        if (stop)
                        {
                            requestedAnimations.Remove(animation.AnimationAssetId);
                            playingAnimations.Remove(animation.AnimationAssetId);
                        }

                        break;
                    case GestureSoundStep sound:
                        if (sound.SoundAssetId != Guid.Empty)
                        {
                            await _client.Sounds.TriggerAsync(sound.SoundAssetId, 1f, cancellationToken).ConfigureAwait(false);
                        }

                        break;
                    case GestureChatStep chat:
                        // "/5 open" is for the objects that listen on that channel (sendChatFromViewer, llfloaterimnearbychat.cpp)
                        var words = _client.Chat.StripChannel(chat.ChatText, out var channel);
                        if (string.IsNullOrWhiteSpace(words) == false)
                        {
                            await _client.Chat.SendNearbyAsync(words, NearbyChatKind.Normal, channel, cancellationToken).ConfigureAwait(false);
                        }

                        break;
                    case GestureWaitStep wait:
                        if (playback.FromKeyPress && keyReleaseWaitUsed == false && (wait.Flags & WaitFlagKeyRelease) != 0)
                        {
                            keyReleaseWaitUsed = true;
                            await WaitForKeyReleaseAsync(playback, cancellationToken).ConfigureAwait(false);
                        }
                        else if ((wait.Flags & WaitFlagTime) != 0)
                        {
                            if (float.IsFinite(wait.WaitSeconds) && wait.WaitSeconds > 0f)
                            {
                                await Task.Delay(TimeSpan.FromSeconds(MathF.Min(wait.WaitSeconds, 3600f)), cancellationToken).ConfigureAwait(false);
                            }
                        }
                        else if ((wait.Flags & WaitFlagAllAnimations) != 0)
                        {
                            await WaitForAnimationsAsync(playback, atEnd: false, cancellationToken).ConfigureAwait(false);
                        }

                        break;
                }
            }
        }

        private async Task WaitForKeyReleaseAsync(Playback playback, CancellationToken cancellationToken)
        {
            playback.KeyReleased = false;
            playback.WaitingKeyRelease = true;
            try
            {
                var timer = Stopwatch.StartNew();
                while (playback.KeyReleased == false && timer.Elapsed < MaximumKeyReleaseWait)
                {
                    await Task.Delay(AnimationPollInterval, cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                playback.WaitingKeyRelease = false;
            }
        }

        /// <summary>
        /// WAIT_FLAG_ALL_ANIM: wait until each requested animation has appeared in the simulator's signaled
        /// self set and then left it, mirroring LLGestureMgr::stepGesture's requested/playing sets. At the end of the gesture
        /// the wait has no limit, except for animations the simulator never started: the official viewer waits for those
        /// forever.
        /// </summary>
        private async Task WaitForAnimationsAsync(Playback playback, bool atEnd, CancellationToken cancellationToken)
        {
            var requested = playback.Requested;
            var playing = playback.Playing;
            var timer = Stopwatch.StartNew();
            while (requested.Count > 0 || playing.Count > 0)
            {
                if (timer.Elapsed > MaximumAnimationWait)
                {
                    if (atEnd == false)
                    {
                        return;
                    }

                    requested.Clear();
                }

                var observed = _client.Animations.GetObserved();
                if (observed is not null)
                {
                    var current = new HashSet<Guid>(observed.Animations.Select(animation => animation.Id));
                    foreach (var id in requested.ToArray())
                    {
                        if (current.Contains(id))
                        {
                            requested.Remove(id);
                            playing.Add(id);
                        }
                    }

                    playing.RemoveWhere(id => current.Contains(id) == false);
                }

                await Task.Delay(atEnd ? EndPollInterval : AnimationPollInterval, cancellationToken).ConfigureAwait(false);
            }
        }

        private sealed class Playback(ActiveGesture gesture, bool fromKeyPress, CancellationToken cancellationToken) : IDisposable
        {
            private readonly CancellationTokenSource _stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            private readonly object _stopGate = new();
            private bool _disposed;

            public CancellationToken Token => _stopping.Token;
            public bool IsStopped { get; private set; }

            // Animations asked for but not seen yet, and those the simulator plays. Only the playback itself uses them.
            public HashSet<Guid> Requested { get; } = [];
            public HashSet<Guid> Playing { get; } = [];

            public ActiveGesture Gesture { get; } = gesture;
            public bool FromKeyPress { get; } = fromKeyPress;
            public volatile bool WaitingKeyRelease;
            public volatile bool KeyReleased;

            public void Stop()
            {
                lock (_stopGate)
                {
                    if (_disposed == false)
                    {
                        IsStopped = true;
                        _stopping.Cancel();
                    }
                }
            }

            public void Dispose()
            {
                lock (_stopGate)
                {
                    _disposed = true;
                    _stopping.Dispose();
                }
            }
        }
    }

    /// <summary>An active gesture item whose asset could not be downloaded or parsed during refresh.</summary>
    /// <param name="IsPassing">The network or the server was in trouble; <see cref="GestureClient.RefreshActiveAsync"/> may find it later.</param>
    public sealed record GestureLoadFailedEvent(Guid ItemId, string ErrorCode, bool IsPassing = false) : ClientEvent;
}
