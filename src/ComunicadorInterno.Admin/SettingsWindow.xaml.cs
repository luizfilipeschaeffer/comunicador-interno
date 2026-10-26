using System.Windows;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Admin;

public partial class SettingsWindow : Window
{
    private readonly LocalIdentity _identity;
    private readonly Action<bool> _applyAutostart;
    private readonly Action _applyGridDisplay;
    private readonly string _appName;
    private bool _ready;

    public SettingsWindow(
        LocalIdentity identity,
        string appName,
        string connectionStatus,
        Action<bool> applyAutostart,
        Action applyGridDisplay)
    {
        InitializeComponent();
        _identity = identity;
        _appName = appName;
        _applyAutostart = applyAutostart;
        _applyGridDisplay = applyGridDisplay;
        StatusText.Text = string.IsNullOrWhiteSpace(connectionStatus) ? "—" : connectionStatus;
        AutostartCheck.IsChecked = identity.StartWithWindows;
        ShowEquipmentCheck.IsChecked = identity.ShowEquipmentOnGrid;
        ShowVersionCheck.IsChecked = identity.ShowClientVersionOnGrid;
        ShowExtensionCheck.IsChecked = identity.ShowExtensionOnGrid;
        _ready = true;
    }

    public void SetConnectionStatus(string status) =>
        StatusText.Text = string.IsNullOrWhiteSpace(status) ? "—" : status;

    private void Autostart_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _identity.StartWithWindows = AutostartCheck.IsChecked == true;
        LocalStore.Save(_appName, _identity);
        _applyAutostart(_identity.StartWithWindows);
    }

    private void GridDisplay_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _identity.ShowEquipmentOnGrid = ShowEquipmentCheck.IsChecked == true;
        _identity.ShowClientVersionOnGrid = ShowVersionCheck.IsChecked == true;
        _identity.ShowExtensionOnGrid = ShowExtensionCheck.IsChecked == true;
        LocalStore.Save(_appName, _identity);
        _applyGridDisplay();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
