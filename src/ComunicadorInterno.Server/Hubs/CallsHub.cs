using ComunicadorInterno.Server.Data;
using ComunicadorInterno.Server.Services;
using ComunicadorInterno.Shared;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace ComunicadorInterno.Server.Hubs;

public class CallsHub(AppDbContext db, PresenceTracker presence) : Hub
{
    public async Task<PersonDto> RegisterPerson(RegisterPersonRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.MachineId) || string.IsNullOrWhiteSpace(request.FullName))
            throw new HubException("Nome e MachineId são obrigatórios.");

        var machineId = AppConstants.MachineIdForRole(request.MachineId, request.AsAdmin);
        var mac = AppConstants.RawMacFromMachineId(machineId);

        var sectorName = request.AsAdmin
            ? AppConstants.AdminSectorName
            : request.SectorName.Trim();

        if (string.IsNullOrWhiteSpace(sectorName))
            throw new HubException("Setor é obrigatório.");

        if (!request.AsAdmin
            && string.Equals(sectorName, AppConstants.AdminSectorName, StringComparison.OrdinalIgnoreCase))
            throw new HubException("Clientes não podem se registrar no setor ADM.");

        if (!request.AsAdmin && !AppConstants.IsAllowedClientSector(sectorName))
            throw new HubException("Setor do cliente deve ser Suporte ou Desenvolvimento.");

        // Canonical casing from allowed list
        if (!request.AsAdmin)
            sectorName = AppConstants.ClientSectors
                .First(s => string.Equals(s, sectorName, StringComparison.OrdinalIgnoreCase));

        var normalized = sectorName.Trim().ToUpperInvariant();
        var sector = await db.Sectors.FirstOrDefaultAsync(s => s.NormalizedName == normalized);
        if (sector is null)
        {
            sector = new Sector
            {
                Name = sectorName.Trim(),
                NormalizedName = normalized,
                IsAdmin = request.AsAdmin,
                Order = request.AsAdmin ? 0 : 100
            };
            db.Sectors.Add(sector);
            await db.SaveChangesAsync();
        }
        else if (request.AsAdmin && !sector.IsAdmin)
        {
            sector.IsAdmin = true;
        }

        // Uma pessoa por (MAC + papel). Admin e Client na mesma máquina não se sobrescrevem.
        var person = await FindPersonForRegisterAsync(machineId, mac, request.AsAdmin);

        if (person is null)
        {
            person = new Person
            {
                MachineId = machineId,
                MacAddress = mac,
                FullName = request.FullName.Trim(),
                SectorId = sector.Id,
                Sector = sector
            };
            db.People.Add(person);
        }
        else if (!person.IsActive)
        {
            if (!request.Reassociate)
                throw new HubException(
                    "Esta estação foi removida pelo administrador. Reinstale o cliente ou cadastre-se novamente.");

            person.FullName = request.FullName.Trim();
            person.SectorId = sector.Id;
            person.Sector = sector;
            person.UpdatedAt = DateTimeOffset.UtcNow;
            person.IsActive = true;
        }
        else
        {
            person.FullName = request.FullName.Trim();
            person.SectorId = sector.Id;
            person.Sector = sector;
            person.UpdatedAt = DateTimeOffset.UtcNow;
            person.IsActive = true;
        }

        ApplyHardware(person, machineId, mac, request.IpAddress, request.HostName);
        await db.SaveChangesAsync();
        await db.Entry(person).Reference(p => p.Sector).LoadAsync();

        presence.SetOnline(person.Id, Context.ConnectionId);
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupFor(person.Id));
        var dto = ToDto(person, true);
        await Clients.Others.SendAsync(HubEvents.PersonUpserted, dto);
        await Clients.Others.SendAsync(HubEvents.PresenceChanged, person.Id, true);
        return dto;
    }

    public async Task<PersonDto?> FindByMachine(string machineId)
    {
        var key = (machineId ?? "").Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(key))
            return null;

        var asAdmin = key.EndsWith(AppConstants.AdminMachineSuffix, StringComparison.Ordinal);
        var qualified = AppConstants.MachineIdForRole(key, asAdmin);
        var mac = AppConstants.RawMacFromMachineId(qualified);

        var person = await FindPersonForRegisterAsync(qualified, mac, asAdmin, activeOnly: true, migrateId: false);
        return person is null ? null : ToDto(person, presence.IsOnline(person.Id));
    }

    private async Task<Person?> FindPersonForRegisterAsync(
        string machineId, string mac, bool asAdmin, bool activeOnly = false, bool migrateId = true)
    {
        // Match exato do MachineId (MAC ou MAC|ADM)
        var person = await db.People.Include(p => p.Sector)
            .FirstOrDefaultAsync(p => p.MachineId == machineId && (!activeOnly || p.IsActive));
        if (person is not null)
            return person;

        // Legado: pessoa com MachineId/Mac = MAC cru, filtrada pelo papel
        var candidates = await db.People.Include(p => p.Sector)
            .Where(p => (!activeOnly || p.IsActive) && (p.MachineId == mac || p.MacAddress == mac))
            .ToListAsync();

        person = candidates.FirstOrDefault(p => p.Sector.IsAdmin == asAdmin);
        if (migrateId && person is not null && person.MachineId != machineId)
            person.MachineId = machineId; // migra para id qualificado
        return person;
    }

    public async Task Join(int personId, string? appVersion = null)
    {
        var person = await db.People.Include(p => p.Sector)
            .FirstOrDefaultAsync(p => p.Id == personId && p.IsActive)
            ?? throw new HubException("Pessoa não encontrada.");

        presence.SetOnline(personId, Context.ConnectionId);
        if (!string.IsNullOrWhiteSpace(appVersion))
            presence.SetAppVersion(personId, appVersion);

        await Groups.AddToGroupAsync(Context.ConnectionId, GroupFor(personId));
        await Clients.Others.SendAsync(HubEvents.PresenceChanged, personId, true);

        var dto = ToDto(person, true);
        await Clients.Others.SendAsync(HubEvents.PersonUpserted, dto);

        var people = await SnapshotAsync();
        await Clients.Caller.SendAsync(HubEvents.PeopleSnapshot, people);

        if (!person.Sector.IsAdmin)
            await MaybeOfferClientUpdateAsync(appVersion);
    }

    private static void ApplyHardware(Person person, string machineId, string mac, string? ip, string? hostName)
    {
        person.MachineId = machineId;
        person.MacAddress = string.IsNullOrWhiteSpace(person.MacAddress) ? mac : mac;
        if (!string.IsNullOrWhiteSpace(ip))
            person.LastIpAddress = ip.Trim();
        if (!string.IsNullOrWhiteSpace(hostName))
            person.HostName = hostName.Trim();
        person.LastSeenAt = DateTimeOffset.UtcNow;
    }

    public async Task ReportUpdateState(int personId, string state)
    {
        var person = await db.People.Include(p => p.Sector)
            .FirstOrDefaultAsync(p => p.Id == personId && p.IsActive)
            ?? throw new HubException("Pessoa não encontrada.");

        presence.SetUpdateState(personId, state);
        var dto = ToDto(person, presence.IsOnline(personId));
        await Clients.Others.SendAsync(HubEvents.PersonUpserted, dto);
    }

    public async Task RemovePerson(int personId, int byAdminPersonId)
    {
        var admin = await db.People.Include(p => p.Sector)
            .FirstOrDefaultAsync(p => p.Id == byAdminPersonId && p.IsActive)
            ?? throw new HubException("Administrador não encontrado.");

        if (!admin.Sector.IsAdmin)
            throw new HubException("Apenas o grupo ADM pode remover colaboradores.");

        if (personId == byAdminPersonId)
            throw new HubException("Não é possível remover a si mesmo.");

        var person = await db.People.Include(p => p.Sector)
            .FirstOrDefaultAsync(p => p.Id == personId && p.IsActive)
            ?? throw new HubException("Colaborador não encontrado.");

        person.IsActive = false;
        person.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();

        var connections = presence.GetConnections(personId).ToList();
        await Clients.All.SendAsync(HubEvents.PersonRemoved, personId);
        await Clients.All.SendAsync(HubEvents.PresenceChanged, personId, false);

        // Desconecta o agente removido — ele só volta após novo cadastro/reinstall
        foreach (var connectionId in connections)
            presence.SetOffline(connectionId);
    }

    public async Task<CallEventDto> SendCall(SendCallRequest request)
    {
        var from = await db.People.Include(p => p.Sector)
            .FirstOrDefaultAsync(p => p.Id == request.FromPersonId && p.IsActive)
            ?? throw new HubException("Remetente não encontrado.");

        if (!from.Sector.IsAdmin)
            throw new HubException("Apenas o grupo ADM pode enviar mensagens.");

        var to = await db.People.Include(p => p.Sector)
            .FirstOrDefaultAsync(p => p.Id == request.ToPersonId && p.IsActive)
            ?? throw new HubException("Destinatário não encontrado.");

        if (from.Id == to.Id)
            throw new HubException("Não é possível enviar mensagem para si mesmo.");

        string title;
        string body;
        string background = "#1A2332";
        var responsesJson = "[]";
        IReadOnlyList<MessageResponseOptionDto> responses;

        if (request.TemplateId is int templateId)
        {
            var template = await db.MessageTemplates
                .FirstOrDefaultAsync(t => t.Id == templateId && t.IsActive)
                ?? throw new HubException("Modelo de mensagem não encontrado.");
            title = template.Title;
            body = template.Body;
            background = template.BackgroundHex;
            responsesJson = template.ResponsesJson;
            responses = DbSeed.ParseResponses(template.ResponsesJson);
        }
        else
        {
            title = "Mensagem";
            body = (request.CustomBody ?? "").Trim();
            if (string.IsNullOrWhiteSpace(body))
                throw new HubException("Mensagem vazia.");
            responses = [new MessageResponseOptionDto("Recebido", "#2A9D8F")];
            responsesJson = """[{"label":"Recebido","color":"#2A9D8F"}]""";
        }

        var call = new Call
        {
            FromPersonId = from.Id,
            ToPersonId = to.Id,
            MessageTitle = title,
            MessageBody = body,
            BackgroundHex = background,
            ResponsesJson = responsesJson,
            SentAt = DateTimeOffset.UtcNow
        };
        db.Calls.Add(call);
        await db.SaveChangesAsync();

        var evt = new CallEventDto(
            call.Id,
            from.Id,
            from.FullName,
            to.Id,
            title,
            body,
            background,
            responses,
            call.SentAt);

        await Clients.Group(GroupFor(to.Id)).SendAsync(HubEvents.IncomingCall, evt);

        var status = new CallStatusDto(call.Id, to.Id, "sent", null, null, null, call.SentAt, title);
        await Clients.Group(GroupFor(from.Id)).SendAsync(HubEvents.CallStatusChanged, status);

        if (!presence.IsOnline(to.Id))
        {
            var offline = new CallStatusDto(call.Id, to.Id, "offline", null, null, null, call.SentAt, title);
            await Clients.Group(GroupFor(from.Id)).SendAsync(HubEvents.CallStatusChanged, offline);
        }

        return evt;
    }

    public async Task AckCall(AckCallRequest request)
    {
        var call = await db.Calls.FirstOrDefaultAsync(c => c.Id == request.CallId)
            ?? throw new HubException("Chamada não encontrada.");

        if (request.Seen)
        {
            call.SeenAt ??= DateTimeOffset.UtcNow;
            call.DeliveredAt ??= call.SeenAt;
            if (!string.IsNullOrWhiteSpace(request.Response))
                call.ResponseText = request.Response.Trim();
        }
        else
        {
            call.DeliveredAt ??= DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync();

        string? responseColor = null;
        if (request.Seen && !string.IsNullOrWhiteSpace(call.ResponseText))
        {
            var options = DbSeed.ParseResponses(call.ResponsesJson);
            responseColor = options
                .FirstOrDefault(o => string.Equals(o.Label, call.ResponseText, StringComparison.OrdinalIgnoreCase))
                ?.ColorHex;
        }

        var status = new CallStatusDto(
            call.Id,
            call.ToPersonId,
            request.Seen ? "seen" : "delivered",
            call.DeliveredAt,
            call.SeenAt,
            call.ResponseText,
            call.SentAt,
            call.MessageTitle,
            responseColor);

        await Clients.Group(GroupFor(call.FromPersonId)).SendAsync(HubEvents.CallStatusChanged, status);
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var personId = presence.SetOffline(Context.ConnectionId);
        if (personId is int id && !presence.IsOnline(id))
            await Clients.Others.SendAsync(HubEvents.PresenceChanged, id, false);
        await base.OnDisconnectedAsync(exception);
    }

    private async Task MaybeOfferClientUpdateAsync(string? appVersion)
    {
        var release = await db.AppReleases.AsNoTracking()
            .FirstOrDefaultAsync(r => r.App == "client");
        if (release is null || string.IsNullOrWhiteSpace(release.PackagePath))
            return;

        // Cliente decide pelo SHA256 do .exe local; versão só como fallback/info
        await Clients.Caller.SendAsync(HubEvents.UpdateAvailable,
            new UpdateAvailableDto("client", release.Version, release.PackagePath, release.PackageSha256));
    }

    private async Task<List<PersonDto>> SnapshotAsync()
    {
        var people = await db.People.Include(p => p.Sector)
            .Where(p => p.IsActive)
            .OrderBy(p => p.Sector.Order).ThenBy(p => p.Sector.Name).ThenBy(p => p.FullName)
            .ToListAsync();
        return people.Select(p => ToDto(p, presence.IsOnline(p.Id))).ToList();
    }

    private PersonDto ToDto(Person p, bool online) =>
        new(p.Id, p.FullName, p.MachineId, p.SectorId, p.Sector.Name, p.Sector.IsAdmin, online,
            presence.GetAppVersion(p.Id), presence.GetUpdateState(p.Id),
            p.LastIpAddress, p.HostName);

    private static string GroupFor(int personId) => $"person:{personId}";
}
