using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>An optional picture, entered by its id. An id this resident may not see stays hidden and in use until another is typed or it is removed.</summary>
    public sealed class AssetIdField : ObservableObject
    {
        private readonly string _label;
        private string _text = string.Empty;
        private Guid _hidden;

        public AssetIdField(string label)
        {
            _label = label;
            RemoveCommand = new RelayCommand(() => Show(Guid.Empty, mayShow: true));
        }

        public string Text
        {
            get => _text;
            set => SetProperty(ref _text, value ?? string.Empty);
        }

        public string? Hint => _hidden == Guid.Empty ? null : ShownAssetId.HiddenText;

        public RelayCommand RemoveCommand { get; }

        public void Show(Guid id, bool mayShow)
        {
            _hidden = mayShow ? Guid.Empty : id;
            OnPropertyChanged(nameof(Hint));
            Text = mayShow && id != Guid.Empty ? id.ToString("D") : string.Empty;
        }

        /// <summary>The id to save, empty for none.</summary>
        public Guid Read()
        {
            if (string.IsNullOrWhiteSpace(Text))
            {
                return _hidden;
            }

            if (Guid.TryParseExact(Text.Trim(), "D", out var id) == false || id == Guid.Empty)
            {
                throw new InvalidOperationException($"{_label} must be a valid UUID or left empty.");
            }

            return id;
        }
    }
}
