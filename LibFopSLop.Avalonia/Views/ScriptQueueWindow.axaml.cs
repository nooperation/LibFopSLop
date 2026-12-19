using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Script queue progress (SQ1, <c>LLFloaterScriptQueue</c>); follows the newest line.</summary>
    public partial class ScriptQueueWindow : Window
    {
        public ScriptQueueWindow()
        {
            InitializeComponent();
        }

        public ScriptQueueWindow(ScriptQueueViewModel queue)
            : this()
        {
            Queue = queue;
            DataContext = queue;
            queue.Messages.CollectionChanged += (_, _) =>
            {
                if (queue.Messages.Count > 0)
                {
                    MessageList.ScrollIntoView(queue.Messages.Count - 1);
                }
            };
        }

        public ScriptQueueViewModel? Queue { get; }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}
