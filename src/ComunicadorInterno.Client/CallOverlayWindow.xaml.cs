using System.Windows;
using System.Windows.Input;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

public partial class CallOverlayWindow : Window
{
    public CallOverlayWindow(CallEventDto call)
    {
        InitializeComponent();
        FromText.Text = call.FromName;
        TitleText.Text = call.MessageTitle;
        BodyText.Text = call.MessageBody;
        Loaded += (_, _) =>
        {
            WindowState = WindowState.Maximized;
            Activate();
            Topmost = true;
        };
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is Key.Escape or Key.Enter)
            Close();
    }
}
