using System.Numerics;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Shapes the particles of an own object in the world and writes the script for them.</summary>
    public partial class ParticleEditorWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly ParticleEditorViewModel? _editor;
        private ColorPickerWindow? _colorPicker;

        public ParticleEditorWindow()
        {
            InitializeComponent();
        }

        public ParticleEditorWindow(MainViewModel owner, Guid objectId, string objectName)
            : this()
        {
            _owner = owner;
            _editor = new ParticleEditorViewModel(owner, objectId, objectName);
            ObjectId = objectId;
            DataContext = _editor;
            Title = _editor.Title;
            Closed += (_, _) =>
            {
                _colorPicker?.Close(false);
                _editor.Close();
            };
        }

        public Guid ObjectId { get; }

        public ParticleEditorViewModel? Editor => _editor;

        private void OnTemplateChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (TemplateBox.SelectedItem is ParticleChoice<SimParticleSystem?> choice)
            {
                _editor?.Use(choice.Value);
            }
        }

        private async void OnSaveClick(object? sender, RoutedEventArgs e)
        {
            if (_editor is not null)
            {
                await _editor.SaveAsync();
            }
        }

        private async void OnStopClick(object? sender, RoutedEventArgs e)
        {
            if (_editor is not null)
            {
                await _editor.StopAsync();
            }
        }

        private async void OnCopyClick(object? sender, RoutedEventArgs e)
        {
            if (_editor is null || _owner is null || Clipboard is not { } clipboard)
            {
                return;
            }

            try
            {
                await clipboard.SetTextAsync(_editor.Script);
                _owner.Announcer.Announce("The script is on the clipboard.", AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                _owner.Announcer.Announce($"Could not copy the script: {exception.Message}", AnnouncementPriority.Assertive);
            }
        }

        private void OnPickTextureClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not null && _editor is { } editor)
            {
                new InventoryItemPickerWindow(_owner, InventoryPickKind.Texture, assetId => editor.Texture = assetId.ToString("D"), editor.Title).Show(this);
            }
        }

        /// <summary>A text that is no colour or id goes back to the one in use, with a word about it.</summary>
        private void OnTextLeft(object? sender, RoutedEventArgs e)
        {
            if (sender is TextBox { Tag: string field } box && _editor is { } editor)
            {
                box.Text = editor.Settle(field, box.Text ?? string.Empty);
            }
        }

        private void OnPickStartColorClick(object? sender, RoutedEventArgs e) => PickColor(start: true);

        private void OnPickEndColorClick(object? sender, RoutedEventArgs e) => PickColor(start: false);

        private void PickColor(bool start)
        {
            if (_owner is not { } owner || _editor is not { } editor)
            {
                return;
            }

            _colorPicker?.Close(false);
            var before = start ? editor.System.Particle.StartColor : editor.System.Particle.EndColor;
            _colorPicker = ColorPickerWindow.Open(this, owner, new Vector3(before.X, before.Y, before.Z), color => editor.SetColor(color, start));
            _colorPicker.Closed += (_, _) => _colorPicker = null;
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
