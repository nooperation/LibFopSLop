using System.Globalization;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Chat translation (floater_translation_settings.xml).</summary>
    public sealed partial class PreferencesViewModel
    {
        private int _translationServiceIndex;
        private int _translationLanguageIndex;
        private string _translationKey = string.Empty;
        private string _translationAddress = string.Empty;
        private string _translationRegion = string.Empty;
        private string _translationStatus = string.Empty;
        private bool _translateChat;
        private bool _translateInstantMessages;
        private bool _translateObjectChat;
        private bool _isTestingTranslation;

        public IReadOnlyList<string> TranslationServiceOptions { get; } = ["None", "Google Translate", "Microsoft Azure Translator", "DeepL"];

        public IReadOnlyList<string> TranslationLanguageOptions { get; } =
            ["The language of this computer", .. ChatTranslator.Languages.Select(static language => language.Name)];

        public int TranslationServiceIndex
        {
            get => _translationServiceIndex;
            set
            {
                if (value >= 0 && SetProperty(ref _translationServiceIndex, value))
                {
                    OnPropertyChanged(nameof(HasTranslationService));
                    OnPropertyChanged(nameof(IsAzureTranslation));
                }
            }
        }

        public bool HasTranslationService => _translationServiceIndex > 0;

        public bool IsAzureTranslation => _translationServiceIndex == (int)ChatTranslationService.Azure;

        public int TranslationLanguageIndex { get => _translationLanguageIndex; set => SetProperty(ref _translationLanguageIndex, Math.Max(0, value)); }
        public string TranslationKey { get => _translationKey; set => SetProperty(ref _translationKey, value ?? string.Empty); }
        public string TranslationAddress { get => _translationAddress; set => SetProperty(ref _translationAddress, value ?? string.Empty); }
        public string TranslationRegion { get => _translationRegion; set => SetProperty(ref _translationRegion, value ?? string.Empty); }
        public string TranslationStatus { get => _translationStatus; private set => SetProperty(ref _translationStatus, value); }
        public bool TranslateChat { get => _translateChat; set => SetProperty(ref _translateChat, value); }
        public bool TranslateInstantMessages { get => _translateInstantMessages; set => SetProperty(ref _translateInstantMessages, value); }
        public bool TranslateObjectChat { get => _translateObjectChat; set => SetProperty(ref _translateObjectChat, value); }
        public bool CanTestTranslation => _isTestingTranslation == false;

        private int _scriptLanguageIndex;
        private bool _scriptLanguageIsPublic;

        /// <summary>The first entry is the language of the computer.</summary>
        public IReadOnlyList<string> ScriptLanguages { get; } = ["The language of this computer", .. ChatTranslator.Languages.Select(static language => language.Name)];
        public int ScriptLanguageIndex { get => _scriptLanguageIndex; set => SetProperty(ref _scriptLanguageIndex, Math.Max(0, value)); }
        public bool ScriptLanguageIsPublic { get => _scriptLanguageIsPublic; set => SetProperty(ref _scriptLanguageIsPublic, value); }

        private string _externalEditor = string.Empty;

        /// <summary>The command that opens a script in another program.</summary>
        public string ExternalEditor { get => _externalEditor; set => SetProperty(ref _externalEditor, value ?? string.Empty); }

        private decimal? _editorLinkPort;

        /// <summary>Where Visual Studio Code finds the viewer; the next time something is opened there.</summary>
        public decimal? EditorLinkPort { get => _editorLinkPort; set => SetProperty(ref _editorLinkPort, value); }

        private string TranslationLanguage => _translationLanguageIndex > 0 ? ChatTranslator.Languages[_translationLanguageIndex - 1].Code : string.Empty;

        /// <summary>Has the service translate one fixed sentence with what is entered now.</summary>
        public async Task TestTranslationAsync()
        {
            if (_isTestingTranslation)
            {
                return;
            }

            var account = new ChatTranslationAccount(
                (ChatTranslationService)_translationServiceIndex,
                TranslationKey.Trim(),
                MainViewModel.ResolveTranslationLanguage(TranslationLanguage, CultureInfo.CurrentUICulture),
                TranslationAddress,
                TranslationRegion.Trim());
            if (account.IsComplete == false)
            {
                TranslationStatus = "Enter the key of your account with the service.";
                return;
            }

            _isTestingTranslation = true;
            OnPropertyChanged(nameof(CanTestTranslation));
            TranslationStatus = "Asking the service…";
            try
            {
                using var translator = new ChatTranslator();
                var sentence = ChatTranslator.IsSameLanguage(account.Language, "es") ? "Good morning, how are you?" : "Buenos días, ¿cómo estás?";
                var translation = await translator.TranslateAsync(account, sentence, CancellationToken.None).ConfigureAwait(true);
                TranslationStatus = $"It works. “{sentence}” is “{translation.Text}”.";
            }
            catch (ChatTranslationException exception)
            {
                TranslationStatus = exception.Message;
            }
            finally
            {
                _isTestingTranslation = false;
                OnPropertyChanged(nameof(CanTestTranslation));
            }
        }

        private void LoadTranslation(ViewerSettings settings)
        {
            _translationServiceIndex = (int)settings.ChatTranslationService;
            for (var index = 0; index < ChatTranslator.Languages.Count; index++)
            {
                if (ChatTranslator.Languages[index].Code == settings.ChatTranslationLanguage)
                {
                    _translationLanguageIndex = index + 1;
                }

                if (ChatTranslator.Languages[index].Code == settings.ScriptLanguage)
                {
                    _scriptLanguageIndex = index + 1;
                }
            }

            _scriptLanguageIsPublic = settings.ScriptLanguageIsPublic;
            _externalEditor = settings.ExternalEditor;
            _editorLinkPort = settings.EditorLinkPort;
            _translationKey = CredentialProtector.Unprotect(settings.ProtectedChatTranslationKey) ?? string.Empty;
            _translationAddress = settings.ChatTranslationAddress;
            _translationRegion = settings.ChatTranslationRegion;
            _translateChat = settings.TranslateChat;
            _translateInstantMessages = settings.TranslateInstantMessages;
            _translateObjectChat = settings.TranslateObjectChat;
        }

        private void ApplyTranslation(ViewerSettings settings)
        {
            settings.ChatTranslationService = (ChatTranslationService)TranslationServiceIndex;
            settings.ChatTranslationLanguage = TranslationLanguage;
            settings.ScriptLanguage = _scriptLanguageIndex > 0 ? ChatTranslator.Languages[_scriptLanguageIndex - 1].Code : string.Empty;
            settings.ScriptLanguageIsPublic = ScriptLanguageIsPublic;
            settings.ExternalEditor = ExternalEditor.Trim();
            settings.EditorLinkPort = Math.Clamp((int)(EditorLinkPort ?? EditorLink.EditorLinkServer.DefaultPort), 1024, 65535);
            settings.ProtectedChatTranslationKey = TranslationKey.Trim().Length == 0 ? null : CredentialProtector.Protect(TranslationKey.Trim());
            settings.ChatTranslationAddress = TranslationAddress.Trim();
            settings.ChatTranslationRegion = TranslationRegion.Trim();
            settings.TranslateChat = TranslateChat;
            settings.TranslateInstantMessages = TranslateInstantMessages;
            settings.TranslateObjectChat = TranslateObjectChat;
        }
    }
}
