using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Shows and edits the allow and block lists for supplied addresses (UF1). Changes are saved at once.</summary>
    public partial class UrlRulesWindow : Window
    {
        private static readonly (string Text, bool Allow, UrlUse Use)[] Actions =
        [
            ("Block everywhere", false, UrlUse.Music),
            ("Allow parcel music", true, UrlUse.Music),
            ("Allow links I click", true, UrlUse.WebLink),
            ("Allow pages objects open", true, UrlUse.RequestedPage),
        ];

        private readonly MainViewModel? _owner;

        public UrlRulesWindow()
        {
            InitializeComponent();
        }

        public UrlRulesWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            ActionBox.ItemsSource = Actions.Select(action => action.Text).ToArray();
            ActionBox.SelectedIndex = 0;
            owner.UrlRulesChanged += OnRulesChanged;
            Closed += (_, _) => owner.UrlRulesChanged -= OnRulesChanged;
            Refresh();
        }

        internal static string Describe(UrlRule rule)
        {
            var action = Actions.First(entry => entry.Allow == rule.Allow && (rule.Allow == false || entry.Use == rule.Use)).Text;
            return rule.Scope == UrlRuleScope.Domain
                ? $"{action}: {rule.Pattern} and everything under it"
                : $"{action}: {rule.Pattern} (this exact address)";
        }

        private void OnRulesChanged(object? sender, EventArgs e) => Refresh();

        private void Refresh()
        {
            if (_owner is null)
            {
                return;
            }

            RulesList.Items.Clear();
            foreach (var rule in _owner.Settings.UrlRules.OrderBy(rule => rule.Allow).ThenBy(rule => rule.Pattern, StringComparer.OrdinalIgnoreCase))
            {
                var text = Describe(rule);
                var item = new ListBoxItem { Content = new TextBlock { Text = text, TextWrapping = global::Avalonia.Media.TextWrapping.Wrap }, Tag = rule };
                AutomationProperties.SetName(item, text);
                RulesList.Items.Add(item);
            }

            RemoveButton.IsEnabled = false;
            if (_owner.Settings.UrlRules.Count == 0)
            {
                StatusText.Text = "No rules yet. You are asked about every address.";
            }
        }

        private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            RemoveButton.IsEnabled = RulesList.SelectedItems?.Count > 0;
        }

        private void OnAdd(object? sender, RoutedEventArgs e)
        {
            if (_owner is null)
            {
                return;
            }

            var action = Actions[Math.Clamp(ActionBox.SelectedIndex, 0, Actions.Length - 1)];
            if (UrlRules.Parse(PatternBox.Text, action.Allow, action.Use) is not { } rule)
            {
                StatusText.Text = "Enter a domain such as example.com, or a full address that starts with http:// or https://.";
                return;
            }

            _owner.AddUrlRule(rule);
            PatternBox.Text = string.Empty;
            StatusText.Text = "Added. " + Describe(rule) + ".";
        }

        private void OnRemove(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || RulesList.SelectedItems is not { Count: > 0 } selected)
            {
                return;
            }

            var rules = selected.OfType<ListBoxItem>().Select(item => item.Tag).OfType<UrlRule>().ToArray();
            var index = RulesList.SelectedIndex;
            _owner.RemoveUrlRules(rules);
            RulesList.ChooseNear(index);
            StatusText.Text = rules.Length == 1 ? "Removed one rule." : $"Removed {rules.Length} rules.";
        }

        private void OnClose(object? sender, RoutedEventArgs e) => Close();
    }
}
