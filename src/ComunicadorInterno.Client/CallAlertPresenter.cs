using ComunicadorInterno.Shared;
using Forms = System.Windows.Forms;

namespace ComunicadorInterno.Client;

public static class CallAlertPresenter
{
    private static int _openCount;
    private static readonly object Gate = new();
    private static readonly Dictionary<int, Action> Dismissers = new();

    public static bool HasOpenAlerts => Volatile.Read(ref _openCount) > 0;

    /// <summary>
    /// Abre o alerta em todas as telas. Retorna false se essa call já está na tela (reentrega).
    /// Se falhar ao abrir, fecha o que abriu e relança — o chamador não confirma "entregue".
    /// </summary>
    public static bool Show(CallEventDto call, Action<string> onResponded)
    {
        lock (Gate)
        {
            if (Dismissers.ContainsKey(call.CallId))
                return false;
        }

        var windows = new List<CallOverlayWindow>();
        var done = false;
        Interlocked.Increment(ref _openCount);

        void CloseAll()
        {
            if (done) return;
            done = true;
            lock (Gate) Dismissers.Remove(call.CallId);
            foreach (var w in windows.ToArray())
            {
                try { w.Close(); } catch { /* ignore */ }
            }
            Interlocked.Decrement(ref _openCount);
        }

        void Respond(string response)
        {
            CloseAll();
            onResponded(response);
        }

        lock (Gate) Dismissers[call.CallId] = CloseAll;

        try
        {
            foreach (var screen in Forms.Screen.AllScreens)
            {
                var window = new CallOverlayWindow(call, screen, Respond);
                windows.Add(window);
                window.Show();
            }

            if (windows.Count == 0)
                throw new InvalidOperationException("Nenhuma tela disponível para exibir o alerta.");
        }
        catch
        {
            CloseAll();
            throw;
        }

        return true;
    }

    public static void Dismiss(int callId)
    {
        Action? close;
        lock (Gate) Dismissers.TryGetValue(callId, out close);
        close?.Invoke();
    }
}
