using System.Diagnostics;
using System.IO;
using ComunicadorInterno.Shared;

namespace ComunicadorInterno.Client;

/// <summary>
/// Mantém o cliente online (indisponível) no Hub enquanto o PC está ligado, mesmo sem logon.
/// Roda no processo --service (Session 0).
/// </summary>
internal sealed class ServicePresenceLoop : IDisposable
{
    private const string LogApp = "Client";
    private readonly CancellationTokenSource _cts = new();
    private Thread? _thread;

    public void Start()
    {
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "ComunicadorClientPresence"
        };
        _thread.Start();
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { /* ignore */ }
        if (_thread is { IsAlive: true })
            _thread.Join(3000);
        _cts.Dispose();
    }

    private void Run()
    {
        AppFileLog.Info(LogApp, "service presence loop start");
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                RunOnceAsync(_cts.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested)
            {
                AppFileLog.Info(LogApp, "service presence loop stop");
                return;
            }
            catch (Exception ex)
            {
                AppFileLog.Warn(LogApp, "service presence: " + ex.Message);
                try
                {
                    EventLog.WriteEntry(ClientServiceConstants.ServiceName,
                        "Presença Hub: " + ex.Message, EventLogEntryType.Warning);
                }
                catch { /* ignore */ }
            }

            try { Task.Delay(5000, _cts.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { return; }
        }
    }

    private static async Task RunOnceAsync(CancellationToken ct)
    {
        var identity = MachineIdentityStore.Load();
        if (string.IsNullOrWhiteSpace(identity.FullName)
            || !AppConstants.IsAllowedClientSector(identity.SectorName))
        {
            AppFileLog.Info(LogApp,
                "service waiting seed/register name=" + (identity.FullName ?? "(null)")
                + " sector=" + (identity.SectorName ?? "(null)"));
            await Task.Delay(10_000, ct);
            return;
        }

        await using var hub = new HubClient { LogApp = LogApp };
        // Serviço é SYSTEM: é ele quem reage ao anúncio de release (o agente do usuário não pode instalar).
        hub.UpdateAvailable += ServiceUpdateTrigger.OnUpdateAvailable;
        using var discovery = new LanDiscoveryListener();

        while (!ct.IsCancellationRequested)
        {
            try
            {
                identity = MachineIdentityStore.Load();
                discovery.SendProbe();
                var url = await ServerLocator.ResolveAsync(discovery, identity, attempts: 15, ct);
                if (url is null)
                {
                    AppFileLog.Warn(LogApp, "service server not found");
                    await Task.Delay(5000, ct);
                    continue;
                }

                await hub.ConnectAsync(url, ct);

                LocalStore.EnsureHardwareIdentity(identity);
                var machineId = AppConstants.MachineIdForRole(identity.MachineId, asAdmin: false);
                PersonDto? me = null;
                if (identity.PersonId is int pid)
                {
                    try
                    {
                        AppFileLog.Info(LogApp,
                            $"service join try personId={pid} machine={machineId} name={identity.FullName}");
                        await hub.JoinAsync(
                            pid, AppVersion.Current, available: false, machineId, identity.MachineGuid, ct);
                        me = hub.Me;
                    }
                    catch (Exception ex)
                    {
                        // PersonId stale / MAC não bate — auto-rebind por máquina
                        AppFileLog.Warn(LogApp,
                            $"service join rejected personId={pid} machine={machineId}: {ex.Message} — clearing PersonId");
                        identity.PersonId = null;
                        MachineIdentityStore.Save(identity);
                        me = null;
                    }
                }

                if (me is null)
                {
                    var known = await hub.FindByMachineAsync(machineId, identity.MachineGuid, ct);
                    if (known is not null && !known.IsAdmin)
                    {
                        AppFileLog.Info(LogApp,
                            $"service findByMachine ok personId={known.Id} name={known.FullName} machine={known.MachineId}");
                        identity.PersonId = known.Id;
                        identity.FullName = known.FullName;
                        identity.SectorName = known.SectorName;
                        identity.IsManager = known.IsManager;
                        MachineIdentityStore.Save(identity);
                        await hub.JoinAsync(
                            known.Id, AppVersion.Current, available: false, machineId, identity.MachineGuid, ct);
                        me = hub.Me;
                    }
                    else
                    {
                        AppFileLog.Info(LogApp,
                            $"service register first-boot name={identity.FullName} machine={machineId}");
                        me = await hub.RegisterAsync(
                            RegisterRequestFactory.FromIdentity(
                                identity,
                                identity.FullName!,
                                identity.SectorName!,
                                asAdmin: false,
                                reassociate: identity.PendingReassociate),
                            AppVersion.Current,
                            available: false,
                            ct);
                        identity.PersonId = me.Id;
                        identity.FullName = me.FullName;
                        identity.SectorName = me.SectorName;
                        identity.IsManager = me.IsManager;
                        identity.PendingReassociate = false;
                        MachineIdentityStore.Save(identity);
                        try { File.Delete(ClientServiceConstants.SeedIdentityPath); } catch { /* ignore */ }
                    }
                }

                AppFileLog.Info(LogApp,
                    $"service online personId={me?.Id} name={me?.FullName} machine={machineId} url={url}");

                // Mantém conexão viva até cancelar / desconectar; checa update a cada 10 min.
                var nextUpdateCheck = DateTime.UtcNow;
                while (!ct.IsCancellationRequested && hub.IsConnected)
                {
                    if (DateTime.UtcNow >= nextUpdateCheck)
                    {
                        nextUpdateCheck = DateTime.UtcNow.AddMinutes(10);
                        await ServiceUpdateTrigger.CheckAsync(url, ct);
                    }
                    await Task.Delay(2000, ct);
                }

                AppFileLog.Warn(LogApp, "service hub disconnected — retry");
                if (ct.IsCancellationRequested)
                    return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                AppFileLog.Warn(LogApp, "service loop error: " + ex.Message);
                await Task.Delay(5000, ct);
            }
        }
    }
}
