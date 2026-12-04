using ComunicadorInterno.Server.Data;
using ComunicadorInterno.Shared;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ComunicadorInterno.Server.Hubs;

namespace ComunicadorInterno.Server.Services;

/// <summary>
/// Expira "updating" órfãos e notifica o Admin (PersonUpserted) para limpar "Atualizando…".
/// </summary>
public sealed class UpdateStateSweeper(
    PresenceTracker presence,
    IServiceScopeFactory scopes,
    IHubContext<CallsHub> hub) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
                var flipped = presence.SweepExpiredUpdating();
                if (flipped.Count == 0)
                    continue;

                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                foreach (var personId in flipped)
                {
                    var person = await db.People.AsNoTracking()
                        .Include(p => p.Sector)
                        .FirstOrDefaultAsync(p => p.Id == personId, stoppingToken);
                    if (person is null)
                        continue;

                    var online = !person.ClientUninstalled && presence.IsOnline(personId);
                    var available = online && presence.IsAvailable(personId);
                    var dto = new PersonDto(
                        person.Id, person.FullName, person.MachineId, person.SectorId,
                        person.Sector?.Name ?? "", person.Sector?.IsAdmin ?? false,
                        online, presence.GetAppVersion(personId), "failed",
                        person.LastIpAddress, person.HostName, person.IsManager, available,
                        person.Nickname, person.Extension);
                    await hub.Clients.All.SendAsync(HubEvents.PersonUpserted, dto, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch
            {
                // best-effort
            }
        }
    }
}
