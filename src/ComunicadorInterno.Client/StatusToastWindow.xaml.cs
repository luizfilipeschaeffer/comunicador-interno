using System.Windows;
using System.Windows.Threading;

namespace ComunicadorInterno.Client;

public partial class StatusToastWindow : Window
{
    public StatusToastWindow(string title, string body, int autoCloseMs = 2500)
    {
        InitializeComponent();
        TitleText.Text = title;
        BodyText.Text = body;

        Loaded += (_, _) =>
        {
            var work = SystemParameters.WorkArea;
            Left = work.Right - ActualWidth - 12;
            Top = work.Bottom - ActualHeight - 12;
        };

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(autoCloseMs) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Close();
        };
        timer.Start();
    }

    public static void ShowOnline(string serverUrl, string personName)
    {
        var toast = new StatusToastWindow(
            "Online",
            personName,
            autoCloseMs: 2500);
        toast.Show();
    }

    public static void ShowSearching()
    {
        var toast = new StatusToastWindow(
            "Conectando…",
            "Procurando servidor",
            autoCloseMs: 1800);
        toast.Show();
    }

    public static void ShowAlreadyRunning(string personName)
    {
        var toast = new StatusToastWindow(
            "Já em execução",
            personName,
            autoCloseMs: 2200);
        toast.Show();
    }
}
