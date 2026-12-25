using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The menus and text boxes scripts showed lately, newest first, each different one once.</summary>
    public sealed class RecentScriptMenus
    {
        public const int Maximum = 12;
        private const int LabelLength = 70;
        private readonly List<ScriptDialogRequest> _menus = [];

        public IReadOnlyList<ScriptDialogRequest> Menus => _menus;

        public void Note(ScriptDialogRequest request)
        {
            _menus.RemoveAll(menu => IsSame(menu, request));
            _menus.Insert(0, request);
            if (_menus.Count > Maximum)
            {
                _menus.RemoveAt(Maximum);
            }
        }

        public void Forget(Guid objectId) => _menus.RemoveAll(menu => menu.ObjectId == objectId);

        public void Clear() => _menus.Clear();

        /// <summary>"Object — first line of its text", short enough for a menu.</summary>
        public static string Describe(ScriptDialogRequest request)
        {
            var line = request.Message.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? string.Empty;
            var name = string.IsNullOrWhiteSpace(request.ObjectName) ? "Object" : request.ObjectName.Trim();
            var label = line.Length == 0 ? name : $"{name} — {line}";
            if (label.Length <= LabelLength)
            {
                return label;
            }

            var end = char.IsHighSurrogate(label[LabelLength - 2]) ? LabelLength - 2 : LabelLength - 1;
            return string.Concat(label.AsSpan(0, end).TrimEnd(), "…");
        }

        // A script often picks a new channel for every menu, so the channel does not tell two menus apart
        private static bool IsSame(ScriptDialogRequest left, ScriptDialogRequest right)
        {
            return left.ObjectId == right.ObjectId && left.Message == right.Message && left.Buttons.SequenceEqual(right.Buttons);
        }
    }
}
