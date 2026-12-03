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
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                RunOnceAsync(_cts.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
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
            // Sem cadastro ainda — espera seed/agente registrar
            await Task.Delay(10_000, ct);
            return;
        }

        await using var hub = new HubClient();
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
                        await hub.JoinAsync(pid, AppVersion.Current, available: false, machineId, ct);
                        me = hub.Me;
                    }
                    catch
                    {
                        // PersonId stale / MAC não bate — auto-rebind por máquina
                        identity.PersonId = null;
                        MachineIdentityStore.Save(identity);
                        me = null;
                    }
                }

                if (me is null)
                {
                    var known = await hub.FindByMachineAsync(machineId, ct);
                    if (known is not null && !known.IsAdmin)
                    {
                        identity.PersonId = known.Id;
                        identity.FullName = known.FullName;
                        identity.SectorName = known.SectorName;
                        identity.IsManager = known.IsManager;
                        MachineIdentityStore.Save(identity);
                        await hub.JoinAsync(known.Id, AppVersion.Current, available: false, machineId, ct);
                        me = hub.Me;
                    }
                    else
                    {
                        // Primeiro boot após install: registra a pessoa (indisponível até o logon)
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

                // Mantém conexão viva até cancelar / desconectar
                while (!ct.IsCancellationRequested && hub.IsConnected)
                    await Task.Delay(2000, ct);

                if (ct.IsCancellationRequested)
                    return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch
            {
                await Task.Delay(5000, ct);
            }
        }
    }
}
