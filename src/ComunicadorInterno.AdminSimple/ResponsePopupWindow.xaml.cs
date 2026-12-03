using System.Windows;
using System.Windows.Threading;

namespace ComunicadorInterno.AdminSimple;

public partial class ResponsePopupWindow : Window
{
    private readonly DispatcherTimer _timer;
    private int _secondsLeft = 5;

    public ResponsePopupWindow(string header, string body)
    {
        InitializeComponent();
        HeaderText.Text = header;
        BodyText.Text = body;
        CountdownText.Text = _secondsLeft.ToString();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += Timer_Tick;
        Loaded += (_, _) => _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    public static void Show(Window? owner, string header, string body)
    {
        var popup = new ResponsePopupWindow(header, body);
        if (owner is not null)
            popup.Owner = owner;
        popup.ShowDialog();
    }

    private void Timer_Tick(object? sender, EventArgs e)
    {
        _secondsLeft--;
        if (_secondsLeft <= 0)
        {
            _timer.Stop();
            Close();
            return;
        }

        CountdownText.Text = _secondsLeft.ToString();
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => Close();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
