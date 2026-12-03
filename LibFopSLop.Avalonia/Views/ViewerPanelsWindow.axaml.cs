using Avalonia.Controls;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class ViewerPanelsWindow : Window
    {
        public ViewerPanelsWindow()
        {
            InitializeComponent();
        }

        public ViewerPanelsWindow(MainViewModel owner)
            : this()
        {
            DataContext = owner;
        }

        public void SelectTab(int index)
        {
            if (index >= 0 && index < Tabs.Items.Count)
            {
                Tabs.SelectedIndex = index;
            }
        }
    }
}
