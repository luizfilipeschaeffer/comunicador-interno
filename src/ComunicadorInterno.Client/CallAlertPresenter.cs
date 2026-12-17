using System.IO;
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
        UpdateAlertFlag();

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
            UpdateAlertFlag();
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

    /// <summary>
    /// incoming\alert-open.flag existe enquanto há alerta na tela: o update SYSTEM espera
    /// (máx. 5 min) para não matar o agente com mensagem sem resposta.
    /// </summary>
    private static void UpdateAlertFlag()
    {
        try
        {
            var flag = Path.Combine(ClientServiceConstants.IncomingDir, "alert-open.flag");
            if (HasOpenAlerts)
                File.WriteAllText(flag, DateTimeOffset.UtcNow.ToString("O"));
            else if (File.Exists(flag))
                File.Delete(flag);
        }
        catch { /* best-effort: sem flag o update só não espera */ }
    }

    public static void Dismiss(int callId)
    {
        Action? close;
        lock (Gate) Dismissers.TryGetValue(callId, out close);
        close?.Invoke();
    }
}
