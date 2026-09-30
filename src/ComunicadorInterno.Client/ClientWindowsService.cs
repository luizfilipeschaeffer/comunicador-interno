using System.Diagnostics;
using System.IO;
using System.ServiceProcess;
using System.Threading;

namespace ComunicadorInterno.Client;

internal sealed class ClientWindowsService : ServiceBase
{
    private Thread? _watchdog;
    private volatile bool _stopping;
    private int _agentPid;
    private EventWaitHandle? _stopEvent;

    public ClientWindowsService()
    {
        ServiceName = ClientServiceConstants.ServiceName;
        CanStop = true;
        CanShutdown = true;
        AutoLog = true;
    }

    protected override void OnStart(string[] args)
    {
        _stopping = false;
        // Corrige ACL de instalações antigas (Users precisam executar o agente)
        ClientServiceConstants.EnsureInstallDirAcl();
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
        try { _stopEvent?.Set(); } catch { /* ignore */ }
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
                    KillTrackedAgent();
                    ClientUpdateApplier.TryApplyPending();
                    Thread.Sleep(500);
                    continue;
                }

                if (!IsTrackedAgentAlive())
                {
                    _agentPid = 0;
                    if (SessionProcessLauncher.FindActiveSessionId() is not null)
                    {
                        if (SessionProcessLauncher.TryLaunchAgent(exe, out var pid, out var error))
                        {
                            _agentPid = pid;
                        }
                        else if (!string.IsNullOrWhiteSpace(error))
                        {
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
