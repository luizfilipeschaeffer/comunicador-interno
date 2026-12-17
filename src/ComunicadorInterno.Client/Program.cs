using System.IO;
using System.ServiceProcess;
using System.Windows;

namespace ComunicadorInterno.Client;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (ClientCli.TryHandle(args, out var code))
            return code;

        if (HasFlag(args, "--apply-pending") || HasFlag(args, "apply-pending"))
            return RunApplyPending();

        if (HasFlag(args, "--check-update") || HasFlag(args, "check-update")
            || HasFlag(args, "--update") || HasFlag(args, "update"))
            return ClientUpdateWorker.Run(force: HasFlag(args, "--force") || HasFlag(args, "-f"));

        if (HasFlag(args, "--service") || HasFlag(args, "service"))
        {
            ServiceBase.Run(new ClientWindowsService());
            return 0;
        }

        // Auto-cura: se o serviço antigo travou em pending.json (>3 min), apaga e segue.
        ClientUpdateApplier.ClearStuckPendingFromAgent();
        // Flag de alerta aberto de um agente que morreu não pode atrasar updates.
        try { File.Delete(Path.Combine(ClientServiceConstants.IncomingDir, "alert-open.flag")); }
        catch { /* ignore */ }
        // Best-effort: se o agente sobe com binário novo e ainda não há serviço (sem admin falha ok).
        try { ClientPresenceBootstrap.EnsureAll(); } catch { /* ignore */ }

        var app = new App();
        app.InitializeComponent();
        app.Run();
        return 0;
    }

    private static int RunApplyPending()
    {
        try
        {
            ClientServiceConstants.EnsureInstallDirAcl();
            if (!ClientUpdateApplier.TryApplyPending()
                && File.Exists(ClientServiceConstants.PendingUpdatePath)
                && !File.Exists(ClientServiceConstants.IncomingExePath))
            {
                ClientUpdateApplier.AbandonPending("incoming ausente");
            }

            // Migração da frota: mesmo sem pending, garante serviço de presença (SYSTEM).
            ClientPresenceBootstrap.EnsureAll();
        }
        catch
        {
            // tarefa periódica — falha silenciosa
        }

        return 0;
    }

    private static bool HasFlag(string[] args, string name) =>
        args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
}
