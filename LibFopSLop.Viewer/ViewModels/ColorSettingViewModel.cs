using Avalonia.Media;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One editable colour row in Preferences, with a live swatch and hex validation.</summary>
    public sealed class ColorSettingViewModel : ObservableObject
    {
        private readonly Action<string> _setter;
        private readonly string _defaultValue;
        private string _value;
        private IBrush _preview;
        private bool _isValid = true;

        public ColorSettingViewModel(string label, string helpText, string value, string defaultValue, Action<string> setter)
        {
            Label = label;
            HelpText = helpText;
            _value = value;
            _defaultValue = defaultValue;
            _setter = setter;
            _preview = CreatePreview(value);
        }

        public string Label { get; }
        public string HelpText { get; }

        public string Value
        {
            get => _value;
            set
            {
                if (SetProperty(ref _value, value))
                {
                    UpdatePreview();
                }
            }
        }

        public IBrush Preview
        {
            get => _preview;
            private set => SetProperty(ref _preview, value);
        }

        public bool IsValid
        {
            get => _isValid;
            private set
            {
                if (SetProperty(ref _isValid, value))
                {
                    OnPropertyChanged(nameof(InvalidText));
                    OnPropertyChanged(nameof(HasInvalidText));
                }
            }
        }

        public string AccessibleName => $"{Label} color";
        public string? InvalidText => IsValid == true ? null : "Use #RRGGBB or #AARRGGBB.";
        public bool HasInvalidText => IsValid == false;

        /// <summary>Validates and normalises the text, then writes it to the palette copy.</summary>
        public bool Commit()
        {
            if (PaletteColor.TryParse(Value, out var color) == false)
            {
                return false;
            }

            var normalized = PaletteColor.Format(color);
            if (normalized != _value)
            {
                _value = normalized;
                OnPropertyChanged(nameof(Value));
            }

            UpdatePreview();
            _setter(normalized);
            return true;
        }

        public void Reset()
        {
            Value = _defaultValue;
        }

        private void UpdatePreview()
        {
            if (PaletteColor.TryParse(Value, out var color) == true)
            {
                IsValid = true;
                Preview = new SolidColorBrush(color);
            }
            else
            {
                IsValid = false;
                Preview = new SolidColorBrush(Colors.Transparent);
            }
        }

        private static IBrush CreatePreview(string value)
        {
            return PaletteColor.TryParse(value, out var color) == true
                ? new SolidColorBrush(color)
                : new SolidColorBrush(Colors.Transparent);
        }
    }
}
