using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// Adjust Content Permissions (llfloaterbulkpermission.cpp, floater_bulk_perms.xml), opened from the editor's
    /// Content tab like LLPanelContents::onClickPermissions. Settings persist as the official BulkChange* settings;
    /// clearing next-owner Copy forces Transfer on (onCommitCopy, fair use).
    /// </summary>
    public partial class BulkPermissionsWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly IReadOnlyList<Guid> _rootIds = [];
        private readonly CheckBox[] _typeChecks = [];
        private readonly ObservableCollection<string> _output = [];
        private CancellationTokenSource? _run;

        public BulkPermissionsWindow()
        {
            InitializeComponent();
        }

        public BulkPermissionsWindow(MainViewModel owner, IReadOnlyList<Guid> rootIds, string name)
            : this()
        {
            _owner = owner;
            _rootIds = rootIds;
            HeadingText.Text = $"Adjust content permissions: {name}";
            OutputList.ItemsSource = _output;
            _output.CollectionChanged += (_, _) => OutputList.ScrollIntoView(Math.Max(0, _output.Count - 1));
            var settings = owner.BulkPermissionSettings;
            _typeChecks = BulkPermissionTypes.All.Select((entry, index) => new CheckBox
            {
                Content = entry.Label,
                IsChecked = (settings.TypeMask & (1 << index)) != 0,
                Margin = new global::Avalonia.Thickness(0, 0, 14, 4),
            }).ToArray();
            foreach (var check in _typeChecks)
            {
                TypePanel.Children.Add(check);
            }

            GroupShareCheck.IsChecked = settings.ShareWithGroup;
            EveryoneCopyCheck.IsChecked = settings.EveryoneCopy;
            NextModifyCheck.IsChecked = settings.NextOwnerModify;
            NextCopyCheck.IsChecked = settings.NextOwnerCopy;
            NextTransferCheck.IsChecked = settings.NextOwnerTransfer;
            ApplyFairUse();
            Closed += (_, _) => _run?.Cancel();
        }

        private BulkPermissionOptions CurrentOptions()
        {
            var mask = 0;
            for (var index = 0; index < _typeChecks.Length; index++)
            {
                if (_typeChecks[index].IsChecked == true)
                {
                    mask |= 1 << index;
                }
            }

            return new BulkPermissionOptions(mask, GroupShareCheck.IsChecked == true, EveryoneCopyCheck.IsChecked == true,
                NextModifyCheck.IsChecked == true, NextCopyCheck.IsChecked == true, NextTransferCheck.IsChecked == true);
        }

        private void ApplyFairUse()
        {
            var copyable = NextCopyCheck.IsChecked == true;
            if (copyable == false)
            {
                NextTransferCheck.IsChecked = true;
            }

            NextTransferCheck.IsEnabled = copyable;
        }

        private void OnNextCopyClick(object? sender, RoutedEventArgs e) => ApplyFairUse();

        private void OnAllClick(object? sender, RoutedEventArgs e) => SetAll(true);

        private void OnClearClick(object? sender, RoutedEventArgs e) => SetAll(false);

        private void SetAll(bool value)
        {
            foreach (var check in _typeChecks)
            {
                check.IsChecked = value;
            }
        }

        private async Task ApplyAsync()
        {
            if (_owner is null || _run is not null)
            {
                return;
            }

            var options = CurrentOptions();
            _owner.BulkPermissionSettings = options;
            _output.Clear();
            _run = new CancellationTokenSource();
            OkButton.IsEnabled = ApplyButton.IsEnabled = false;
            try
            {
                var outcome = await _owner.ApplyBulkPermissionsAsync(_rootIds, options, new Progress<string>(line => _output.Add(line)), _run.Token);
                if (outcome.Objects > 0)
                {
                    _output.Add($"{outcome.Confirmed} of {outcome.Sent} changes confirmed; {outcome.Unchanged} already set; {outcome.Skipped} not yours to change"
                        + (outcome.Failed > 0 ? $"; {outcome.Failed} objects failed." : "."));
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (InvalidOperationException exception)
            {
                _output.Add(exception.Message);
            }
            finally
            {
                _run = null;
                OkButton.IsEnabled = ApplyButton.IsEnabled = true;
            }
        }

        private async void OnApplyClick(object? sender, RoutedEventArgs e) => await ApplyAsync();

        private async void OnOkClick(object? sender, RoutedEventArgs e)
        {
            await ApplyAsync();
            Close();
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is not null)
            {
                _owner.BulkPermissionSettings = CurrentOptions();
            }

            Close();
        }
    }
}
