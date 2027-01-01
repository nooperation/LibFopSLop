using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>The quick switcher's box and list (<see cref="QuickSwitchViewModel"/>). Closes when it loses focus.</summary>
    public partial class QuickSwitchWindow : Window
    {
        private readonly QuickSwitchViewModel? _model;
        private bool _closing;

        public QuickSwitchWindow()
        {
            InitializeComponent();
        }

        public QuickSwitchWindow(QuickSwitchViewModel model)
            : this()
        {
            _model = model;
            DataContext = model;
            AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
            Opened += (_, _) => QueryBox.Focus();
            ResultList.SelectionChanged += (_, _) => SayAside.Say(QueryBox, () =>
                model.Selected is { } entry ? SayAside.Row(entry.AccessibleName, model.SelectedIndex, model.Results.Count)
                : model.Query.Length > 0 ? SayAside.Found(0) : string.Empty);
            Deactivated += (_, _) => CloseOnce();
        }

        /// <summary>Opens the selected entry after this window is gone, so what it opens can take the focus.</summary>
        public void OpenSelected()
        {
            var entry = _model?.Selected;
            CloseOnce();
            entry?.Open();
        }

        private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Escape:
                    CloseOnce();
                    break;
                case Key.Enter:
                    OpenSelected();
                    break;
                case Key.Down:
                    _model?.MoveSelection(1);
                    break;
                case Key.Up:
                    _model?.MoveSelection(-1);
                    break;
                default:
                    return;
            }

            e.Handled = true;
        }

        private void OnResultTapped(object? sender, TappedEventArgs e)
        {
            OpenSelected();
        }

        private void CloseOnce()
        {
            if (_closing == false)
            {
                _closing = true;
                Close();
            }
        }
    }
}
