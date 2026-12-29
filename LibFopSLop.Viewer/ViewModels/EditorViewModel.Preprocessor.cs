using LibFopSLop.Avalonia.Scripting;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The script editor and the preprocessor (<see cref="ScriptPreprocessor"/>).</summary>
    public sealed partial class EditorViewModel
    {
        private bool _wasPreprocessed;

        /// <summary>The preprocessor runs on this script. One that was stored by a preprocessor keeps needing it.</summary>
        public bool UsesPreprocessor => IsScript && IsLuauLanguage == false && (_owner.Settings.ScriptPreprocessor || _wasPreprocessed);

        /// <summary>Shows what the author wrote, not what the compiler got.</summary>
        private void SetScriptSource(string stored)
        {
            (var source, _wasPreprocessed) = ScriptSourceEnvelope.Unwrap(stored);
            Text = source;
        }

        /// <summary>The script as the compiler gets it, made from the text as it is now.</summary>
        public async Task<PreparedScript> PrepareAsync()
        {
            var text = Text;
            return UsesPreprocessor
                ? await _owner.PrepareScriptAsync(text, ItemName, CompileTarget.Value == "mono", _owner.SessionToken).ConfigureAwait(true)
                : new PreparedScript(text, null, 0);
        }

        /// <summary>The preprocessor's errors, or those of the compiler where the author can find them.</summary>
        internal static IReadOnlyList<ScriptErrorRow> DescribeErrors(PreparedScript prepared, IReadOnlyList<string> errors)
        {
            if (prepared.Result is { HasErrors: true } result)
            {
                return result.Messages.Where(static message => message.IsError)
                    .Select(static message => new ScriptErrorRow($"({message.Line}, {message.Column}) : {message.Text}", message.Line, message.Column))
                    .ToArray();
            }

            return errors.Select(prepared.ToErrorRow).ToArray();
        }

        /// <summary>What the preprocessor did, for the line under a saved script; empty when it had nothing to do.</summary>
        internal static string DescribePreparation(PreparedScript prepared)
        {
            const int MostNames = 6;
            if (prepared.Result is not { } result)
            {
                return string.Empty;
            }

            var parts = new List<string>();
            if (result.Files.Count > 0)
            {
                parts.Add($"Included {string.Join(", ", result.Files)}.");
            }

            if (result.LeftOut.Count > 0)
            {
                var more = result.LeftOut.Count - MostNames;
                parts.Add($"Left out as unused: {string.Join(", ", result.LeftOut.Take(MostNames))}{(more > 0 ? $" and {more} more" : string.Empty)}.");
            }

            parts.AddRange(result.Messages.Where(static message => message.IsError == false).Select(static message => $"Warning: {message.Text}"));
            return parts.Count == 0 ? string.Empty : $" {string.Join(' ', parts)}";
        }
    }
}
