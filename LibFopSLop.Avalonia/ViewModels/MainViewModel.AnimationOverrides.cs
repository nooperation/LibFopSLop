using System.Diagnostics;
using System.Globalization;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Client.Animations;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// The animation overrider: the user's own stands, walks and sits in place of the built-in ones, without a scripted
    /// attachment. <see cref="AnimationOverrider"/> decides what plays; this feeds it each signalled state of the own avatar
    /// and a tick for the timed changes, keeps the sets in the account's folder and reads sets from the inventory.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private const int AnimationAssetType = 20;

        /// <summary>The inventory folder in which other open viewer forks keep their sets.</summary>
        private const string OverrideFolderName = "#AO";

        private readonly AnimationOverrider _animationOverrider = new();
        private DispatcherTimer? _animationOverrideTimer;
        private string? _animationOverridePath;
        private Task _animationOverrideSave = Task.CompletedTask;

        /// <summary>The sets of this account. Call <see cref="ApplyAnimationOverrideChange"/> after changing one.</summary>
        public AnimationOverrideStore AnimationOverrides { get; private set; } = new();

        /// <summary>Raised on the UI thread when the sets or what plays changed.</summary>
        public event EventHandler? AnimationOverridesChanged;

        /// <summary>What the avatar does, as the overrider sees it.</summary>
        public OverrideState? AnimationOverrideState => _animationOverrider.CurrentState;

        /// <summary>The ids the overrider has started.</summary>
        public IReadOnlyCollection<Guid> AnimationOverridesPlaying => _animationOverrider.Playing;

        /// <summary>The place in a state's list that plays, or -1 while the state is not being replaced.</summary>
        public int AnimationOverridePosition(OverrideState state)
        {
            return _animationOverrider.IsActive(state) ? _animationOverrider.Position(state) : -1;
        }

        private static TimeSpan OverrideClock => Stopwatch.GetElapsedTime(0);

        private async Task LoadAnimationOverridesAsync()
        {
            var path = Path.Combine(ViewerPaths.AccountDirectory(_settings.PathAccountName), AnimationOverrideStore.FileName);
            _animationOverridePath = null;
            try
            {
                var json = await Task.Run(() => File.Exists(path) ? File.ReadAllText(path) : null).ConfigureAwait(true);
                var store = json is null ? new AnimationOverrideStore() : AnimationOverrideStore.Parse(json);
                if (store is null)
                {
                    // Keep the file that could not be read; the next save would replace it
                    await Task.Run(() => File.Copy(path, path + ".bad", overwrite: true)).ConfigureAwait(true);
                    store = new AnimationOverrideStore();
                }

                AnimationOverrides = store;
                _animationOverridePath = path;
                DiagnosticsHub.Record("animation-overrider", "Animation sets loaded.", new { sets = store.Sets.Count, store.Enabled });
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                DiagnosticsHub.Record("animation-overrider", "The animation sets could not be read.", new { error = exception.Message });
                AnimationOverrides = new AnimationOverrideStore();
            }

            RefreshAnimationOverrider();
        }

        /// <summary>Saves the sets and applies them to the avatar.</summary>
        public void ApplyAnimationOverrideChange()
        {
            SaveAnimationOverrides();
            RefreshAnimationOverrider();
        }

        /// <summary>Plays the previous or next animation of what the avatar does now.</summary>
        public bool MoveAnimationOverride(int steps)
        {
            var moved = _animationOverrider.Move(steps, OverrideClock);
            RefreshAnimationOverrider();
            return moved;
        }

        /// <summary>Picks an animation of a state, for now or for the next time the avatar does that.</summary>
        public void PickAnimationOverride(OverrideState state, int position)
        {
            _animationOverrider.MoveTo(state, position, OverrideClock);
            RefreshAnimationOverrider();
        }

        private void RefreshAnimationOverrider()
        {
            _animationOverrider.Set = AnimationOverrides.Enabled ? AnimationOverrides.Current() : null;
            if (_animationOverrider.Set is not null)
            {
                if (_animationOverrideTimer is null)
                {
                    _animationOverrideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                    _animationOverrideTimer.Tick += (_, _) => UpdateAnimationOverrider();
                }

                _animationOverrideTimer.Start();
            }
            else
            {
                _animationOverrideTimer?.Stop();
            }

            UpdateAnimationOverrider();
            AnimationOverridesChanged?.Invoke(this, EventArgs.Empty);
        }

        private void ObserveOwnAnimations(AvatarAnimationState state)
        {
            ObserveHoldingStill(state);
            if (state.AvatarId == _selfId && _animationOverrider.Set is not null)
            {
                UpdateAnimationOverrider();
            }
        }

        /// <summary>Asks the overrider what to start and stop, and sends it.</summary>
        private void UpdateAnimationOverrider()
        {
            if (Client is not { } client || IsConnected == false || (_animationOverrider.Set is null && _animationOverrider.Playing.Count == 0))
            {
                return;
            }

            IReadOnlyList<(Guid Animation, bool Playing)> requests;
            var before = _animationOverrider.CurrentState;
            try
            {
                if (client.Animations.GetObserved() is not { } observed)
                {
                    return;
                }

                requests = _animationOverrider.Update(observed.Animations, OverriderSurroundings(client), OverrideClock);
            }
            catch (InvalidOperationException)
            {
                // The session ended since the check above
                return;
            }

            if (requests.Count > 0)
            {
                _ = SendAnimationOverridesAsync(client, requests);
            }

            if (requests.Count > 0 || before != _animationOverrider.CurrentState)
            {
                AnimationOverridesChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private OverriderSurroundings OverriderSurroundings(SecondLifeClient client)
        {
            // IsSeated is also true on the ground
            var self = client.Objects.FindObserved(SelfId);
            var sitsOnObject = self is { ParentLocalId: not 0 };
            var seatRoot = sitsOnObject && client.Objects.TryGetObservedByLocalId(self!.RegionHandle, self.ParentLocalId, out var seat)
                ? RootOf(client, seat)
                : null;
            var isUnderWater = sitsOnObject == false
                && RenderScene.WaterHeight is { } water
                && client.Avatar.Location is { } location
                && location.Position.Z < water;
            return new OverriderSurroundings(sitsOnObject, isUnderWater, IsMouselook)
            {
                IsPartOfSeat = seatRoot is null ? null : id => client.Objects.FindObserved(id) is { } source && RootOf(client, source)?.Id == seatRoot.Id,
            };
        }

        /// <summary>The root of a linkset; null for the own avatar and what it wears, although a seated avatar is linked to its seat.</summary>
        private WorldObjectSnapshot? RootOf(SecondLifeClient client, WorldObjectSnapshot part)
        {
            var current = part;
            for (var depth = 0; depth < 16 && current.Id != SelfId; depth++)
            {
                if (current.ParentLocalId == 0
                    || client.Objects.TryGetObservedByLocalId(current.RegionHandle, current.ParentLocalId, out var parent) == false)
                {
                    return current;
                }

                current = parent;
            }

            return null;
        }

        private async Task SendAnimationOverridesAsync(SecondLifeClient client, IReadOnlyList<(Guid Animation, bool Playing)> requests)
        {
            try
            {
                await client.Animations.RequestAsync(requests, _sessionLifetime.Token).ConfigureAwait(false);
                DiagnosticsHub.Record("animation-overrider", "Animations requested.", new
                {
                    state = _animationOverrider.CurrentState?.ToString(),
                    requests = requests.Select(static request => new { request.Animation, request.Playing }).ToArray(),
                });
            }
            catch (Exception exception) when (exception is InvalidOperationException or OperationCanceledException or IOException)
            {
                // The overrider repeats a start that the simulator does not show
                DiagnosticsHub.Record("animation-overrider", "The animations could not be requested.", new { error = exception.Message });
            }
        }

        private void ForgetAnimationOverrides()
        {
            _animationOverrideTimer?.Stop();
            _animationOverrider.Forget();
            _animationOverrider.Set = null;
            _animationOverridePath = null;
            AnimationOverrides = new AnimationOverrideStore();
            AnimationOverridesChanged?.Invoke(this, EventArgs.Empty);
        }

        private void SaveAnimationOverrides()
        {
            if (_animationOverridePath is not { } path)
            {
                return;
            }

            var json = AnimationOverrides.Serialize();
            var previous = _animationOverrideSave;
            _animationOverrideSave = Task.Run(async () =>
            {
                await previous.ConfigureAwait(false);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    var temporary = path + ".tmp";
                    await File.WriteAllTextAsync(temporary, json).ConfigureAwait(false);
                    File.Move(temporary, path, overwrite: true);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    DiagnosticsHub.Record("animation-overrider", "The animation sets could not be saved.", new { error = exception.Message });
                }
            });
        }

        /// <summary>
        /// Makes a set from an overrider notecard and the animations in the notecard's folder, and selects it. Returns what
        /// could not be used.
        /// </summary>
        public async Task<IReadOnlyList<string>> ImportAnimationNotecardAsync(InventoryItem notecard)
        {
            var client = Client ?? throw new InvalidOperationException("NotConnected");
            var text = (await client.Inventory.GetNotecardAsync(notecard.Id, _sessionLifetime.Token).ConfigureAwait(true)).Text;
            var contents = await client.Inventory.FetchFolderAsync(notecard.ParentId, cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
            var animations = new Dictionary<string, OverrideAnimation>(StringComparer.Ordinal);
            foreach (var (_, animation) in AnimationsOf(contents))
            {
                animations.TryAdd(animation.Name, animation);
            }

            var result = AnimationOverrideImport.ReadNotecard(notecard.Name, text, animations.GetValueOrDefault);
            return AcceptImportedSet(result.Set, result.Problems);
        }

        /// <summary>The sets another viewer keeps in the inventory, by folder.</summary>
        public IReadOnlyList<InventoryFolder> AnimationOverrideFolders()
        {
            if (Client?.Inventory.GetSkeleton()?.Folders is not { } folders)
            {
                return [];
            }

            var roots = folders.Where(static folder => folder.Name == OverrideFolderName).Select(static folder => folder.Id).ToHashSet();
            return [.. folders.Where(folder => roots.Contains(folder.ParentId)).OrderBy(static folder => folder.Name, StringComparer.CurrentCultureIgnoreCase)];
        }

        /// <summary>Copies a set that another viewer keeps in the inventory, and selects it. The folders stay as they are.</summary>
        public async Task<IReadOnlyList<string>> ImportAnimationFolderAsync(InventoryFolder folder)
        {
            var client = Client ?? throw new InvalidOperationException("NotConnected");
            var set = AnimationOverrideImport.ReadSetFolderName(folder.Name);
            var problems = new List<string>();
            var contents = await client.Inventory.FetchFolderAsync(folder.Id, cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
            foreach (var stateFolder in contents.Folders.Where(child => child.ParentId == folder.Id))
            {
                if (AnimationOverrideImport.ReadStateFolderName(stateFolder.Name) is not { } read)
                {
                    problems.Add($"There is no state called \"{stateFolder.Name}\".");
                    continue;
                }

                var target = set.For(read.State);
                target.CycleSeconds = read.CycleSeconds;
                target.Random = read.Random;
                target.Steps.AddRange(await ReadOverrideStepsAsync(client, stateFolder, problems).ConfigureAwait(true));
            }

            return AcceptImportedSet(set, problems);
        }

        private async Task<IEnumerable<OverrideStep>> ReadOverrideStepsAsync(SecondLifeClient client, InventoryFolder stateFolder, List<string> problems)
        {
            var contents = await client.Inventory.FetchFolderAsync(stateFolder.Id, cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
            var steps = AnimationsOf(contents).Select(static entry => (entry.Order, Step: new OverrideStep(entry.Animation))).ToList();
            foreach (var group in contents.Folders.Where(child => child.ParentId == stateFolder.Id))
            {
                var (order, isTrack) = AnimationOverrideImport.ReadGroupFolderName(group.Name);
                if (isTrack)
                {
                    problems.Add($"The track \"{group.Name.Split(':')[0]}\" of {stateFolder.Name.Split(':')[0]} was left out.");
                    continue;
                }

                var members = await client.Inventory.FetchFolderAsync(group.Id, cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                var animations = AnimationsOf(members).OrderBy(static entry => entry.Order).Select(static entry => entry.Animation).ToArray();
                if (animations.Length > 0)
                {
                    steps.Add((order ?? int.MaxValue, new OverrideStep(animations)));
                }
            }

            return steps.OrderBy(static entry => entry.Order).Select(static entry => entry.Step);
        }

        /// <summary>The animations of a folder, links included. A link's description holds its place in the list.</summary>
        internal static IEnumerable<(int Order, OverrideAnimation Animation)> AnimationsOf(InventoryContents contents)
        {
            var items = contents.Items.Select(static item => (Order: int.MaxValue, Item: item));
            var links = contents.Links
                .Where(static link => link.IsFolderLink == false && link.Item is not null)
                .Select(static link => (
                    Order: int.TryParse(link.Description, NumberStyles.Integer, CultureInfo.InvariantCulture, out var order) ? order : int.MaxValue,
                    Item: link.Item!));
            return items.Concat(links)
                .Where(static entry => entry.Item.AssetType == AnimationAssetType && entry.Item.AssetId is { } id && id != Guid.Empty)
                .Select(static entry => (entry.Order, new OverrideAnimation(entry.Item.Name, entry.Item.AssetId!.Value, entry.Item.Id)));
        }

        private IReadOnlyList<string> AcceptImportedSet(AnimationOverrideSet set, IReadOnlyList<string> problems)
        {
            if (set.AnimationCount == 0)
            {
                return [.. problems, "No animations were found, so no set was made."];
            }

            AnimationOverrides.Add(set);
            DiagnosticsHub.Record("animation-overrider", "Animation set imported.", new { set.Name, animations = set.AnimationCount, problems });
            ApplyAnimationOverrideChange();
            return problems;
        }
    }
}
