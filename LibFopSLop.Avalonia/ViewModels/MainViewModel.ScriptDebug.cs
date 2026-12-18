using System.Diagnostics;
using System.Globalization;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Asks the window to show the Script Debug window on an object's tab (<see cref="Guid.Empty"/> = "All").</summary>
    public sealed record ScriptDebugRequest(Guid ObjectId, bool Activate);

    public sealed partial class MainViewModel
    {
        private readonly Dictionary<Guid, WorldScriptErrorIconEntry> _scriptErrorIconEntries = [];
        private IReadOnlyList<WorldScriptErrorIconEntry> _scriptErrorIcons = [];
        private RelayCommand? _showScriptDebugCommand;

        /// <summary>Session-long Script Debug window state.</summary>
        public ScriptDebugViewModel ScriptDebug { get; } = new();

        /// <summary>Objects showing the script error icon; bound to the viewport.</summary>
        public IReadOnlyList<WorldScriptErrorIconEntry> ScriptErrorIcons => _scriptErrorIcons;

        public RelayCommand ShowScriptDebugCommand => _showScriptDebugCommand ??= new RelayCommand(
            () => ScriptDebugRequested?.Invoke(this, new ScriptDebugRequest(Guid.Empty, Activate: true)));

        public event EventHandler<ScriptDebugRequest>? ScriptDebugRequested;

        /// <summary>The viewport's icon click: open the Script Debug window on that object (<c>LLFloaterScriptDebug::show</c>).</summary>
        public void OpenScriptDebugFor(Guid objectId)
        {
            ScriptDebug.Select(objectId);
            ScriptDebugRequested?.Invoke(this, new ScriptDebugRequest(objectId, Activate: true));
        }

        /// <summary>
        /// Routes a debug-channel message (chat type 6) as <c>LLFloaterIMNearbyChatHandler::processChat</c> does
        /// (<c>llfloaterimnearbychathandler.cpp:586-611</c>): dropped unless <c>ShowScriptErrors</c> is on and the agent owns
        /// the source; with the Script Debug location (the default) it goes to that window, with the error icon over the object,
        /// and not to nearby chat. Returns true when the message was consumed here.
        /// </summary>
        private bool HandleScriptDebugChat(NearbyChatEvent chat, Guid ownerId)
        {
            if (chat.Kind != NearbyChatKind.Debug)
            {
                return false;
            }

            var selfId = ScriptDebugSelfId;
            if (_settings.ShowScriptErrors == false || selfId == Guid.Empty || ownerId != selfId)
            {
                DiagnosticsHub.Record("script-debug", "Debug-channel chat dropped.", new
                {
                    sourceId = chat.SourceId,
                    ownerId,
                    reason = _settings.ShowScriptErrors ? "not-owner" : "disabled",
                });
                return true;
            }

            if (_settings.ScriptErrorsInWindow == false)
            {
                DiagnosticsHub.Record("script-debug", "Debug-channel chat kept in nearby chat.", new { sourceId = chat.SourceId });
                return false;
            }

            var senderName = string.IsNullOrWhiteSpace(chat.SenderName) ? "Unnamed object" : chat.SenderName;
            var label = senderName;
            var iconTarget = Guid.Empty;
            if (chat.SourceId != Guid.Empty
                && RenderScene.TryGetObject(chat.SourceId, out var source)
                && source is not null)
            {
                // floater_label = name(x, y, z) with the object's region position; a HUD attachment's icon goes over the
                // agent's own avatar.
                label = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}({1:F0}, {2:F0}, {3:F0})",
                    senderName,
                    chat.Position.X,
                    chat.Position.Y,
                    chat.Position.Z);
                iconTarget = IsHudAttachmentObject(source) ? selfId : chat.SourceId;
            }

            var tab = ScriptDebug.Add(chat.SourceId, senderName, label, chat.Text);
            if (iconTarget != Guid.Empty)
            {
                ShowScriptErrorIcon(iconTarget);
            }

            DiagnosticsHub.Record("script-debug", "Debug-channel chat routed to Script Debug.", new
            {
                sourceId = chat.SourceId,
                label,
                iconTarget,
            });

            // addOutputWindow + LLFloaterReg::showInstance("script_debug_output", ..., false): shown without taking focus.
            ScriptDebugRequested?.Invoke(this, new ScriptDebugRequest(tab.ObjectId, Activate: false));
            return true;
        }

        /// <summary>The agent, or the offline fixture's self avatar when no session is connected.</summary>
        private Guid ScriptDebugSelfId => _selfId != Guid.Empty ? _selfId : RenderScene.CaptureSelfAvatarPresentation().AvatarId;

        /// <summary>
        /// Diagnostics (<c>debugChat</c> action): one debug-channel utterance through the nearby-chat path, owned by the agent
        /// (or the fixture's self avatar) unless another owner is given.
        /// </summary>
        public void InjectDebugChatForDiagnostics(Guid objectId, Guid? ownerId, string senderName, string text)
        {
            var owner = ownerId ?? ScriptDebugSelfId;
            var position = RenderScene.TryGetObject(objectId, out var source) && source is not null ? source.Position : default;
            HandleNearbyChat(new NearbyChatEvent(
                senderName,
                objectId,
                owner,
                ChatSource.Object,
                NearbyChatKind.Debug,
                ChatAudibility.Fully,
                text,
                position));
        }

        private bool IsHudAttachmentObject(WorldSceneObject worldObject)
        {
            var current = worldObject;
            for (var depth = 0; depth < 64; depth++)
            {
                if (current.AttachmentPoint != 0)
                {
                    return current.AttachmentPoint is >= 31 and <= 38;
                }

                if (current.ParentLocalId == 0
                    || RenderScene.TryGetObjectByLocalId(current.ParentLocalId, out var parent) == false
                    || parent is null)
                {
                    return false;
                }

                current = parent;
            }

            return false;
        }

        /// <summary><c>LLViewerObject::setIcon</c>: a live icon restarts its 15 s life; an expired or missing one is created anew.</summary>
        private void ShowScriptErrorIcon(Guid objectId)
        {
            var now = Stopwatch.GetTimestamp();
            List<Guid>? expired = null;
            foreach (var pair in _scriptErrorIconEntries)
            {
                if (Stopwatch.GetElapsedTime(pair.Value.RestartedTimestamp, now).TotalSeconds > WorldScriptErrorIcon.VisibleSeconds)
                {
                    (expired ??= []).Add(pair.Key);
                }
            }

            if (expired is not null)
            {
                foreach (var id in expired)
                {
                    _scriptErrorIconEntries.Remove(id);
                }
            }

            _scriptErrorIconEntries[objectId] = _scriptErrorIconEntries.TryGetValue(objectId, out var existing)
                ? existing with { RestartedTimestamp = now }
                : new WorldScriptErrorIconEntry(objectId, now, now);
            _scriptErrorIcons = [.. _scriptErrorIconEntries.Values];
            OnPropertyChanged(nameof(ScriptErrorIcons));
        }
    }
}
