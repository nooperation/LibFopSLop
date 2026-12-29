using LibFopSLop.Avalonia.Input;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Gesture input and playback (LLGestureMgr): the chat-token trigger with its replacement text, the
    /// stored function-key triggers, and the Gestures diagnostic commands. The library loads the active
    /// set from the login gesture list and the Current Outfit Folder.
    /// </summary>
    public sealed partial class MainViewModel
    {
        /// <summary>When to ask again for active gestures that the servers could not give.</summary>
        private static readonly TimeSpan[] s_gestureRounds = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(10)];

        // The first round with a passing trouble is not worth a message: the next one mostly finds them
        private bool _tellsPassingGestureTroubles;

        /// <summary>Starts loading the active gestures; called once at each sign-in.</summary>
        internal void BeginGesturePrefetch()
        {
            _tellsPassingGestureTroubles = false;
            if (_session.Client is { } client)
            {
                _ = PrefetchGesturesAsync(client, _sessionLifetime.Token);
            }
        }

        private async Task PrefetchGesturesAsync(SecondLifeClient client, CancellationToken token)
        {
            try
            {
                var count = await client.Gestures.RefreshActiveAsync(token).ConfigureAwait(true);
                DiagnosticsHub.Record("gesture", "Active gestures loaded.", new { count });
                foreach (var wait in s_gestureRounds)
                {
                    if (client.Gestures.IsIncomplete == false)
                    {
                        break;
                    }

                    await Task.Delay(wait, token).ConfigureAwait(true);
                    _tellsPassingGestureTroubles = wait == s_gestureRounds[0];
                    count = await client.Gestures.RefreshActiveAsync(token).ConfigureAwait(true);
                    DiagnosticsHub.Record("gesture", "Missing gestures asked for again.", new { count, client.Gestures.IsIncomplete });
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception error)
            {
                DiagnosticsHub.Record("gesture", "Gesture prefetch failed.", new { code = error.GetType().Name });
            }
        }

        /// <summary>The loaded active gestures for chat autocomplete, or null before the first load.</summary>
        public IReadOnlyList<ActiveGesture>? ActiveGesturesForCompletion =>
            _session.Client?.Gestures is { IsLoaded: true } gestures ? gestures.Active : null;

        /// <summary>Reloads the active gesture set for the diagnostics endpoint and the chat commands.</summary>
        public async Task<int> RefreshGesturesAsync()
        {
            var client = _session.Client;
            if (client is null)
            {
                return 0;
            }

            try
            {
                var count = await client.Gestures.RefreshActiveAsync(_sessionLifetime.Token).ConfigureAwait(true);
                DiagnosticsHub.Record("gesture", "Active gestures refreshed.", new { count });
                return count;
            }
            catch (OperationCanceledException)
            {
                return 0;
            }
            catch (Exception error)
            {
                DiagnosticsHub.Record("gesture", "Gesture refresh failed.", new { code = error.GetType().Name });
                return 0;
            }
        }

        /// <summary>
        /// LLGestureMgr::triggerGesture: a key press matching an active gesture's stored key and mask plays
        /// it and is consumed by the input handler. Returns true when a gesture claimed the key.
        /// </summary>
        public bool TriggerGestureKey(byte key, uint mask)
        {
            var client = _session.Client;
            if (client is null || client.Gestures.MatchKey(key, mask) is not { } gesture)
            {
                return false;
            }

            DiagnosticsHub.Record("gesture", "Gesture key triggered.", new
            {
                itemId = gesture.ItemId,
                gesture.Name,
                key,
                mask,
            });
            _ = PlayGestureAsync(client, gesture, fromKeyPress: true);
            return true;
        }

        /// <summary>LLGestureMgr::triggerGestureRelease: unblocks a gesture waiting for its key release.</summary>
        public void ReleaseGestureKey(byte key, uint mask)
        {
            _session.Client?.Gestures.NotifyKeyReleased(key, mask);
        }

        /// <summary>
        /// Applies LLGestureMgr::triggerAndReviseString to an outgoing nearby chat line: the first token
        /// matching an already-loaded active trigger starts that gesture and is replaced by its
        /// replacement text (or removed). The official runs this before chat-command handling
        /// (llfloaterimnearbychat.cpp:694-712); gestures whose assets have not loaded yet simply do not
        /// match (llgesturemgr.cpp:631-675), so chat is never delayed by the background prefetch.
        /// </summary>
        public GestureTriggerMatch ApplyGestureTrigger(string text)
        {
            var client = _session.Client;
            if (client is null || text.Length == 0 || client.Gestures.IsLoaded == false)
            {
                return new GestureTriggerMatch(false, text, null);
            }

            var match = client.Gestures.MatchTrigger(text);
            if (match.Found == false || match.Gesture is not { } gesture)
            {
                return match;
            }

            DiagnosticsHub.Record("gesture", "Gesture chat trigger fired.", new
            {
                itemId = gesture.ItemId,
                gesture.Name,
                revised = match.Text,
            });
            _ = PlayGestureAsync(client, gesture, fromKeyPress: false);
            return match;
        }

        /// <summary>Starts one active gesture; playback failures are recorded, not shown as chat errors.</summary>
        public void StartGesture(ActiveGesture gesture, bool fromKeyPress = false)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            DiagnosticsHub.Record("gesture", "Gesture started.", new
            {
                itemId = gesture.ItemId,
                gesture.Name,
                fromKeyPress,
            });
            _ = PlayGestureAsync(client, gesture, fromKeyPress);
        }

        private async Task PlayGestureAsync(SecondLifeClient client, ActiveGesture gesture, bool fromKeyPress)
        {
            try
            {
                await client.Gestures.PlayAsync(gesture, fromKeyPress, _sessionLifetime.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception error)
            {
                DiagnosticsHub.Record("gesture", "Gesture playback failed.", new
                {
                    itemId = gesture.ItemId,
                    gesture.Name,
                    code = error.GetType().Name,
                });
            }
        }

        /// <summary>Resolves a gesture selector: item UUID, 1-based list index, item name, then trigger.</summary>
        public static ActiveGesture? ResolveActiveGesture(SecondLifeClient client, string selector)
        {
            ArgumentNullException.ThrowIfNull(client);
            ArgumentNullException.ThrowIfNull(selector);
            var active = client.Gestures.Active;
            if (Guid.TryParse(selector, out var itemId))
            {
                return active.FirstOrDefault(gesture => gesture.ItemId == itemId);
            }

            if (int.TryParse(selector, out var index) && index >= 1 && index <= active.Count)
            {
                return active[index - 1];
            }

            return active.FirstOrDefault(gesture => string.Equals(gesture.Name, selector, StringComparison.OrdinalIgnoreCase))
                ?? active.FirstOrDefault(gesture => string.Equals(gesture.Trigger, selector, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Formats a stored gesture key/mask for the transcript and diagnostics.</summary>
        public static string DescribeGestureKey(byte key, uint mask)
        {
            // KEY_NONE is stored as 0xFF in gesture assets (indra_constants.h:153).
            if (key is 0 or GestureClient.NoKey)
            {
                return "no key";
            }

            var name = key switch
            {
                >= 0xA1 and <= 0xAC => $"F{key - 0xA0}",
                >= 0x30 and <= 0x39 => ((char)key).ToString(),
                >= 0x41 and <= 0x5A => ((char)key).ToString(),
                _ => $"0x{key:X2}",
            };
            if (mask == 0)
            {
                return name;
            }

            var chord = new List<string>(3);
            if ((mask & GestureKeyboard.MaskControl) != 0)
            {
                chord.Add("Ctrl");
            }

            if ((mask & GestureKeyboard.MaskAlt) != 0)
            {
                chord.Add("Alt");
            }

            if ((mask & GestureKeyboard.MaskShift) != 0)
            {
                chord.Add("Shift");
            }

            chord.Add(name);
            return string.Join('+', chord);
        }
    }
}
