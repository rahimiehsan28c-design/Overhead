using System.Windows;
using System.Windows.Input;

namespace Overhead;

public partial class OverlayWindow : Window
{
    public OverlayWindow() => InitializeComponent();
    private void OnDrag(object sender, MouseButtonEventArgs e) { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); }
    private void OnOpen(object sender, RoutedEventArgs e) => App.ShowFromTray();
    private void OnClose(object sender, RoutedEventArgs e) => App.ToggleOverlay();
}
