using System.Windows;
using System.Windows.Controls;
using QuickAudioSwitcher.ViewModels;

namespace QuickAudioSwitcher.Views.Flyout
{
    public partial class FlyoutFocusSubView : UserControl
    {
        public FlyoutFocusSubView()
        {
            InitializeComponent();
        }

        private void OnBackClick(object sender, RoutedEventArgs e)
        {
            (DataContext as FlyoutViewModel)?.NavigateBack();
        }
    }
}
