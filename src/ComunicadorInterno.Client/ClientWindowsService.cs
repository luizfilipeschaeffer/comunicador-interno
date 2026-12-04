using System.Diagnostics;
using System.IO;
using System.ServiceProcess;
using System.Threading;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

internal sealed class ClientWindowsService : ServiceBase
{
    private Thread? _watchdog;
    private volatile bool _stopping;
    private int _agentPid;
    private int _pendingApplyFailures;
    private EventWaitHandle? _stopEvent;
    private ServicePresenceLoop? _presence;

    public ClientWindowsService()
    {
        ServiceName = ClientServiceConstants.ServiceName;
        // Aceita STOP no SCM, mas a DACL do serviço nega SERVICE_STOP a Admins/Users
        // → services.msc / sc stop = Acesso negado. CLI usa OnCustomCommand.
        CanStop = true;
        CanShutdown = true;
        AutoLog = true;
    }

    protected override void OnCustomCommand(int command)
    {
        if (command != ClientServiceConstants.CliStopControlCode)
            return;
        // Sem token armado pela CLI (--key/--token) → ignora (sc control 200 não para)
        if (!ClientServiceConstants.ConsumeCliStopAuth())
            return;
        // Não chamar RequestAdditionalTime aqui — só é válido em OnStart/OnStop/OnPause/OnContinue
        // (crash histórico: InvalidOperationException → APPCRASH do serviço no update).
        ShutdownAgentAndWatchdog();
        Stop();
    }

    protected override void OnStart(string[] args)
    {
        _stopping = false;
        AppFileLog.EnsureReady();
        AppFileLog.Info("Client", $"service OnStart version={AppVersion.Current} exe={Environment.ProcessPath}");
        // Corrige ACL de instalações antigas (Users precisam executar o agente)
        ClientServiceConstants.EnsureInstallDirAcl();
        AppFileLog.EnsureReady(); // logs\ com Users Modify (agente também grava)
        // Limpa .old deixado por update (serviço ainda segurava o handle)
        try
        {
            var old = ClientServiceConstants.InstalledExePath + ".old";
            if (File.Exists(old)) File.Delete(old);
        }
        catch { /* ainda em uso — próxima vez */ }

        var exe = File.Exists(ClientServiceConstants.InstalledExePath)
            ? ClientServiceConstants.InstalledExePath
            : (Environment.ProcessPath ?? ClientServiceConstants.InstalledExePath);
        ClientApplyTask.Ensure(exe);
        ClientUpdateCheckTask.Ensure(exe);
        // Atualiza tarefa de logon+keep-alive sem precisar reinstalar
        try
        {
            ComunicadorInterno.Shared.AutostartHelper.SetEnabled(
                ClientServiceConstants.LegacyTaskName, exe, arguments: "--agent", enabled: true,
                keepAliveEveryMinute: true);
        }
        catch { /* best-effort */ }
        try
        {
            _stopEvent = new EventWaitHandle(false, EventResetMode.ManualReset,
                ClientServiceConstants.StopEventName);
            _stopEvent.Reset();
        }
        catch
        {
            _stopEvent = new EventWaitHandle(false, EventResetMode.ManualReset,
                ClientServiceConstants.StopEventName);
        }

        // Presença Hub no boot (Online · indisponível antes do logon)
        try
        {
            _presence = new ServicePresenceLoop();
            _presence.Start();
        }
        catch { /* best-effort */ }

        _watchdog = new Thread(WatchdogLoop)
        {
            IsBackground = true,
            Name = "ComunicadorClientWatchdog"
        };
        _watchdog.Start();
    }

    protected override void OnStop() => ShutdownAgentAndWatchdog();

    protected override void OnShutdown() => ShutdownAgentAndWatchdog();

    private void ShutdownAgentAndWatchdog()
    {
        _stopping = true;
        AppFileLog.Info("Client", "service shutdown");
        try { _stopEvent?.Set(); } catch { /* ignore */ }
        try { _presence?.Dispose(); } catch { /* ignore */ }
        _presence = null;
        KillTrackedAgent();
        if (_watchdog is { IsAlive: true } && !_watchdog.Join(5000))
        {
            // abandon
        }
        _stopEvent?.Dispose();
        _stopEvent = null;
    }

    private void WatchdogLoop()
    {
        var exe = ClientServiceConstants.InstalledExePath;
        if (!File.Exists(exe))
            exe = Environment.ProcessPath ?? exe;

        while (!_stopping)
        {
            try
            {
                if (_stopEvent?.WaitOne(0) == true)
                {
                    KillTrackedAgent();
                    Thread.Sleep(500);
                    continue;
                }

                if (File.Exists(ClientServiceConstants.PendingUpdatePath))
                {
                    // NÃO mata o agente antes de tentar — se falhar, ele segue online.
                    if (ClientUpdateApplier.TryApplyPending())
                    {
                        _pendingApplyFailures = 0;
                        // Binário novo: migra serviço/identidade e reinicia o agente
                        try { ClientPresenceBootstrap.EnsureAll(exe); } catch { /* ignore */ }
                        KillTrackedAgent();
                        SessionProcessLauncher.KillAgents(exe);
                    }
                    else if (File.Exists(ClientServiceConstants.PendingUpdatePath))
                    {
                        _pendingApplyFailures++;
                        ClientApplyTask.RunNow();
                        if (ClientUpdateApplier.ShouldAbandon(_pendingApplyFailures))
                        {
                            ClientUpdateApplier.AbandonPending(
                                $"falhou {_pendingApplyFailures}x — agent permanece online");
                            _pendingApplyFailures = 0;
                        }
                        // Sem continue: deixa o agente vivo e tenta de novo no próximo tick se ainda houver pending
                    }
                    else
                    {
                        _pendingApplyFailures = 0;
                    }
                }

                if (!IsTrackedAgentAlive())
                {
                    _agentPid = 0;
                    // Adota agente iniciado pela tarefa de logon (evita duplicatas e "morto" falso)
                    if (SessionProcessLauncher.TryFindAgentPid(exe, out var existingPid))
                    {
                        _agentPid = existingPid;
                    }
                    else if (SessionProcessLauncher.FindActiveSessionId() is not null)
                    {
                        if (SessionProcessLauncher.TryLaunchAgent(exe, out var pid, out var error))
                        {
                            _agentPid = pid;
                        }
                        else if (!string.IsNullOrWhiteSpace(error))
                        {
                            AppFileLog.Warn("Client", "service launch agent: " + error);
                            try
                            {
                                EventLog.WriteEntry(ServiceName,
                                    "Falha ao iniciar agente na sessão: " + error,
                                    EventLogEntryType.Warning);
                            }
                            catch { /* ignore */ }
                        }
                    }
                }
            }
            catch
            {
                // keep looping
            }

            Thread.Sleep(1000);
        }
    }

    private bool IsTrackedAgentAlive()
    {
        if (_agentPid <= 0) return false;
        try
        {
            using var p = Process.GetProcessById(_agentPid);
            return !p.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private void KillTrackedAgent()
    {
        if (_agentPid <= 0) return;
        try
        {
            using var p = Process.GetProcessById(_agentPid);
            if (!p.HasExited)
                p.Kill(entireProcessTree: true);
        }
        catch
        {
            // already gone
        }
        finally
        {
            _agentPid = 0;
        }
    }
}
