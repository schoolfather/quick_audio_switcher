using System.Windows;
using System.Windows.Controls;
using QuickAudioSwitcher.ViewModels;

namespace QuickAudioSwitcher.Views.Flyout
{
    public partial class FlyoutEqProfileSubView : UserControl
    {
        public FlyoutEqProfileSubView()
        {
            InitializeComponent();
        }

        private FlyoutViewModel? ViewModel => DataContext as FlyoutViewModel;

        private void OnBackClick(object sender, RoutedEventArgs e)
        {
            ViewModel?.NavigateBack();
        }

        private void OnEqPresetClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string presetId })
            {
                ViewModel?.ApplyDspEqPreset(presetId);
            }
        }

        private void OnProfilePillClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string profileId })
            {
                ViewModel?.ActivateProfile(profileId);
            }
        }
    }
}
