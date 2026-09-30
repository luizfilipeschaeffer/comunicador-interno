using ComunicadorInterno.Shared;
using Forms = System.Windows.Forms;

namespace ComunicadorInterno.Client;

public static class CallAlertPresenter
{
    private static int _openCount;

    public static bool HasOpenAlerts => Volatile.Read(ref _openCount) > 0;

    public static void Show(CallEventDto call, Action<string> onResponded)
    {
        var windows = new List<CallOverlayWindow>();
        var done = false;
        Interlocked.Increment(ref _openCount);

        void Respond(string response)
        {
            if (done) return;
            done = true;
            foreach (var w in windows.ToArray())
            {
                try { w.Close(); } catch { /* ignore */ }
            }
            Interlocked.Decrement(ref _openCount);
            onResponded(response);
        }

        foreach (var screen in Forms.Screen.AllScreens)
        {
            var window = new CallOverlayWindow(call, screen, Respond);
            windows.Add(window);
            window.Show();
        }
    }
}
