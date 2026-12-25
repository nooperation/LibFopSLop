using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The experience a script in an object belongs to (panel_script_ed.xml "enable_xp"; llpreviewscript.cpp:491-532, 1469-1610).</summary>
    public sealed partial class EditorViewModel
    {
        private IReadOnlyList<ExperienceItem> _experiences = [];
        private ExperienceItem? _experience;

        /// <summary>False until the grid said which experience the script has; saving without knowing would take it away.</summary>
        private bool _isExperienceKnown;

        /// <summary>The user's own experiences, and the one the script has.</summary>
        public IReadOnlyList<ExperienceItem> Experiences
        {
            get => _experiences;
            private set => SetProperty(ref _experiences, value);
        }

        /// <summary>The experience sent with the next save; null for none.</summary>
        public ExperienceItem? Experience
        {
            get => _experience;
            set
            {
                // The list drops its selection while it is filled anew
                if (value is not null)
                {
                    SetExperience(value);
                }
            }
        }

        public bool UsesExperience
        {
            get => _experience is not null;
            set
            {
                if (value != UsesExperience)
                {
                    SetExperience(value ? _experiences.FirstOrDefault() : null);
                }
            }
        }

        public bool CanUseExperience => IsLive && CanSave && _isExperienceKnown && _experiences.Count > 0;

        public string ExperienceHelp => _isExperienceKnown == false ? "The region did not say yet which experience the script has."
            : _experiences.Count == 0 ? "You are not a contributor to any experience."
            : "The script asks once for the experience, not for each permission. Takes effect with the next save.";

        public void OpenExperience()
        {
            if (_experience is { } item)
            {
                _owner.RequestExperienceProfile(item.Id);
            }
        }

        private void SetExperience(ExperienceItem? value)
        {
            if (SetProperty(ref _experience, value, nameof(Experience)))
            {
                OnPropertyChanged(nameof(UsesExperience));
            }
        }

        private async Task LoadExperienceAsync(SecondLifeClient client, ObjectScriptTarget live)
        {
            _isExperienceKnown = false;
            try
            {
                await ReadExperienceAsync(client, live).ConfigureAwait(true);
                var own = await client.Experiences.GetCreatorAsync(_owner.SessionToken).ConfigureAwait(true);
                await ShowExperiencesAsync(own, _experience?.Id).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The script can be read and changed all the same; a save asks again
                DiagnosticsHub.Record("script-editor", "Experience not read.", new { itemId = ItemId, error = exception.Message });
            }

            OnPropertyChanged(nameof(CanUseExperience));
            OnPropertyChanged(nameof(ExperienceHelp));
        }

        private async Task ReadExperienceAsync(SecondLifeClient client, ObjectScriptTarget live)
        {
            var id = await client.Objects.GetScriptExperienceAsync(live.ObjectId, ItemId, _owner.SessionToken).ConfigureAwait(true) ?? Guid.Empty;
            await ShowExperiencesAsync([], id == Guid.Empty ? null : id).ConfigureAwait(true);
            _isExperienceKnown = true;
            DiagnosticsHub.Record("script-editor", "Experience read.", new { itemId = ItemId, experience = id });
        }

        private async Task ShowExperiencesAsync(IReadOnlyList<Guid> own, Guid? current)
        {
            var ids = ExperienceChoices(own, current);
            try
            {
                await _owner.ResolveExperiencesAsync(ids, _owner.SessionToken).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Shown by their ids
            }

            var items = ids.Select(_owner.ExperienceItemFor).ToArray();
            Experiences = items;
            SetExperience(items.FirstOrDefault(item => item.Id == current));
        }

        /// <summary>The script's own experience first, as the official list has it, even when the user does not contribute to it.</summary>
        internal static IReadOnlyList<Guid> ExperienceChoices(IReadOnlyList<Guid> own, Guid? current) =>
            (current is { } id ? own.Prepend(id) : own).Where(static choice => choice != Guid.Empty).Distinct().ToArray();

        /// <summary>The experience to save with. Asks again when it is not known, and rather fails than takes it away.</summary>
        private async Task<Guid> ExperienceForSaveAsync(SecondLifeClient client, ObjectScriptTarget live)
        {
            if (_isExperienceKnown == false)
            {
                await ReadExperienceAsync(client, live).ConfigureAwait(true);
                OnPropertyChanged(nameof(CanUseExperience));
                OnPropertyChanged(nameof(ExperienceHelp));
            }

            return _experience?.Id ?? Guid.Empty;
        }
    }
}
