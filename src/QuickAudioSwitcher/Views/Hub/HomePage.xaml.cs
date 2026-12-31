using System.Windows;
using System.Windows.Controls;
using QuickAudioSwitcher.ViewModels;

namespace QuickAudioSwitcher.Views.Hub
{
    public partial class HomePage : UserControl
    {
        public HomePage()
        {
            InitializeComponent();
        }

        private void OnManageProfilesClick(object sender, RoutedEventArgs e)
        {
            if (DataContext is HubViewModel vm)
            {
                vm.CurrentPage = HubPage.GameProfiles;
            }
        }

        private void OnOpenMousePageClick(object sender, RoutedEventArgs e)
        {
            if (DataContext is HubViewModel vm)
            {
                vm.CurrentPage = HubPage.Mouse;
            }
        }
    }
}
