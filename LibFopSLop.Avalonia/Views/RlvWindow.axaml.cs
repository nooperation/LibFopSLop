using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>What RLV scripts have in force, and a console to try commands (<see cref="RlvWindowViewModel"/>).</summary>
    public partial class RlvWindow : Window
    {
        private readonly RlvWindowViewModel? _model;

        public RlvWindow()
        {
            InitializeComponent();
        }

        public RlvWindow(RlvWindowViewModel model)
            : this()
        {
            _model = model;
            DataContext = model;
            CommandBox.AddHandler(KeyDownEvent, OnCommandKeyDown, RoutingStrategies.Tunnel);
            model.ConsoleLines.CollectionChanged += (_, _) =>
            {
                if (model.ConsoleLines.Count > 0)
                {
                    ConsoleList.ScrollIntoView(model.ConsoleLines.Count - 1);
                }
            };
        }

        private void OnCommandKeyDown(object? sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Enter:
                    Run();
                    break;
                case Key.Up:
                    _model?.MoveHistory(-1);
                    CommandBox.CaretIndex = CommandBox.Text?.Length ?? 0;
                    break;
                case Key.Down:
                    _model?.MoveHistory(1);
                    CommandBox.CaretIndex = CommandBox.Text?.Length ?? 0;
                    break;
                default:
                    return;
            }

            e.Handled = true;
        }

        private void OnRunClick(object? sender, RoutedEventArgs e)
        {
            Run();
        }

        private void Run()
        {
            if (_model is not null)
            {
                _ = _model.RunAsync();
            }
        }

        private void OnClearClick(object? sender, RoutedEventArgs e)
        {
            _model?.ClearConsole();
        }

        private async void OnCopyClick(object? sender, RoutedEventArgs e)
        {
            if (_model is null || Clipboard is not { } clipboard)
            {
                return;
            }

            try
            {
                await clipboard.SetTextAsync(_model.CopyText());
            }
            catch (Exception)
            {
                // Another program holds the clipboard
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
