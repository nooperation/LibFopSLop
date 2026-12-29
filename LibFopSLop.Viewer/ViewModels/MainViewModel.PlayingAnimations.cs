using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Client.Animations;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>An animation the simulator says the own avatar plays. <paramref name="SourceId"/> is empty when no object started it.</summary>
    public sealed record PlayingAnimation(Guid AnimationId, string Name, Guid SourceId, string Source)
    {
        public string AccessibleName => $"{Name}, {Source}";
    }

    /// <summary>What plays on the own avatar and which object started it.</summary>
    public sealed partial class MainViewModel
    {
        private readonly Dictionary<Guid, string?> _wornItemNames = [];

        public IReadOnlyList<PlayingAnimation> ListPlayingAnimations()
        {
            if (_session.Client is not { } client || client.Animations.GetObserved() is not { } state)
            {
                return [];
            }

            return state.Animations
                .Select(signal =>
                {
                    var name = BuiltInAnimations.NameOf(signal.Id) is { } known
                        ? $"{known.Replace('_', ' ')} (built in)"
                        : $"Animation {signal.Id.ToString()[..8]}";
                    var source = signal.SourceObjectId ?? Guid.Empty;
                    return new PlayingAnimation(signal.Id, name, source == _selfId ? Guid.Empty : source, DescribeAnimationSource(client, signal, source));
                })
                .OrderBy(static playing => playing.SourceId == Guid.Empty)
                .ThenBy(static playing => playing.Source, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
        }

        private string DescribeAnimationSource(SecondLifeClient client, AvatarAnimationSignal signal, Guid source)
        {
            if (source == Guid.Empty || source == _selfId)
            {
                return AnimationOverridesPlaying.Contains(signal.Id) ? "started by your animation overrider" : "started by you or the viewer";
            }

            // Asking the simulator gave no name for a worn object when tried; the inventory knows the item
            if (client.Objects.FindObserved(source) is { AttachmentItemId: var item } && item != Guid.Empty)
            {
                return WornItemName(client, item) is { Length: > 0 } worn ? $"started by {worn} (worn)" : "started by something you wear";
            }

            RequestHoverFamily(source);
            var name = _hoverFamilyCache.TryGetValue(source, out var family) ? family.Name : ResolveObjectDisplayName(source);
            return string.IsNullOrWhiteSpace(name) ? "started by an object without a known name" : $"started by {name}";
        }

        private string? WornItemName(SecondLifeClient client, Guid itemId)
        {
            if (InventoryCache.TryGetItem(itemId, out var cached))
            {
                return cached.Name;
            }

            if (_wornItemNames.TryAdd(itemId, null))
            {
                _ = FetchWornItemNameAsync(client, itemId);
            }

            return _wornItemNames[itemId];
        }

        private async Task FetchWornItemNameAsync(SecondLifeClient client, Guid itemId)
        {
            try
            {
                var details = await client.Inventory.FetchItemDetailsAsync(itemId, InventorySource.Personal, _sessionLifetime.Token).ConfigureAwait(true);
                _wornItemNames[itemId] = details.Item.Name;
            }
            catch (Exception exception)
            {
                // Such as a temporary attachment, which has no item
                DiagnosticsHub.Record("playing-animations", "No name for a worn item.", new { itemId, error = exception.Message });
            }
        }

        /// <summary>Asks the simulator to stop one animation. A script or the overrider may start it again.</summary>
        public async Task<string> StopPlayingAnimationAsync(PlayingAnimation playing)
        {
            if (_session.Client is not { } client)
            {
                return "Sign in first.";
            }

            try
            {
                await client.Animations.StopAsync(playing.AnimationId, _sessionLifetime.Token).ConfigureAwait(true);
                DiagnosticsHub.Record("playing-animations", "Animation stopped.", new { playing.AnimationId, playing.Name });
                return $"Stopped {playing.Name}.";
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return $"Could not stop {playing.Name}: {ErrorText.Describe(exception)}";
            }
        }
    }
}
