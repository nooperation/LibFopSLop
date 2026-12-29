using System.Net.Sockets;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.EditorLink
{
    /// <summary>
    /// What is open in Visual Studio Code: objects shared from their contents window and scripts of the script editor
    /// (LLScriptEditorWSServer and LLPublishedObjectMgr). It listens only while something is shared, and a connected program
    /// reaches nothing else. Runs on the UI thread but for what <see cref="EditorLinkServer"/> calls.
    /// </summary>
    internal sealed partial class EditorLinkService : IEditorLinkHost
    {
        private const int MostParts = 256;
        private const int ReadsAtOnce = 4;

        private readonly MainViewModel _owner;
        private readonly Dictionary<Guid, Shared> _shared = [];
        private readonly Dictionary<string, SharedScript> _scripts = new(StringComparer.OrdinalIgnoreCase);
        private readonly EditorLinkRuntime _runtime = new();
        private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(600) };
        private readonly DispatcherTimer _runtimeDue = new() { Interval = TimeSpan.FromMilliseconds(300) };
        private EditorLinkServer? _server;
        private ScriptKeywordFiles? _syntax;
        private volatile SessionFacts _facts = new(Guid.Empty, string.Empty, Guid.Empty);
        private bool _isRefreshing;

        public EditorLinkService(MainViewModel owner)
        {
            _owner = owner;
            _refresh.Tick += async (_, _) => await RefreshAsync().ConfigureAwait(true);
            _runtimeDue.Tick += (_, _) => SendDueRuntime();
        }

        /// <summary>Something was shared or taken back, or a program came or went.</summary>
        public event EventHandler? Changed;

        /// <summary>The other program saved an item of an object: the object, the item and its new text.</summary>
        public event Action<Guid, Guid, string>? TextSaved;

        public int Port => _server?.Port ?? 0;

        public IReadOnlyList<string> Programs => _server?.Connections.Select(static connection => connection.Program).ToArray() ?? [];

        public IReadOnlyCollection<Guid> SharedObjects => _shared.Keys;

        public IReadOnlyCollection<string> SharedScripts => _scripts.Keys;

        /// <summary>Whether the object a part belongs to is shared.</summary>
        public bool IsShared(Guid objectId) => FindShared(objectId) is not null;

        /// <summary>The root of the shared object a part belongs to, or an empty id.</summary>
        public Guid RootOfShared(Guid objectId) => FindShared(objectId)?.RootId ?? Guid.Empty;

        /// <summary>Shares the whole object a part belongs to; the reason when that is not possible, otherwise empty.</summary>
        public async Task<string> ShareObjectAsync(Guid objectId)
        {
            if (_owner.Client is not { } client)
            {
                return "Sign in first.";
            }

            if (RootOf(client, objectId) is not { } root)
            {
                return "The object is no longer here.";
            }

            if ((root.Flags & ObjectFlags.CanModify) == 0)
            {
                return "You may not change this object.";
            }

            if (_owner.RlvPermitsEditing([root.Id]) == false || _owner.RlvPermits(RlvViewerFeature.Script) == false)
            {
                return "An RLV restriction does not allow it.";
            }

            var token = _owner.SessionToken;
            var parts = await ReadPartsAsync(client, root.Id, token).ConfigureAwait(true);
            if (parts.Count == 0)
            {
                return "The object is no longer here.";
            }

            if (await StartAsync(client, token).ConfigureAwait(true) is { Length: > 0 } error)
            {
                return error;
            }

            if (_shared.Remove(root.Id))
            {
                _server?.NotifyAll("object.unpublish", new JsonObject { ["object_id"] = root.Id.ToString("D"), ["reason"] = "republish" });
            }

            var shared = new Shared(root.Id, root.RegionHandle, root.LocalId) { Parts = parts };
            _shared[root.Id] = shared;
            var description = Describe(shared);
            shared.LastSent = description.ToJsonString();
            _server?.NotifyAll("object.publish", new JsonObject { ["object"] = description });
            DiagnosticsHub.Record("editor-link", "Object shared.", new { root.Id, parts = parts.Count, items = parts.Sum(static part => part.Items.Count(EditorLinkObject.IsShown)), Port });
            Changed?.Invoke(this, EventArgs.Empty);
            return string.Empty;
        }

        /// <summary>Takes an object back. Reasons: manual, user, deleted, linked.</summary>
        public void Unshare(Guid objectId, string reason = "user")
        {
            if (FindShared(objectId) is not { } shared)
            {
                return;
            }

            _shared.Remove(shared.RootId);
            _server?.NotifyAll("object.unpublish", new JsonObject { ["object_id"] = shared.RootId.ToString("D"), ["reason"] = reason });
            DiagnosticsHub.Record("editor-link", "Object no longer shared.", new { shared.RootId, reason });
            StopWhenUnused();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>A script of the script editor that lies in a file; the other program finds it by its id. Empty when it worked.</summary>
        public async Task<string> ShareScriptAsync(Guid objectId, Guid itemId, string name)
        {
            if (_owner.Client is not { } client)
            {
                return "Sign in first.";
            }

            if (await StartAsync(client, _owner.SessionToken).ConfigureAwait(true) is { Length: > 0 } error)
            {
                return error;
            }

            _scripts.TryAdd(EditorLinkScripts.SubscriptionId(objectId, itemId), new SharedScript(objectId, itemId, name));
            Changed?.Invoke(this, EventArgs.Empty);
            return string.Empty;
        }

        /// <summary>The script's window has closed.</summary>
        public void UnshareScript(Guid objectId, Guid itemId)
        {
            var id = EditorLinkScripts.SubscriptionId(objectId, itemId);
            if (_scripts.Remove(id, out var script) == false)
            {
                return;
            }

            if (script.ConnectionId != 0)
            {
                _server?.Notify(script.ConnectionId, "script.unsubscribe", new JsonObject { ["script_id"] = id });
            }

            StopWhenUnused();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>script.compiled: what became of a script saved through its file.</summary>
        public void ReportCompiled(Guid objectId, Guid itemId, bool compiled, bool running, IReadOnlyList<ScriptErrorRow> errors, bool isLuau)
        {
            var id = EditorLinkScripts.SubscriptionId(objectId, itemId);
            if (_scripts.TryGetValue(id, out var script) && script.ConnectionId != 0)
            {
                _server?.Notify(script.ConnectionId, "script.compiled", new JsonObject
                {
                    ["script_id"] = id,
                    ["success"] = compiled,
                    ["running"] = running,
                    ["diagnostics"] = EditorLinkScripts.Diagnostics(errors, isLuau),
                });
            }
        }

        /// <summary>At sign-out and when the viewer closes.</summary>
        public void Stop()
        {
            _refresh.Stop();
            _runtimeDue.Stop();
            _shared.Clear();
            _scripts.Clear();
            StopWhenUnused();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Every event of the session, for changes to what is shared.</summary>
        public void Observe(ClientEvent clientEvent)
        {
            if (_server is null)
            {
                return;
            }

            switch (clientEvent)
            {
                case ObjectChangedEvent changed:
                    ObserveObject(changed);
                    break;
                case ObjectInventoryChangedEvent contents:
                    MarkStale(contents.ObjectId);
                    break;
                case ObjectInventoryItemInsertedEvent inserted:
                    MarkStale(inserted.ObjectId);
                    break;
                case ObjectInventoryItemRemovedEvent removed:
                    MarkStale(removed.ObjectId);
                    break;
                case ObjectInventoryItemMetadataChangedEvent edited:
                    MarkStale(edited.ObjectId);
                    break;
                case ObjectScriptStateEvent state:
                    MarkStale(state.State.ObjectId);
                    break;
                case ObjectScriptCompilationEvent compilation:
                    MarkStale(compilation.Result.ObjectId);
                    break;
                case RegionEnteredEvent:
                    _ = ReadSyntaxAsync(_owner.SessionToken);
                    break;
            }
        }

        /// <summary>A line of the own scripts on the debug channel or from llOwnerSay.</summary>
        public void TakeScriptMessage(NearbyChatEvent chat)
        {
            if (_server is null)
            {
                return;
            }

            foreach (var message in _runtime.Add(chat.SourceId, chat.SenderName, chat.Text, chat.Kind == NearbyChatKind.Debug, TrueTime.UtcNow.UtcDateTime))
            {
                SendRuntime(message);
            }

            if (_runtime.IsWaiting)
            {
                _runtimeDue.Start();
            }
        }

        // ---- What the server asks, on its own threads ----------------------------------------------------------------

        public JsonObject DescribeSession()
        {
            var facts = _facts;
            return new JsonObject
            {
                ["server_version"] = "1.0.0",
                ["protocol_version"] = "1.0",
                ["viewer_name"] = "FopSLop Viewer",
                ["viewer_version"] = SupportInfo.ViewerVersion,
                ["agent_id"] = facts.AgentId.ToString("D"),
                ["agent_name"] = facts.AgentName,
                ["languages"] = new JsonArray("lsl", "luau"),
                ["syntax_id"] = facts.SyntaxId.ToString("D"),
                ["features"] = new JsonObject
                {
                    ["live_sync"] = true,
                    ["compilation"] = true,
                    ["syntax_cache"] = true,
                    ["commands"] = true,
                    ["unified_diagnostics"] = true,
                },
            };
        }

        public Task<JsonNode?> CallAsync(int connectionId, string method, JsonObject parameters, CancellationToken token)
        {
            return Dispatcher.UIThread.InvokeAsync(() => HandleAsync(connectionId, method, parameters, token));
        }

        public void Connected(int connectionId, string program)
        {
            DiagnosticsHub.Record("editor-link", "Program connected.", new { connectionId, program });
            Dispatcher.UIThread.Post(() => Changed?.Invoke(this, EventArgs.Empty));
        }

        public void Disconnected(int connectionId)
        {
            DiagnosticsHub.Record("editor-link", "Program disconnected.", new { connectionId });
            Dispatcher.UIThread.Post(() =>
            {
                foreach (var script in _scripts.Values.Where(script => script.ConnectionId == connectionId))
                {
                    script.ConnectionId = 0;
                }

                Changed?.Invoke(this, EventArgs.Empty);
            });
        }

        // ---- Starting and stopping -----------------------------------------------------------------------------------

        private async Task<string> StartAsync(SecondLifeClient client, CancellationToken token)
        {
            _facts = _facts with { AgentId = _owner.SelfId, AgentName = _owner.SelfName };
            if (_server is not null)
            {
                return string.Empty;
            }

            await ReadSyntaxAsync(token).ConfigureAwait(true);
            if (_server is not null || _owner.Client != client)
            {
                return _server is null ? "Sign in first." : string.Empty;
            }

            var port = _owner.Settings.EditorLinkPort;
            try
            {
                _server = EditorLinkServer.Start(this, port);
            }
            catch (SocketException exception)
            {
                DiagnosticsHub.Record("editor-link", "Port not free.", new { port, error = exception.SocketErrorCode.ToString() });
                return $"Port {port} is in use, perhaps by another viewer. Choose another in Preferences > Appearance.";
            }

            DiagnosticsHub.Record("editor-link", "Listening on this computer.", new { Port });
            return string.Empty;
        }

        private void StopWhenUnused()
        {
            if (_shared.Count > 0 || _scripts.Count > 0 || _server is not { } server)
            {
                return;
            }

            _server = null;
            _ = server.DisposeAsync().AsTask();
            DiagnosticsHub.Record("editor-link", "No longer listening.");
        }

        private async Task ReadSyntaxAsync(CancellationToken token)
        {
            try
            {
                if (_owner.Client is { } client && await client.Scripts.GetKeywordsAsync(token).ConfigureAwait(true) is { } files)
                {
                    _syntax = files;
                    if (_facts.SyntaxId != files.SyntaxId)
                    {
                        _facts = _facts with { SyntaxId = files.SyntaxId };
                        _server?.NotifyAll("language.syntax.change", new JsonObject { ["id"] = files.SyntaxId.ToString("D") });
                    }
                }
            }
            catch (Exception exception)
            {
                // The other program goes on with the definitions it has
                DiagnosticsHub.Record("editor-link", "Script definitions not read.", new { error = exception.Message });
            }
        }

        // ---- The shared objects --------------------------------------------------------------------------------------

        /// <summary>The root of a linkset, also of a worn one.</summary>
        private static WorldObjectSnapshot? RootOf(SecondLifeClient client, Guid objectId)
        {
            const int Avatar = 47;
            var current = client.Objects.FindObserved(objectId);
            for (var depth = 0; depth < 16 && current is { ParentLocalId: not 0 }; depth++)
            {
                if (client.Objects.TryGetObservedByLocalId(current.RegionHandle, current.ParentLocalId, out var parent) == false || parent.Pcode == Avatar)
                {
                    break;
                }

                current = parent;
            }

            return current;
        }

        private Shared? FindShared(Guid partId) =>
            _shared.TryGetValue(partId, out var shared) ? shared : _shared.Values.FirstOrDefault(candidate => candidate.Parts.Any(part => part.Id == partId));

        private async Task<IReadOnlyList<EditorLinkPart>> ReadPartsAsync(SecondLifeClient client, Guid rootId, CancellationToken token)
        {
            var ids = _owner.ExpandLinksetPrims([rootId]).Take(MostParts).ToArray();
            var properties = await _owner.ReadPropertiesAsync(client, ids).ConfigureAwait(true);
            var parts = new List<EditorLinkPart>(ids.Length);
            foreach (var few in ids.Chunk(ReadsAtOnce))
            {
                parts.AddRange(await Task.WhenAll(few.Select(async id =>
                    new EditorLinkPart(id, properties.GetValueOrDefault(id), await ReadItemsAsync(client, id, token).ConfigureAwait(true)))).ConfigureAwait(true));
            }

            return parts;
        }

        private static async Task<IReadOnlyList<ObjectInventoryItem>> ReadItemsAsync(SecondLifeClient client, Guid partId, CancellationToken token)
        {
            if (client.Objects.FindObserved(partId) is not { } part || part.Flags.HasFlag(ObjectFlags.InventoryEmpty))
            {
                return [];
            }

            try
            {
                return (await client.Objects.GetInventoryAsync(partId, token).ConfigureAwait(true)).Items;
            }
            catch (Exception exception) when (exception is not OperationCanceledException || token.IsCancellationRequested == false)
            {
                // One part that cannot be read must not hide the others
                DiagnosticsHub.Record("editor-link", "Contents not read.", new { partId, error = exception.Message });
                return [];
            }
        }

        private JsonObject Describe(Shared shared)
        {
            // The region of an object is where the user is, near enough
            return EditorLinkObject.Describe(shared.Parts, _owner.RlvLocationText(_owner.RegionName), _owner.ResolveFromTaskId(shared.RootId) != Guid.Empty);
        }

        private void ObserveObject(ObjectChangedEvent changed)
        {
            const int Avatar = 47;
            if (_shared.Count == 0)
            {
                return;
            }

            var current = changed.Object;
            if (_shared.TryGetValue(current.Id, out var root))
            {
                if (changed.Change == SceneChange.Removed)
                {
                    Unshare(current.Id, "deleted");
                    return;
                }

                if (current.ParentLocalId != 0 && _owner.Client is { } client && RootOf(client, current.Id) is { } newRoot && newRoot.Id != current.Id)
                {
                    Unshare(current.Id, "linked");
                    return;
                }

                (root.RegionHandle, root.LocalId) = (current.RegionHandle, current.LocalId);
            }

            foreach (var shared in _shared.Values)
            {
                var isLinked = current.Id == shared.RootId
                    || (changed.Change != SceneChange.Removed && current.RegionHandle == shared.RegionHandle && current.ParentLocalId == shared.LocalId);
                var index = shared.IndexOf(current.Id);
                if (index < 0 ? isLinked && current.Pcode != Avatar && shared.Parts.Count < MostParts : isLinked == false)
                {
                    shared.IsLinksetStale = true;
                    _refresh.Start();
                }
                else if (index >= 0 && current.Properties is { } properties && properties != shared.Parts[index].Properties)
                {
                    shared.Replace(index, shared.Parts[index] with { Properties = properties });
                    _refresh.Start();
                }
            }
        }

        private void MarkStale(Guid partId)
        {
            if (FindShared(partId) is { } shared)
            {
                shared.Stale.Add(partId);
                _refresh.Start();
            }
        }

        /// <summary>Reads again what changed, and sends an object only when it looks different.</summary>
        private async Task RefreshAsync()
        {
            if (_isRefreshing)
            {
                return;
            }

            _refresh.Stop();
            if (_owner.Client is not { } client)
            {
                return;
            }

            _isRefreshing = true;
            var token = _owner.SessionToken;
            try
            {
                foreach (var shared in _shared.Values.ToArray())
                {
                    if (shared.IsLinksetStale)
                    {
                        shared.IsLinksetStale = false;
                        shared.Stale.Clear();
                        var parts = await ReadPartsAsync(client, shared.RootId, token).ConfigureAwait(true);
                        shared.Parts = parts.Count > 0 ? parts : shared.Parts;
                    }

                    var stale = shared.Stale.ToArray();
                    shared.Stale.Clear();
                    foreach (var partId in stale)
                    {
                        var items = await ReadItemsAsync(client, partId, token).ConfigureAwait(true);
                        if (shared.IndexOf(partId) is >= 0 and var index)
                        {
                            shared.Replace(index, shared.Parts[index] with { Items = items });
                        }
                    }

                    if (_shared.ContainsKey(shared.RootId) == false)
                    {
                        continue;
                    }

                    var description = Describe(shared);
                    var text = description.ToJsonString();
                    if (text != shared.LastSent)
                    {
                        shared.LastSent = text;
                        _server?.NotifyAll("object.update", description);
                        DiagnosticsHub.Record("editor-link", "Object changed.", new { shared.RootId, parts = shared.Parts.Count });
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Signed out
            }
            finally
            {
                _isRefreshing = false;
            }
        }

        // ---- What scripts say ----------------------------------------------------------------------------------------

        private void SendDueRuntime()
        {
            if (_runtime.TakeDue(TrueTime.UtcNow.UtcDateTime) is { } message)
            {
                SendRuntime(message);
            }

            if (_runtime.IsWaiting == false)
            {
                _runtimeDue.Stop();
            }
        }

        private void SendRuntime(EditorLinkRuntimeMessage message)
        {
            var shared = FindShared(message.SourceId);
            var (partId, itemId, name, isLua) = (message.SourceId, Guid.Empty, message.ScriptName, false);
            if (shared is not null)
            {
                // The part that spoke first; an error in a linked part can come under the name of the whole object
                var own = shared.Parts.Where(part => part.Id == message.SourceId).Concat(shared.Parts.Where(part => part.Id != message.SourceId));
                var found = message.ScriptName.Length > 0
                    ? own.SelectMany(static part => part.Items.Select(item => (Part: part, Item: item)))
                        .FirstOrDefault(pair => EditorLinkObject.IsScript(pair.Item) && pair.Item.Details.Item.Name == message.ScriptName)
                    : default;
                if (found.Item is { } script)
                {
                    (partId, itemId, isLua) = (found.Part.Id, script.Details.Item.Id, EditorLinkObject.IsLua(script));
                }
            }
            else if (_scripts.Values.FirstOrDefault(script => script.ObjectId == message.SourceId && script.Name == message.ScriptName) is { } script)
            {
                itemId = script.ItemId;
            }
            else
            {
                return;
            }

            var rootId = (shared?.RootId ?? message.SourceId).ToString("D");
            var parameters = new JsonObject
            {
                ["object_id"] = rootId,
                ["prim_id"] = partId.ToString("D"),
                ["item_id"] = itemId.ToString("D"),
                ["object_name"] = message.ObjectName,
                ["message"] = message.Text,
                ["channel"] = message.IsDebug ? "debug" : "owner_say",
                ["item"] = new JsonObject
                {
                    ["root_id"] = rootId,
                    ["prim_id"] = partId.ToString("D"),
                    ["item_id"] = itemId.ToString("D"),
                    ["name"] = name,
                    ["language"] = isLua ? "luau" : "lsl",
                },
            };
            if (itemId != Guid.Empty)
            {
                parameters["script_id"] = EditorLinkScripts.SubscriptionId(partId, itemId);
            }

            if (message.IsError)
            {
                parameters["error"] = message.Error;
                parameters["line"] = message.Line;
                parameters["column"] = message.Column;
                parameters["stack"] = new JsonArray([.. message.Stack.Select(static line => (JsonNode?)line)]);
            }

            _server?.NotifyAll(message.IsError ? "runtime.error" : "runtime.debug", parameters);
        }

        private sealed record SessionFacts(Guid AgentId, string AgentName, Guid SyntaxId);

        private sealed record SharedScript(Guid ObjectId, Guid ItemId, string Name)
        {
            /// <summary>The connection that follows the script; 0 for none.</summary>
            public int ConnectionId { get; set; }
        }

        private sealed class Shared(Guid rootId, ulong regionHandle, uint localId)
        {
            public Guid RootId { get; } = rootId;

            public ulong RegionHandle { get; set; } = regionHandle;

            public uint LocalId { get; set; } = localId;

            public IReadOnlyList<EditorLinkPart> Parts { get; set; } = [];

            public HashSet<Guid> Stale { get; } = [];

            public bool IsLinksetStale { get; set; }

            public string LastSent { get; set; } = string.Empty;

            /// <summary>The text an item had when the other program last read or saved it.</summary>
            public Dictionary<Guid, (string Text, bool WasPreprocessed)> Texts { get; } = [];

            public int IndexOf(Guid partId)
            {
                for (var index = 0; index < Parts.Count; index++)
                {
                    if (Parts[index].Id == partId)
                    {
                        return index;
                    }
                }

                return -1;
            }

            public void Replace(int index, EditorLinkPart part) => Parts = [.. Parts.Take(index), part, .. Parts.Skip(index + 1)];
        }
    }
}
