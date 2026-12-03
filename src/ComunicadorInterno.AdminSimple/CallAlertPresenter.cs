using ComunicadorInterno.Shared;
using Forms = System.Windows.Forms;

namespace ComunicadorInterno.AdminSimple;

public static class CallAlertPresenter
{
    private static readonly object Gate = new();
    private static readonly Dictionary<int, Action> Dismissers = new();

    public static void Show(CallEventDto call, Action<string> onResponded)
    {
        var windows = new List<CallOverlayWindow>();
        var done = false;

        void CloseAll()
        {
            if (done) return;
            done = true;
            lock (Gate) Dismissers.Remove(call.CallId);
            foreach (var w in windows.ToArray())
            {
                try { w.Close(); } catch { /* ignore */ }
            }
        }

        void Respond(string response)
        {
            CloseAll();
            onResponded(response);
        }

        lock (Gate) Dismissers[call.CallId] = CloseAll;

        foreach (var screen in Forms.Screen.AllScreens)
        {
            var window = new CallOverlayWindow(call, screen, Respond);
            windows.Add(window);
            window.Show();
        }
    }

    public static void Dismiss(int callId)
    {
        Action? close;
        lock (Gate) Dismissers.TryGetValue(callId, out close);
        close?.Invoke();
    }
}
