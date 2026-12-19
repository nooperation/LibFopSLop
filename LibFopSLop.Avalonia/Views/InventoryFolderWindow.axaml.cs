using Avalonia.Controls;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// A secondary single-folder inventory window (LLPanelMainInventory::newFolderWindow opens another inventory
    /// floater instance in single-folder mode). It shares the main window's inventory model, so its menus and commands
    /// are the main window's; the window owns only its root and history.
    /// </summary>
    public partial class InventoryFolderWindow : Window
    {
        public InventoryFolderWindow()
        {
            InitializeComponent();
        }

        public InventoryFolderWindow(IInventoryFolderHost host, InventoryFolderViewModel view)
            : this()
        {
            View = view;
            DataContext = view;
            Panel.Host = host;
            // The shared selection follows whichever inventory list was used last.
            Activated += (_, _) => Panel.PushSelection();
            Closed += (_, _) => view.Dispose();
        }

        public InventoryFolderViewModel? View { get; }

        public InventoryFolderPanel FolderPanel => Panel;
    }
}
