using LibFopSLop.Avalonia.Scripting;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>A script ready for the compiler: the text to store, and what the preprocessor did (null when it had nothing to do).</summary>
    public sealed record PreparedScript(string Upload, ScriptPreprocessorResult? Result, int FirstLine)
    {
        /// <summary>The script has no state: it is there for others to include, and the compiler refuses it.</summary>
        public bool IsLibrary { get; init; }

        /// <summary>
        /// A compiler message with its "(line, column)" moved from the text the compiler saw to the text its author wrote.
        /// </summary>
        public ScriptErrorRow ToErrorRow(string message)
        {
            var row = ScriptEditorText.ToErrorRow(message);
            if (Result is null || row.HasPosition == false || Result.PlaceOf(row.Line - FirstLine, row.Column) is not { } place)
            {
                return row;
            }

            var rest = row.Text[(row.Text.IndexOf(')', StringComparison.Ordinal) + 1)..];
            var file = place.File.Length == 0 ? string.Empty : $"\"{place.File}\" ";
            return row with { Text = $"{file}({place.Line}, {place.Column}){rest}", Line = place.MainLine, Column = place.MainColumn };
        }
    }

    public sealed partial class MainViewModel
    {
        private const int LargestIncludeFile = 1024 * 1024;

        /// <summary>
        /// Runs the preprocessor over a script and fetches what it includes: scripts and notecards from the inventory by name,
        /// then files from the folder in the settings.
        /// </summary>
        public async Task<PreparedScript> PrepareScriptAsync(string source, string name, bool isMono, CancellationToken token)
        {
            var options = new ScriptPreprocessorOptions
            {
                ScriptName = name,
                AgentId = _selfId,
                AgentName = SelfName,
                Switches = Settings.ScriptSwitches,
                LazyLists = Settings.ScriptLazyLists,
                RemoveUnused = Settings.ScriptRemoveUnused,
                Compact = Settings.ScriptCompact,
            };
            var includes = new Dictionary<string, ScriptInclude?>(StringComparer.Ordinal);
            var notes = new List<ScriptPreprocessorMessage>();
            var result = await Task.Run(() => ScriptPreprocessor.Run(source, options, includes), token).ConfigureAwait(true);
            while (result.MissingIncludes.Count > 0)
            {
                var found = await Task.WhenAll(result.MissingIncludes.Select(include => FindIncludeAsync(include, notes, token))).ConfigureAwait(true);
                for (var index = 0; index < found.Length; index++)
                {
                    includes[result.MissingIncludes[index]] = found[index];
                }

                result = await Task.Run(() => ScriptPreprocessor.Run(source, options, includes), token).ConfigureAwait(true);
            }

            DiagnosticsHub.Record("script-preprocessor", result.Changed ? "Script preprocessed." : "The script does not use the preprocessor.", new
            {
                name,
                changed = result.Changed,
                files = result.Files,
                leftOut = result.LeftOut,
                messages = result.Messages.Concat(notes).Select(static message => new { message.Text, message.Line, message.Column, message.IsError }).ToArray(),
                sourceLength = source.Length,
                outputLength = result.Output.Length,
                output = result.Changed ? result.Output : string.Empty,
            });
            if (result.Changed == false)
            {
                return new PreparedScript(source, null, 0) { IsLibrary = result.HasState == false && string.IsNullOrWhiteSpace(source) == false };
            }

            result = result.With(notes);
            // Text with an error in it is stored all the same, so nothing its author wrote is lost; it does not compile
            var output = result.HasErrors ? "// The preprocessor found errors in this script.\n" : result.Output;
            var upload = ScriptSourceEnvelope.Wrap(source, output, isMono, DateTimeOffset.UtcNow, out var firstLine);
            return new PreparedScript(upload, result, firstLine) { IsLibrary = result.HasErrors == false && result.HasState == false };
        }

        private async Task<ScriptInclude?> FindIncludeAsync(string name, List<ScriptPreprocessorMessage> notes, CancellationToken token)
        {
            const int NotecardAssetType = 7;
            if (Client is { } client)
            {
                var folders = client.Inventory.GetSkeleton()?.Folders.ToDictionary(static folder => folder.Id) ?? [];
                var items = InventoryCache.FindItems(InventorySource.Personal, item => item.AssetType is ScriptAssetType or NotecardAssetType && item.Name == name)
                    .Where(item => IsBelow(folders, item.ParentId, static folder => folder.PreferredType == TrashFolderType) == false)
                    .OrderBy(static item => item.AssetType == ScriptAssetType ? 0 : 1)
                    .ThenByDescending(static item => item.CreatedAt ?? 0)
                    .ToArray();
                if (items.Length > 0)
                {
                    if (items.Length > 1)
                    {
                        notes.Add(new ScriptPreprocessorMessage($"{items.Length} items in your inventory are called \"{name}\". The newest {(items[0].AssetType == ScriptAssetType ? "script" : "notecard")} was used.", 0, 0, false));
                    }

                    try
                    {
                        if (items[0].AssetType == ScriptAssetType)
                        {
                            var script = await client.Inventory.GetScriptSourceAsync(items[0].Id, token).ConfigureAwait(true);
                            return new ScriptInclude(name, script.Source, items[0].AssetId ?? Guid.Empty);
                        }

                        var notecard = await client.Inventory.GetNotecardAsync(items[0].Id, token).ConfigureAwait(true);
                        return new ScriptInclude(name, notecard.Text, notecard.AssetId);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        notes.Add(new ScriptPreprocessorMessage($"\"{name}\" is in your inventory but could not be read: {ErrorText.Describe(exception)}", 0, 0, true));
                        return null;
                    }
                }
            }

            return ScriptIncludeFolder.PathOf(Settings.ScriptIncludeFolder, name) is { } path
                ? await ReadIncludeFileAsync(name, path, notes, token).ConfigureAwait(true)
                : null;
        }

        private static async Task<ScriptInclude?> ReadIncludeFileAsync(string name, string path, List<ScriptPreprocessorMessage> notes, CancellationToken token)
        {
            try
            {
                if (new FileInfo(path).Length > LargestIncludeFile)
                {
                    notes.Add(new ScriptPreprocessorMessage($"The file \"{name}\" is too large to include.", 0, 0, true));
                    return null;
                }

                return new ScriptInclude(name, await File.ReadAllTextAsync(path, token).ConfigureAwait(true), Guid.Empty);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                notes.Add(new ScriptPreprocessorMessage($"The file \"{name}\" could not be read: {exception.Message}", 0, 0, true));
                return null;
            }
        }
    }
}
