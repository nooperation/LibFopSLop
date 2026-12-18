using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// The Script Debug window (official <c>LLFloaterScriptDebug</c>): "All" plus one entry per object, each a read-only log
    /// that follows new lines.
    /// </summary>
    public partial class ScriptDebugWindow : Window
    {
        private readonly ScriptDebugViewModel? _viewModel;
        private ScriptDebugSource? _watched;

        public ScriptDebugWindow()
        {
            InitializeComponent();
        }

        public ScriptDebugWindow(ScriptDebugViewModel viewModel)
            : this()
        {
            _viewModel = viewModel;
            DataContext = viewModel;
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
            Watch(viewModel.SelectedSource);
            Closed += (_, _) =>
            {
                viewModel.PropertyChanged -= OnViewModelPropertyChanged;
                Watch(null);
            };
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ScriptDebugViewModel.SelectedSource))
            {
                Watch(_viewModel?.SelectedSource);
                ScrollToEnd();
            }
        }

        private void Watch(ScriptDebugSource? source)
        {
            if (_watched is not null)
            {
                _watched.PropertyChanged -= OnSourcePropertyChanged;
            }

            _watched = source;
            if (_watched is not null)
            {
                _watched.PropertyChanged += OnSourcePropertyChanged;
            }
        }

        private void OnSourcePropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ScriptDebugSource.Text))
            {
                ScrollToEnd();
            }
        }

        private void ScrollToEnd()
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (LogText.Text is { Length: > 0 } text)
                {
                    LogText.CaretIndex = text.Length;
                }
            }, DispatcherPriority.Background);
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
