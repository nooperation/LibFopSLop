using System.Text.RegularExpressions;

namespace LibFopSLop.Avalonia.EditorLink
{
    /// <summary>What a script said on the debug channel or to its owner.</summary>
    /// <param name="ScriptName">From the header of a run-time error; empty otherwise.</param>
    /// <param name="Line">From 1; 0 when the message names none.</param>
    internal sealed record EditorLinkRuntimeMessage(
        Guid SourceId, string ObjectName, string Text, bool IsDebug, string ScriptName, bool IsError, string Error, int Line, int Column, IReadOnlyList<string> Stack);

    /// <summary>
    /// Puts together a run-time error that arrives in several chat lines (LLPublishedObjectMgr::RuntimeEventAggregator,
    /// llpublishedobjectmgr.cpp): the header names the script, the lines after it say what and where. Times are passed in.
    /// </summary>
    internal sealed partial class EditorLinkRuntime
    {
        public static readonly TimeSpan Patience = TimeSpan.FromSeconds(1);
        private const int MostLines = 64;

        private readonly List<string> _lines = [];
        private Guid _sourceId;
        private string _objectName = string.Empty;
        private bool _isDebug;
        private DateTime _due;

        public bool IsWaiting => _lines.Count > 0;

        /// <summary>The messages that are complete with this one.</summary>
        public IReadOnlyList<EditorLinkRuntimeMessage> Add(Guid sourceId, string objectName, string text, bool isDebug, DateTime utcNow)
        {
            var done = new List<EditorLinkRuntimeMessage>();
            var continues = IsWaiting && _sourceId == sourceId && _isDebug == isDebug && _objectName == objectName && Header().IsMatch(text) == false;
            if (IsWaiting && (continues == false || utcNow >= _due || _lines.Count >= MostLines))
            {
                done.Add(Finish());
                continues = false;
            }

            if (continues || Header().IsMatch(text))
            {
                (_sourceId, _objectName, _isDebug, _due) = (sourceId, objectName, isDebug, utcNow + Patience);
                _lines.Add(text);
            }
            else
            {
                done.Add(new EditorLinkRuntimeMessage(sourceId, objectName, text, isDebug, string.Empty, false, string.Empty, 0, 0, []));
            }

            return done;
        }

        /// <summary>The waiting error, once nothing more has come for it.</summary>
        public EditorLinkRuntimeMessage? TakeDue(DateTime utcNow) => IsWaiting && utcNow >= _due ? Finish() : null;

        private EditorLinkRuntimeMessage Finish()
        {
            var text = string.Join('\n', _lines);
            _lines.Clear();
            var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var script = Header().Match(text).Groups[2].Value;
            var details = lines.Where(static line => line.Contains("Script run-time error", StringComparison.Ordinal) == false).ToArray();
            foreach (var line in details)
            {
                if (EditorLinkScripts.LslPlace().Match(line) is { Success: true } lsl
                    && EditorLinkScripts.TryNumber(lsl.Groups[1].Value, out var row) && EditorLinkScripts.TryNumber(lsl.Groups[2].Value, out var column))
                {
                    return Error(lsl.Groups[4].Value, row + 1, column + 1);
                }

                if (EditorLinkScripts.LuauPlace().Match(line) is { Success: true } luau && EditorLinkScripts.TryNumber(luau.Groups[2].Value, out var luauLine))
                {
                    return Error(luau.Groups[3].Value, luauLine, 0);
                }
            }

            return Error(details.FirstOrDefault() ?? string.Empty, 0, 0);

            EditorLinkRuntimeMessage Error(string error, int line, int column) =>
                new(_sourceId, _objectName, text, _isDebug, script, true, error, line, column, details);
        }

        [GeneratedRegex(@"^(.+?)\s+\[script:([^\]]+)\]\s+Script run-time error")]
        private static partial Regex Header();
    }
}
