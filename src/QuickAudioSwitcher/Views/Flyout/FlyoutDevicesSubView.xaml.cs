using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using QuickAudioSwitcher.ViewModels;

namespace QuickAudioSwitcher.Views.Flyout
{
    public partial class FlyoutDevicesSubView : UserControl
    {
        public FlyoutDevicesSubView()
        {
            InitializeComponent();
        }

        private FlyoutViewModel? ViewModel => DataContext as FlyoutViewModel;

        private void OnBackClick(object sender, RoutedEventArgs e)
        {
            ViewModel?.NavigateBack();
        }

        private void OnOutputDeviceClicked(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject dep)
            {
                var curr = dep;
                while (curr != null && curr != sender)
                {
                    if (curr is Button) return;
                    curr = System.Windows.Media.VisualTreeHelper.GetParent(curr);
                }
            }
            if (sender is FrameworkElement { DataContext: DeviceViewModel dev })
            {
                ViewModel?.SetDefaultOutputDevice(dev.Id);
            }
        }

        private void OnInputDeviceClicked(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject dep)
            {
                var curr = dep;
                while (curr != null && curr != sender)
                {
                    if (curr is Button) return;
                    curr = System.Windows.Media.VisualTreeHelper.GetParent(curr);
                }
            }
            if (sender is FrameworkElement { DataContext: DeviceViewModel dev })
            {
                ViewModel?.SetDefaultInputDevice(dev.Id);
            }
        }

        private void OnDeviceMuteClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string deviceId })
            {
                ViewModel?.ToggleMasterMute(deviceId);
            }
        }

        private void OnBtReconnectClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string deviceId })
            {
                ViewModel?.ReconnectBluetoothDevice(deviceId);
            }
            e.Handled = true;
        }
    }
}
