using System.Globalization;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The language scripts read with llGetAgentLanguage (LLAgentLanguage::update, llagentlanguage.cpp:56-70).</summary>
    public sealed partial class MainViewModel
    {
        private object? _scriptLanguageClient;
        private (string Language, bool IsPublic) _sentScriptLanguage;

        internal static string ResolveScriptLanguage(string chosen, CultureInfo culture)
        {
            var language = chosen.Length > 0 ? chosen : culture.TwoLetterISOLanguageName;
            // The grid has one Chinese; the invariant culture calls itself "iv"
            return language.StartsWith("zh", StringComparison.Ordinal) ? "zh" : language is "iv" or "" ? "en" : language;
        }

        private async Task SendScriptLanguageAsync()
        {
            if (_session.Client is not { } client || State != SessionState.Connected)
            {
                return;
            }

            var wanted = (Language: ResolveScriptLanguage(_settings.ScriptLanguage, CultureInfo.CurrentUICulture), IsPublic: _settings.ScriptLanguageIsPublic);
            if (ReferenceEquals(_scriptLanguageClient, client) && _sentScriptLanguage == wanted)
            {
                return;
            }

            try
            {
                await client.Agent.SetLanguageAsync(wanted.Language, wanted.IsPublic, _sessionLifetime.Token).ConfigureAwait(true);
                _scriptLanguageClient = client;
                _sentScriptLanguage = wanted;
                DiagnosticsHub.Record("script-language", "Language for scripts sent.", new { wanted.Language, wanted.IsPublic });
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Sent again with the next sign-in or change of preferences
                DiagnosticsHub.Record("script-language", "Language for scripts not sent.", new { error = exception.Message });
            }
        }
    }
}
