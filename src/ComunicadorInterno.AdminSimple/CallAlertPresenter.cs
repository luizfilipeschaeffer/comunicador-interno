using ComunicadorInterno.Shared;
using Forms = System.Windows.Forms;

namespace ComunicadorInterno.AdminSimple;

public static class CallAlertPresenter
{
    public static void Show(CallEventDto call, Action<string> onResponded)
    {
        var windows = new List<CallOverlayWindow>();
        var done = false;

        void Respond(string response)
        {
            if (done) return;
            done = true;
            foreach (var w in windows.ToArray())
            {
                try { w.Close(); } catch { /* ignore */ }
            }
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
