using System.Windows;
using System.Windows.Controls;
using QuickAudioSwitcher.ViewModels;

namespace QuickAudioSwitcher.Views.Flyout
{
    public partial class FlyoutDoctorSubView : UserControl
    {
        public FlyoutDoctorSubView()
        {
            InitializeComponent();
        }

        private FlyoutViewModel? ViewModel => DataContext as FlyoutViewModel;

        private void OnBackClick(object sender, RoutedEventArgs e)
        {
            ViewModel?.NavigateBack();
        }

        private void OnRescanClick(object sender, RoutedEventArgs e)
        {
            ViewModel?.RunAudioDoctorScan();
        }

        private void OnFixItemClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: AudioDoctorIssueItem item })
            {
                ViewModel?.FixAudioDoctorIssue(item);
            }
        }

        private void OnFixAllClick(object sender, RoutedEventArgs e)
        {
            ViewModel?.FixAllAudioDoctorIssues();
        }
    }
}
