using System.Collections.Concurrent;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Scripting
{
    /// <summary>Where a keyword set came from.</summary>
    public enum ScriptKeywordOrigin
    {
        Bundled,
        Region,
    }

    /// <summary>
    /// LLSyntaxIdLSL's choice of keyword file (llsyntaxid.cpp:47-50, 290-336): the region's lsl_keywords.xml or
    /// lua_keywords.xml (ScriptDefinitions or LSLSyntax, per syntax id) when it sends one, otherwise the bundled default
    /// (keywords_lsl_default.xml / keywords_lua_default.xml in the official viewer; secondlife/lsl-definitions here).
    /// Parsed sets are shared by every editor; parsing runs off the UI thread.
    /// </summary>
    public static class ScriptKeywordSource
    {
        private static readonly ConcurrentDictionary<(Guid SyntaxId, bool Luau), Task<ScriptKeywords?>> s_region = new();

        public static async Task<(ScriptKeywords Keywords, ScriptKeywordOrigin Origin)> ResolveAsync(
            SecondLifeClient? client,
            bool luau,
            CancellationToken token)
        {
            if (client is not null)
            {
                try
                {
                    if (await client.Scripts.GetKeywordsAsync(token).ConfigureAwait(false) is { } files
                        && files.Files.TryGetValue(luau ? "lua_keywords.xml" : "lsl_keywords.xml", out var data)
                        && data.Length > 0)
                    {
                        var parsed = await s_region.GetOrAdd(
                            (files.SyntaxId, luau),
                            _ => Task.Run(() => TryParse(data, luau))).ConfigureAwait(false);
                        if (parsed is { Count: > 0 })
                        {
                            return (parsed, ScriptKeywordOrigin.Region);
                        }
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException || token.IsCancellationRequested == false)
                {
                    // The official viewer keeps its defaults when the region's files cannot be read.
                }
            }

            var bundled = await Task.Run(() => ScriptKeywords.Default(luau), token).ConfigureAwait(false);
            return (bundled, ScriptKeywordOrigin.Bundled);
        }

        private static ScriptKeywords? TryParse(byte[] data, bool luau)
        {
            try
            {
                return ScriptKeywords.Parse(data, luau);
            }
            catch (Exception exception) when (exception is FormatException or System.Xml.XmlException or InvalidOperationException)
            {
                return null;
            }
        }
    }
}
