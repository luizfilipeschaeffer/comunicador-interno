using System.Windows;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Admin;

public partial class SettingsWindow : Window
{
    private readonly LocalIdentity _identity;
    private readonly Action<bool> _applyAutostart;
    private readonly string _appName;
    private bool _ready;

    public SettingsWindow(LocalIdentity identity, string appName, string connectionStatus, Action<bool> applyAutostart)
    {
        InitializeComponent();
        _identity = identity;
        _appName = appName;
        _applyAutostart = applyAutostart;
        StatusText.Text = string.IsNullOrWhiteSpace(connectionStatus) ? "—" : connectionStatus;
        AutostartCheck.IsChecked = identity.StartWithWindows;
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

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
