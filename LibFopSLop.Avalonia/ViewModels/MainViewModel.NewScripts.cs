using LibFopSLop.Avalonia.Scripting;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using ScriptLanguage = LibFopSLop.Client.ScriptLanguage;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>What new scripts begin with, and the searches of the directory that are kept.</summary>
    public sealed partial class MainViewModel
    {
        /// <summary>True when the resident chose a beginning for new scripts of this language.</summary>
        public bool HasNewScriptText(bool isLua) => string.IsNullOrWhiteSpace(isLua ? _settings.NewScriptLua : _settings.NewScriptLsl) == false;

        /// <summary>Null or empty text goes back to the grid's own beginning.</summary>
        public void SetNewScriptText(bool isLua, string? text)
        {
            if (isLua)
            {
                _settings.NewScriptLua = text ?? string.Empty;
            }
            else
            {
                _settings.NewScriptLsl = text ?? string.Empty;
            }

            _settings.Save();
        }

        /// <summary>
        /// Puts the resident's beginning into a script that was just made, in the inventory or in an object. Null when there
        /// is nothing to say. The script exists either way, so a failure is told and nothing is undone.
        /// </summary>
        internal async Task<string?> StartNewScriptAsync(SecondLifeClient client, Guid itemId, string name, ScriptLanguage language, Guid? objectId, CancellationToken token)
        {
            var isLua = language == ScriptLanguage.Lua;
            if (HasNewScriptText(isLua) == false)
            {
                return null;
            }

            var target = isLua ? "luau" : "mono";
            try
            {
                var source = NewScriptText.Fill(isLua ? _settings.NewScriptLua : _settings.NewScriptLsl, name, SelfName, TrueTime.Now.LocalDateTime);
                var upload = isLua ? source : (await PrepareScriptAsync(source, name, isMono: true, token).ConfigureAwait(true)).Upload;
                var errors = objectId is { } parent
                    ? Errors(await client.Objects.UploadScriptAsync(parent, itemId, upload, running: true, target, Guid.Empty, token).ConfigureAwait(true))
                    : Errors(await client.Inventory.UploadScriptAsync(itemId, upload, target, token).ConfigureAwait(true));
                DiagnosticsHub.Record("new-script", "A new script got its beginning.", new { itemId, objectId, target, characters = upload.Length, errors });
                return errors.Count == 0 ? null : $"Your own beginning for new scripts does not compile: {errors[0]}";
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DiagnosticsHub.Record("new-script", "A new script kept the usual beginning.", new { itemId, objectId, error = ErrorText.Describe(exception) });
                return $"It has the usual text, because yours could not be saved: {ErrorText.Describe(exception)}";
            }
        }

        private static IReadOnlyList<string> Errors(ObjectScriptCompilationResult result) => result.Compiled ? [] : result.Errors.Count > 0 ? result.Errors : ["unknown error"];

        private static IReadOnlyList<string> Errors(PersonalScriptCompilationResult result) => result.Compiled ? [] : result.Errors.Count > 0 ? result.Errors : ["unknown error"];

        internal void RememberSearch(RecentSearch search)
        {
            var searches = RecentSearches.With(_settings.RecentSearches, search);
            if (searches.SequenceEqual(_settings.RecentSearches) == false)
            {
                _settings.RecentSearches = searches;
                _settings.Save();
            }
        }

        internal void ForgetSearches()
        {
            _settings.RecentSearches = [];
            _settings.Save();
        }
    }
}
