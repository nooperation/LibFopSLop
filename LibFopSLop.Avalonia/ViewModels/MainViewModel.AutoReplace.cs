using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Chat auto-replace (AR1, <c>LLAutoReplace</c>). The lists load lazily on first use, so the ~2,000-entry default
    /// file costs nothing while the feature is off; a typed space does one word scan and one dictionary lookup per list.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private AutoReplaceSettings? _autoReplace;

        public event EventHandler? AutoReplaceRequested;

        public static string AutoReplacePath => Path.Combine(ViewerSettings.SettingsDirectory, AutoReplaceSettings.FileName);

        public void RequestAutoReplace()
        {
            AutoReplaceRequested?.Invoke(this, EventArgs.Empty);
        }

        public bool AutoReplaceEnabled
        {
            get => _settings.AutoReplace;
            set
            {
                if (_settings.AutoReplace == value)
                {
                    return;
                }

                _settings.AutoReplace = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        public AutoReplaceSettings AutoReplace => _autoReplace ??= AutoReplaceSettings.Load(AutoReplacePath);

        /// <summary>Called after a chat input receives typed text; returns the edit to apply, if any.</summary>
        public bool TryAutoReplace(string text, int caret, out int start, out int length, out string replacement)
        {
            if (_settings.AutoReplace == false)
            {
                (start, length, replacement) = (0, 0, string.Empty);
                return false;
            }

            return AutoReplace.TryReplaceBeforeCaret(text, caret, out start, out length, out replacement);
        }

        /// <summary>Installs edited lists (the settings window's Save) and writes them to disk.</summary>
        public void ApplyAutoReplace(AutoReplaceSettings settings)
        {
            settings.MarkChanged();
            _autoReplace = settings;
            try
            {
                settings.Save(AutoReplacePath);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Announcer.Announce($"Auto-replace lists were not saved: {error.Message}", AnnouncementPriority.Assertive);
            }

            DiagnosticsHub.Record("auto-replace", "Auto-replace lists saved.", new
            {
                lists = settings.Lists.Select(list => new { list.Name, entries = list.Replacements.Count }).ToArray(),
            });
        }
    }
}
