using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LibFopSLop.Avalonia.Scripting;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using ScriptLanguage = LibFopSLop.Client.ScriptLanguage;

namespace LibFopSLop.Avalonia.EditorLink
{
    /// <summary>What a connected program may ask for (setupConnectionMethods, llscripteditorws.cpp:560-767).</summary>
    internal sealed partial class EditorLinkService
    {
        private const uint NextOwnerRights = (uint)(ObjectPermissionBits.Copy | ObjectPermissionBits.Modify | ObjectPermissionBits.Transfer);

        /// <summary>The folder scripts lie in while another program has them open.</summary>
        public static string FileFolder => Path.Combine(Path.GetTempPath(), "LibFopSLop-scripts");

        private static readonly (string Name, string Description, bool HasTarget)[] s_commands =
        [
            ("viewer.camera.focus", "Zoom camera to an in-world object", false),
            ("viewer.object.save_back_to_contents", "Save an in-world object back to source object contents", false),
            ("viewer.script.recompile_all", "Recompile all scripts in an in-world object", true),
            ("viewer.script.reset_all", "Reset all scripts in an in-world object", false),
            ("viewer.teleport", "Teleport agent to an in-world object", false),
        ];

        private static readonly string[] s_methods =
        [
            "command.execute", "command.list", "language.syntax", "language.syntax.cache", "language.syntax.get", "language.syntax.id",
            "object.content.get", "object.content.save", "object.item.create", "object.item.delete", "object.item.modify", "object.list",
            "object.modify", "object.request", "object.script.reset", "object.script.set_running", "object.unpublish", "script.list",
            "script.subscribe", "script.unsubscribe", "system.getVersion", "system.listMethods", "system.ping",
        ];

        private async Task<JsonNode?> HandleAsync(int connectionId, string method, JsonObject parameters, CancellationToken token)
        {
            if (_server is null || _owner.Client is not { } client)
            {
                throw new EditorLinkException(EditorLinkException.Forbidden, "Not signed in");
            }

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, _owner.SessionToken);
            var result = method switch
            {
                "system.ping" => Ping(parameters),
                "system.getVersion" => new JsonObject { ["client_name"] = "FopSLop Viewer", ["client_version"] = SupportInfo.ViewerVersion },
                "system.listMethods" => new JsonArray([.. s_methods.Select(static name => (JsonNode?)name)]),
                "language.syntax.id" => new JsonObject { ["id"] = _facts.SyntaxId.ToString("D") },
                "language.syntax" => Definitions(parameters),
                "language.syntax.cache" => new JsonObject { ["files"] = new JsonArray([.. (_syntax?.Files.Keys ?? []).Select(static name => (JsonNode?)name)]), ["success"] = true },
                "language.syntax.get" => DefinitionFile(parameters),
                "script.list" => new JsonObject { ["temp_dir"] = FileFolder, ["script_ids"] = new JsonArray([.. _scripts.Keys.Select(static id => (JsonNode?)id)]), ["success"] = true },
                "script.subscribe" => Subscribe(connectionId, parameters),
                "script.unsubscribe" => Unsubscribe(connectionId, parameters),
                "object.list" => new JsonObject { ["objects"] = new JsonArray([.. _shared.Values.Select(Describe)]) },
                "object.unpublish" => Unpublish(parameters),
                "object.content.get" => await GetContentAsync(client, parameters, stop.Token).ConfigureAwait(true),
                "object.content.save" => await SaveContentAsync(client, parameters, stop.Token).ConfigureAwait(true),
                "object.item.create" => await CreateItemAsync(client, parameters, stop.Token).ConfigureAwait(true),
                "object.item.delete" => await DeleteItemAsync(client, parameters, stop.Token).ConfigureAwait(true),
                "object.item.modify" => await ModifyItemAsync(client, parameters, stop.Token).ConfigureAwait(true),
                "object.modify" => await ModifyPartAsync(client, parameters, stop.Token).ConfigureAwait(true),
                "object.script.set_running" => await SetRunningAsync(client, parameters, stop.Token).ConfigureAwait(true),
                "object.script.reset" => await ResetAsync(client, parameters, stop.Token).ConfigureAwait(true),
                "object.request" => await RequestObjectAsync(parameters).ConfigureAwait(true),
                "command.list" => ListCommands(),
                "command.execute" => Execute(parameters),
                _ => throw new EditorLinkException(EditorLinkException.MethodNotFound, $"Method not found: {method}"),
            };
            DiagnosticsHub.Record("editor-link", "Request answered.", new { connectionId, method });
            return result;
        }

        private static EditorLinkException Invalid(string message) => new(EditorLinkException.InvalidParams, message);

        private static EditorLinkException Forbidden(string message) => new(EditorLinkException.Forbidden, message);

        private static JsonObject Ping(JsonObject parameters)
        {
            var answer = new JsonObject { ["pong"] = "pong", ["server_time"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
            if (parameters.TryGetPropertyValue("timestamp", out var time))
            {
                answer["timestamp"] = time?.DeepClone();
            }

            return answer;
        }

        // ---- Script definitions --------------------------------------------------------------------------------------

        private JsonObject Definitions(JsonObject parameters)
        {
            var file = EditorLinkJson.Text(parameters, "kind") switch
            {
                "defs.lua" => "lua_keywords.xml",
                "defs.lsl" => "lsl_keywords.xml",
                _ => throw Invalid("Unknown syntax category requested"),
            };
            return new JsonObject { ["id"] = _facts.SyntaxId.ToString("D"), ["defs"] = Structured(file), ["success"] = true };
        }

        private JsonObject DefinitionFile(JsonObject parameters)
        {
            var name = EditorLinkJson.Text(parameters, "filename");
            if (_syntax?.Files.TryGetValue(name, out var data) != true)
            {
                throw Invalid(name.Length == 0 ? "No filename specified" : "Requested syntax cache file not found");
            }

            return new JsonObject
            {
                ["content"] = EditorLinkJson.Flag(parameters, "as_json") == true ? Structured(name) : Encoding.UTF8.GetString(data!),
                ["success"] = true,
            };
        }

        private JsonNode? Structured(string file)
        {
            if (_syntax?.Files.TryGetValue(file, out var data) != true)
            {
                throw new EditorLinkException(EditorLinkException.InternalError, "Syntax definitions are unavailable");
            }

            try
            {
                var text = Encoding.UTF8.GetString(data!);
                return Path.GetExtension(file) switch
                {
                    ".xml" => EditorLinkJson.FromLlsd(LlsdXml.Read(XDocument.Parse(text))),
                    ".json" => JsonNode.Parse(text),
                    _ => throw new FormatException(),
                };
            }
            catch (Exception exception) when (exception is FormatException or System.Xml.XmlException or JsonException)
            {
                throw new EditorLinkException(EditorLinkException.InternalError, "Failed to load and format syntax cache file.");
            }
        }

        // ---- Scripts in files ----------------------------------------------------------------------------------------

        private JsonObject Subscribe(int connectionId, JsonObject parameters)
        {
            var id = EditorLinkJson.Text(parameters, "script_id");
            var script = _scripts.GetValueOrDefault(id);
            var (status, message) = script switch
            {
                null => (2, "No subscription found for script"),
                { ConnectionId: not 0 } when script.ConnectionId != connectionId => (3, "Script already subscribed"),
                _ => (0, "OK"),
            };
            var answer = new JsonObject { ["script_id"] = id, ["success"] = status == 0, ["status"] = status, ["message"] = message };
            if (script is not null && status == 0)
            {
                script.ConnectionId = connectionId;
                var rootId = script.ObjectId != Guid.Empty && _owner.Client is { } client ? RootOf(client, script.ObjectId)?.Id ?? script.ObjectId : script.ObjectId;
                answer["object_id"] = script.ObjectId.ToString("D");
                answer["root_id"] = rootId.ToString("D");
                answer["item_id"] = script.ItemId.ToString("D");
            }

            return answer;
        }

        private JsonObject? Unsubscribe(int connectionId, JsonObject parameters)
        {
            if (_scripts.TryGetValue(EditorLinkJson.Text(parameters, "script_id"), out var script) && script.ConnectionId == connectionId)
            {
                script.ConnectionId = 0;
            }

            return null;
        }

        // ---- Shared objects ------------------------------------------------------------------------------------------

        private JsonObject Unpublish(JsonObject parameters)
        {
            var id = EditorLinkJson.Id(parameters, "object_id");
            if (_shared.ContainsKey(id) == false)
            {
                throw Invalid("Object is not published");
            }

            // Answered first: with the last object the connection ends
            global::Avalonia.Threading.Dispatcher.UIThread.Post(() => Unshare(id, "manual"), global::Avalonia.Threading.DispatcherPriority.Background);
            return new JsonObject { ["success"] = true, ["object_id"] = id.ToString("D") };
        }

        private async Task<JsonNode?> RequestObjectAsync(JsonObject parameters)
        {
            var id = EditorLinkJson.Id(parameters, "object_id");

            // Only what the user has shared: another program does not choose objects
            if (_shared.ContainsKey(id) == false)
            {
                throw Forbidden("Open the object from its contents window in the viewer first");
            }

            return await ShareObjectAsync(id).ConfigureAwait(true) is { Length: > 0 } error ? throw Forbidden(error) : Success();
        }

        private static JsonObject Success() => new() { ["success"] = true };

        private static JsonObject Success(Place place) => new()
        {
            ["success"] = true,
            ["prim_id"] = place.PartId.ToString("D"),
            ["item_id"] = place.Item.Details.Item.Id.ToString("D"),
        };

        /// <summary>validatePublishedItem: an item of a shared object, with the rights the request needs.</summary>
        private Place Locate(SecondLifeClient client, JsonObject parameters, bool changes)
        {
            var partId = EditorLinkJson.Id(parameters, "prim_id");
            var itemId = EditorLinkJson.Id(parameters, "item_id");
            var shared = LocatePart(client, partId, changes);
            var item = shared.Parts[shared.IndexOf(partId)].Items.FirstOrDefault(candidate => candidate.Details.Item.Id == itemId)
                ?? throw Invalid("Item not found in prim inventory");
            if (EditorLinkObject.IsShown(item) == false)
            {
                throw Invalid("Item is not a script or notecard");
            }

            return changes && ObjectContentsRules.AllowsModify(ObjectContentsRules.RightsOf(item.Details, _owner.SelfId)) == false && _owner.CanModifyAndCopy(item.Details) == false
                ? throw Forbidden("Insufficient permissions")
                : new Place(shared, partId, item);
        }

        private Shared LocatePart(SecondLifeClient client, Guid partId, bool changes)
        {
            var shared = FindShared(partId) ?? throw Forbidden("Object is not published");
            var part = client.Objects.FindObserved(partId) ?? throw Invalid("Prim not found");
            if (changes && ((part.Flags & ObjectFlags.CanModify) == 0 || _owner.RlvAllowsEditing([partId]) == false))
            {
                throw Forbidden("No modify permission on object");
            }

            return shared;
        }

        private async Task<JsonNode?> GetContentAsync(SecondLifeClient client, JsonObject parameters, CancellationToken token)
        {
            var place = Locate(client, parameters, changes: false);
            var itemId = place.Item.Details.Item.Id;
            string text;
            if (EditorLinkObject.IsScript(place.Item))
            {
                if (_owner.CanModifyAndCopy(place.Item.Details) == false || _owner.RlvPermits(RlvViewerFeature.Script) == false)
                {
                    throw Forbidden("Insufficient permissions");
                }

                // What the author wrote, not what the preprocessor made of it
                var stored = await client.Objects.GetScriptSourceAsync(place.PartId, itemId, token).ConfigureAwait(true);
                (text, var wasPreprocessed) = ScriptSourceEnvelope.Unwrap(stored.Source);
                place.Shared.Texts[itemId] = (text, wasPreprocessed);
            }
            else
            {
                if (_owner.RlvPermits(RlvViewerFeature.Notecard) == false)
                {
                    throw Forbidden("Insufficient permissions");
                }

                text = (await client.Objects.GetNotecardAsync(place.PartId, itemId, token).ConfigureAwait(true)).Text;
                place.Shared.Texts[itemId] = (text, false);
            }

            var answer = Success(place);
            answer["content"] = text;
            answer["encoding"] = "utf-8";
            return answer;
        }

        private async Task<JsonNode?> SaveContentAsync(SecondLifeClient client, JsonObject parameters, CancellationToken token)
        {
            var place = Locate(client, parameters, changes: true);
            var text = EditorLinkJson.OptionalText(parameters, "content") ?? throw Invalid("content is required");
            var isScript = EditorLinkObject.IsScript(place.Item);
            if (_owner.RlvPermits(isScript ? RlvViewerFeature.Script : RlvViewerFeature.Notecard) == false)
            {
                throw Forbidden("Insufficient permissions");
            }

            // The grid ends lines with a line feed
            text = text.Replace("\r\n", "\n", StringComparison.Ordinal);
            var answer = isScript
                ? await SaveScriptAsync(client, place, text, parameters, token).ConfigureAwait(true)
                : await SaveNotecardAsync(client, place, text, token).ConfigureAwait(true);
            MarkStale(place.PartId);
            TextSaved?.Invoke(place.PartId, place.Item.Details.Item.Id, text);
            return answer;
        }

        private async Task<JsonObject> SaveScriptAsync(SecondLifeClient client, Place place, string text, JsonObject parameters, CancellationToken token)
        {
            var item = place.Item;
            var itemId = item.Details.Item.Id;
            var isLua = EditorLinkObject.IsLua(item);
            var target = EditorLinkScripts.TargetFor(EditorLinkJson.OptionalText(parameters, "vm"), isLua, item.Runtime)
                ?? throw Invalid("The script cannot be compiled for this vm");
            var known = place.Shared.Texts.GetValueOrDefault(itemId);
            var prepared = isLua == false && (_owner.Settings.ScriptPreprocessor || known.WasPreprocessed)
                ? await _owner.PrepareScriptAsync(text, item.Details.Item.Name, target == "mono", token).ConfigureAwait(true)
                : new PreparedScript(text, null, 0);
            CheckLength(prepared.Upload, isScript: true);

            var running = EditorLinkJson.Flag(parameters, "running") ?? item.Running
                ?? (await client.Objects.GetScriptStateAsync(place.PartId, itemId, token).ConfigureAwait(true)).Running;
            // A save without its experience would take the script out of it
            var experience = await client.Objects.GetScriptExperienceAsync(place.PartId, itemId, token).ConfigureAwait(true) ?? Guid.Empty;
            var result = await client.Objects.UploadScriptAsync(place.PartId, itemId, prepared.Upload, running, target, experience, token).ConfigureAwait(true);
            Keep(place, known.Text, text);
            place.Shared.Texts[itemId] = (text, prepared.Result is not null);

            var answer = Success(place);
            answer["compiled"] = result.Compiled;
            if (result.Compiled == false)
            {
                answer["diagnostics"] = EditorLinkScripts.Diagnostics(EditorViewModel.DescribeErrors(prepared, result.Errors), target is "luau" or "lsl-luau");
            }

            DiagnosticsHub.Record("editor-link", "Script saved.", new { place.PartId, itemId, target, running, result.Compiled, errors = result.Errors.Count });
            return answer;
        }

        private async Task<JsonObject> SaveNotecardAsync(SecondLifeClient client, Place place, string text, CancellationToken token)
        {
            var itemId = place.Item.Details.Item.Id;
            var before = await client.Objects.GetNotecardAsync(place.PartId, itemId, token).ConfigureAwait(true);
            if (before.Items.Count > 0 || before.HasUnparsedEmbeddedItems)
            {
                throw Forbidden("This notecard has items inside, which would be lost. Edit it in the viewer.");
            }

            CheckLength(text, isScript: false);
            await client.Objects.SaveNotecardAsync(place.PartId, itemId, text, token).ConfigureAwait(true);
            Keep(place, before.Text, text);
            place.Shared.Texts[itemId] = (text, false);
            DiagnosticsHub.Record("editor-link", "Notecard saved.", new { place.PartId, itemId });
            return Success(place);
        }

        private static void CheckLength(string text, bool isScript)
        {
            if (ItemTextSize.DescribeTooLong(text, isScript) is { } tooLong)
            {
                throw Invalid(tooLong);
            }
        }

        private void Keep(Place place, string? before, string saved)
        {
            var versions = TextVersionStore.ForAccount(_owner.Settings.PathAccountName);
            versions.Keep(place.Item.Details.Item.Id, place.PartId, before, saved, DateTime.UtcNow);
            _ = Task.Run(versions.Trim);
        }

        private async Task<JsonNode?> CreateItemAsync(SecondLifeClient client, JsonObject parameters, CancellationToken token)
        {
            var partId = EditorLinkJson.Id(parameters, "prim_id");
            LocatePart(client, partId, changes: true);
            var name = EditorLinkJson.Text(parameters, "name");
            if (string.IsNullOrWhiteSpace(name))
            {
                throw Invalid("name is required");
            }

            ObjectInventoryItem made;
            switch (EditorLinkJson.Text(parameters, "type"))
            {
                case "script":
                    var isLua = EditorLinkJson.Text(parameters, "vm") == "luau";
                    if (isLua && _owner.LuaScriptsEnabled == false)
                    {
                        throw Invalid("This region does not run Lua scripts");
                    }

                    var language = isLua ? ScriptLanguage.Lua : ScriptLanguage.Lsl;
                    made = await client.Objects.CreateScriptAsync(partId, name, string.Empty, enabled: true, language, cancellationToken: token).ConfigureAwait(true);
                    await _owner.StartNewScriptAsync(client, made.Details.Item.Id, name, language, partId, token).ConfigureAwait(true);
                    break;
                case "notecard":
                    var text = EditorLinkJson.Text(parameters, "text").Replace("\r\n", "\n", StringComparison.Ordinal);
                    CheckLength(text, isScript: false);
                    made = await client.Objects.CreateNotecardAsync(partId, name, cancellationToken: token).ConfigureAwait(true);
                    if (text.Length > 0)
                    {
                        await client.Objects.SaveNotecardAsync(partId, made.Details.Item.Id, text, token).ConfigureAwait(true);
                    }

                    break;
                default:
                    throw Invalid("Unsupported item type");
            }

            MarkStale(partId);
            var answer = EditorLinkObject.DescribeItem(made);
            answer["prim_id"] = partId.ToString("D");
            return answer;
        }

        private async Task<JsonNode?> DeleteItemAsync(SecondLifeClient client, JsonObject parameters, CancellationToken token)
        {
            var partId = EditorLinkJson.Id(parameters, "prim_id");
            var itemId = EditorLinkJson.Id(parameters, "item_id");
            var shared = LocatePart(client, partId, changes: true);
            var item = shared.Parts[shared.IndexOf(partId)].Items.FirstOrDefault(candidate => candidate.Details.Item.Id == itemId && EditorLinkObject.IsShown(candidate))
                ?? throw Invalid("Item not found in prim inventory");
            await client.Objects.RemoveInventoryItemAsync(partId, itemId, token).ConfigureAwait(true);
            MarkStale(partId);
            return Success(new Place(shared, partId, item));
        }

        private async Task<JsonNode?> ModifyItemAsync(SecondLifeClient client, JsonObject parameters, CancellationToken token)
        {
            var place = Locate(client, parameters, changes: true);
            var edit = new ObjectInventoryItemEdit
            {
                Name = EditorLinkJson.OptionalText(parameters, "name"),
                Description = EditorLinkJson.OptionalText(parameters, "description"),
                NextOwnerMask = NextOwnerOf(parameters) is { } asked ? ((place.Item.Details.NextOwnerMask ?? 0) & ~NextOwnerRights) | (asked & NextOwnerRights) : null,
            };
            if (edit.Name is null && edit.Description is null && edit.NextOwnerMask is null)
            {
                throw Invalid("Nothing to change");
            }

            await client.Objects.UpdateInventoryItemAsync(place.PartId, place.Item.Details.Item.Id, edit, token).ConfigureAwait(true);
            MarkStale(place.PartId);
            return Success(place);
        }

        private static uint? NextOwnerOf(JsonObject parameters) => parameters["permissions"] is JsonObject rights ? EditorLinkJson.Mask(rights, "next_owner") : null;

        private async Task<JsonNode?> ModifyPartAsync(SecondLifeClient client, JsonObject parameters, CancellationToken token)
        {
            var partId = EditorLinkJson.Id(parameters, "prim_id");
            var shared = LocatePart(client, partId, changes: true);
            ObjectProperties? changed = null;
            if (EditorLinkJson.OptionalText(parameters, "name") is { } name)
            {
                changed = await client.Objects.SetNameAsync(partId, name, token).ConfigureAwait(true);
            }

            if (EditorLinkJson.OptionalText(parameters, "description") is { } description)
            {
                changed = await client.Objects.SetDescriptionAsync(partId, description, token).ConfigureAwait(true);
            }

            if (NextOwnerOf(parameters) is { } asked)
            {
                var now = (changed ?? shared.Parts[shared.IndexOf(partId)].Properties)?.NextOwnerMask ?? 0;
                foreach (var (bits, enabled) in new[] { (asked & ~now & NextOwnerRights, true), (now & ~asked & NextOwnerRights, false) })
                {
                    if (bits != 0)
                    {
                        changed = await client.Objects.SetPermissionsAsync(
                            partId, new ObjectPermissionChange(ObjectPermissionField.NextOwner, (ObjectPermissionBits)bits, enabled), token).ConfigureAwait(true);
                    }
                }
            }

            if (changed is not null && shared.IndexOf(partId) is >= 0 and var index)
            {
                shared.Replace(index, shared.Parts[index] with { Properties = changed });
                _refresh.Start();
            }

            return new JsonObject { ["success"] = true, ["prim_id"] = partId.ToString("D") };
        }

        private async Task<JsonNode?> SetRunningAsync(SecondLifeClient client, JsonObject parameters, CancellationToken token)
        {
            var place = LocateScript(client, parameters);
            var running = EditorLinkJson.Flag(parameters, "running") ?? throw Invalid("running is required");
            await client.Objects.SetScriptRunningAsync(place.PartId, place.Item.Details.Item.Id, running, token).ConfigureAwait(true);
            MarkStale(place.PartId);
            return Success();
        }

        private async Task<JsonNode?> ResetAsync(SecondLifeClient client, JsonObject parameters, CancellationToken token)
        {
            var place = LocateScript(client, parameters);
            await client.Objects.RequestScriptResetAsync(place.PartId, place.Item.Details.Item.Id, token).ConfigureAwait(true);
            return Success();
        }

        private Place LocateScript(SecondLifeClient client, JsonObject parameters)
        {
            // Starting and stopping needs the right to change the object, not the script
            var place = Locate(client, parameters, changes: false);
            LocatePart(client, place.PartId, changes: true);
            return EditorLinkObject.IsScript(place.Item) ? place : throw Invalid("Item is not a script");
        }

        // ---- Commands ------------------------------------------------------------------------------------------------

        private static JsonObject ListCommands()
        {
            var list = new JsonArray();
            foreach (var (name, description, hasTarget) in s_commands)
            {
                var parameters = new JsonObject { ["object_id"] = new JsonObject { ["type"] = "string", ["required"] = true } };
                if (hasTarget)
                {
                    parameters["target"] = new JsonObject { ["type"] = "string", ["required"] = true, ["description"] = "Compilation target: luau, lsl2, mono, or auto" };
                }

                list.Add(new JsonObject { ["command"] = name, ["description"] = description, ["params"] = parameters });
            }

            return new JsonObject { ["commands"] = list };
        }

        private JsonObject Execute(JsonObject parameters)
        {
            var command = EditorLinkJson.Text(parameters, "command");
            if (s_commands.Any(entry => entry.Name == command) == false)
            {
                throw Invalid(command.Length == 0 ? "command is required" : $"Unknown command: {command}");
            }

            var details = parameters["params"] as JsonObject ?? [];
            var objectId = EditorLinkJson.Id(details, "object_id");
            var client = _owner.Client ?? throw Forbidden("Not signed in");
            var shared = LocatePart(client, objectId, changes: command.StartsWith("viewer.script.", StringComparison.Ordinal));
            var name = shared.Parts[shared.IndexOf(objectId)].Properties?.Name ?? "Object";
            var answer = new JsonObject { ["success"] = true, ["object_id"] = objectId.ToString("D") };
            switch (command)
            {
                case "viewer.teleport":
                    _ = _owner.TeleportToObjectAsync(objectId, name);
                    break;
                case "viewer.camera.focus":
                    var root = client.Objects.FindObserved(shared.RootId);
                    _owner.ZoomToObject(shared.RootId, root?.Position ?? throw Invalid("Object not found or not reachable"));
                    break;
                case "viewer.object.save_back_to_contents":
                    if (_owner.ResolveFromTaskId(shared.RootId) == Guid.Empty)
                    {
                        throw Forbidden("Save back is not available for this object");
                    }

                    _ = _owner.SaveObjectBackToContentsAsync(shared.RootId, name);
                    break;
                case "viewer.script.reset_all":
                    _ = _owner.ApplyObjectScriptActionAsync([shared.RootId], name, ObjectScriptAction.Reset);
                    answer["queued"] = true;
                    break;
                default:
                    var target = EditorLinkJson.Text(details, "target");
                    var action = target switch
                    {
                        "luau" => ObjectScriptAction.CompileLua,
                        "lsl2" => ObjectScriptAction.CompileLsl,
                        "mono" => ObjectScriptAction.CompileMono,
                        "auto" => ObjectScriptAction.CompileSame,
                        _ => throw Invalid("target must be 'luau', 'lsl2', 'mono', or 'auto'"),
                    };
                    _ = _owner.ApplyObjectScriptActionAsync([shared.RootId], name, action);
                    answer["target"] = target;
                    answer["queued"] = true;
                    break;
            }

            return answer;
        }

        private sealed record Place(Shared Shared, Guid PartId, ObjectInventoryItem Item);
    }
}
