using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Fixed sky / water editor (EV2, <c>LLFloaterFixedEnvironment</c>).</summary>
    public partial class FixedEnvironmentEditorWindow : Window
    {
        public FixedEnvironmentEditorWindow()
        {
            InitializeComponent();
        }

        public FixedEnvironmentEditorWindow(FixedEnvironmentEditorViewModel editor)
            : this()
        {
            Editor = editor;
            editor.PromptNameAsync = async initial =>
                await new TextPromptWindow("Save settings as", "Name for the new settings item", initial).ShowDialog<string?>(this);
            DataContext = editor;
            Opened += async (_, _) => await editor.BeginAsync();
            Closed += (_, _) => editor.Close();
        }

        public FixedEnvironmentEditorViewModel? Editor { get; }

        /// <summary>Selects a tab by header (diagnostics).</summary>
        public bool SelectTab(string header) => FieldTabs.SelectTab(header);

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
