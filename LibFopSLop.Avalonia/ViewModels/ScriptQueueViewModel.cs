using System.Collections.ObjectModel;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// One script queue run (<c>LLFloaterScriptQueue</c>, floater_script_queue.xml): a title and the progress lines the
    /// official adds per object and script, ending with "Done.". Lines are appended on the UI thread.
    /// </summary>
    public sealed class ScriptQueueViewModel : ObservableObject
    {
        private bool _done;

        public ScriptQueueViewModel(string title)
        {
            Title = title;
        }

        public string Title { get; }

        public ObservableCollection<string> Messages { get; } = [];

        public bool Done
        {
            get => _done;
            private set => SetProperty(ref _done, value);
        }

        public void Add(string message)
        {
            Messages.Add(message);
        }

        public void Finish()
        {
            Messages.Add("Done.");
            Done = true;
        }
    }
}
