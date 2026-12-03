using System.Collections.Concurrent;
using ComunicadorInterno.Server.Data;
using ComunicadorInterno.Server.Services;
using ComunicadorInterno.Shared;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace ComunicadorInterno.Server.Hubs;

public class CallsHub(
    AppDbContext db,
    PresenceTracker presence,
    IHubContext<CallsHub> hub,
    IServiceScopeFactory scopes) : Hub
{
    private static readonly ConcurrentDictionary<int, CancellationTokenSource> PendingEscalations = new();
    private static readonly TimeSpan EscalateAfter = TimeSpan.FromSeconds(15);
    private const string EscalationResponsesJson = """[{"label":"Estou indo","color":"#2ECC71"}]""";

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
        var isManager = !request.AsAdmin && request.IsManager;

        if (person is null)
        {
            person = new Person
            {
                MachineId = machineId,
                MacAddress = mac,
                FullName = request.FullName.Trim(),
                SectorId = sector.Id,
                Sector = sector,
                IsManager = isManager
            };
            db.People.Add(person);
        }
        else if (!person.IsActive)
        {
            // Cadastro explícito com nome reativa a estação (FindByMachine não devolve inativos).
            person.FullName = request.FullName.Trim();
            person.SectorId = sector.Id;
            person.Sector = sector;
            person.IsManager = isManager;
            person.UpdatedAt = DateTimeOffset.UtcNow;
            person.IsActive = true;
            person.ClientUninstalled = false;
        }
        else
        {
            // Ativo: não sobrescreve nome (Admin pode ter renomeado). Reassociate = troca explícita.
            if (request.Reassociate)
                person.FullName = request.FullName.Trim();
            person.SectorId = sector.Id;
            person.Sector = sector;
            person.IsManager = isManager;
            person.UpdatedAt = DateTimeOffset.UtcNow;
            person.IsActive = true;
            person.ClientUninstalled = false;
        }

        ApplyHardware(person, machineId, mac, request.IpAddress, request.HostName);
        await db.SaveChangesAsync();
        await db.Entry(person).Reference(p => p.Sector).LoadAsync();

        await KickForeignMacAsync(person.Id, mac);
        presence.SetOnline(person.Id, Context.ConnectionId, available: true, rawMac: mac);
        // Não zerar update state aqui — agente reporta outdated/ok; Join forçando "ok" mascarava falha.
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupFor(person.Id));
        var dto = ToDto(person, true);
        await Clients.Others.SendAsync(HubEvents.PersonUpserted, dto);
        await Clients.Others.SendAsync(HubEvents.PresenceChanged, person.Id, true);

        // Snapshot no Register: o client não precisa chamar Join em seguida (evita falha/SQLite lock).
        var people = await SnapshotAsync();
        await Clients.Caller.SendAsync(HubEvents.PeopleSnapshot, people);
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

    public async Task Join(
        int personId, string? appVersion = null, bool available = true, string? machineId = null)
    {
        var person = await db.People.Include(p => p.Sector)
            .FirstOrDefaultAsync(p => p.Id == personId && p.IsActive)
            ?? throw new HubException("Pessoa não encontrada.");

        string? rawMac = null;
        if (!string.IsNullOrWhiteSpace(machineId))
        {
            if (!PersonMachine.Matches(machineId, person.MachineId, person.MacAddress))
                throw new HubException("MachineId não corresponde a esta pessoa.");
            rawMac = AppConstants.RawMacFromMachineId(machineId);
        }

        if (person.ClientUninstalled)
        {
            person.ClientUninstalled = false;
            person.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        }

        if (!string.IsNullOrWhiteSpace(rawMac))
            await KickForeignMacAsync(personId, rawMac);

        // Admin sempre "available" na UI; client: serviço manda false, agente manda estado da sessão
        var effectiveAvailable = person.Sector.IsAdmin || available;
        presence.SetOnline(personId, Context.ConnectionId, effectiveAvailable, rawMac);
        if (!string.IsNullOrWhiteSpace(appVersion))
            presence.SetAppVersion(personId, appVersion);
        // Não forçar "ok" no Join — preserva outdated/updating/failed até ReportUpdateState.

        await Groups.AddToGroupAsync(Context.ConnectionId, GroupFor(personId));
        await Clients.Others.SendAsync(HubEvents.PresenceChanged, personId, true);

        var dto = ToDto(person, true);
        await Clients.Others.SendAsync(HubEvents.PersonUpserted, dto);

        var people = await SnapshotAsync();
        await Clients.Caller.SendAsync(HubEvents.PeopleSnapshot, people);

        // Update automático do client NÃO roda no Join — tarefa --check-update / force Admin.
    }

    /// <summary>Tira do grupo + presença conexões do mesmo PersonId com outro MAC (PC emprestado).</summary>
    private async Task KickForeignMacAsync(int personId, string rawMac)
    {
        var foreign = presence.GetConnectionsWithDifferentMac(personId, rawMac, Context.ConnectionId);
        foreach (var connectionId in foreign)
        {
            try { await Groups.RemoveFromGroupAsync(connectionId, GroupFor(personId)); }
            catch { /* best-effort */ }
            presence.SetOffline(connectionId);
        }
    }

    public async Task ReportAvailability(int personId, bool available)
    {
        var person = await db.People.Include(p => p.Sector)
            .FirstOrDefaultAsync(p => p.Id == personId && p.IsActive);
        if (person is null)
            return;

        if (person.Sector.IsAdmin)
            available = true;

        presence.SetAvailability(Context.ConnectionId, available);
        if (!presence.IsOnline(personId))
            return;

        var dto = ToDto(person, true);
        await Clients.Others.SendAsync(HubEvents.PersonUpserted, dto);
    }

    /// <summary>Admin força update nos clients conectados (fora da janela automática).</summary>
    public async Task PushClientUpdate(int byAdminPersonId)
    {
        var admin = await db.People.Include(p => p.Sector)
            .FirstOrDefaultAsync(p => p.Id == byAdminPersonId && p.IsActive)
            ?? throw new HubException("Administrador não encontrado.");

        if (!admin.Sector.IsAdmin)
            throw new HubException("Apenas o grupo ADM pode forçar update dos clients.");

        var dto = await BuildClientUpdateDtoAsync();
        await Clients.Others.SendAsync(HubEvents.UpdateAvailable, dto);
    }

    /// <summary>Admin força update em um colaborador específico (menu do card).</summary>
    public async Task PushClientUpdateToPerson(int targetPersonId, int byAdminPersonId)
    {
        var admin = await db.People.Include(p => p.Sector)
            .FirstOrDefaultAsync(p => p.Id == byAdminPersonId && p.IsActive)
            ?? throw new HubException("Administrador não encontrado.");

        if (!admin.Sector.IsAdmin)
            throw new HubException("Apenas o grupo ADM pode forçar update dos clients.");

        var target = await db.People.Include(p => p.Sector)
            .FirstOrDefaultAsync(p => p.Id == targetPersonId && p.IsActive)
            ?? throw new HubException("Colaborador não encontrado.");

        if (target.Sector.IsAdmin)
            throw new HubException("Update forçado aplica-se apenas a clients.");

        if (!presence.IsOnline(targetPersonId) || target.ClientUninstalled)
            throw new HubException("Colaborador offline ou desinstalado — não é possível forçar update agora.");

        var dto = await BuildClientUpdateDtoAsync();
        await Clients.Group(GroupFor(targetPersonId)).SendAsync(HubEvents.UpdateAvailable, dto);
        presence.SetUpdateState(targetPersonId, "updating");
        await Clients.Others.SendAsync(HubEvents.PersonUpserted, ToDto(target, online: true));
    }

    /// <summary>
    /// PackagePath preferencial = Client.exe no share (frota legado copia esse path no force).
    /// Fallback = Install.exe (mid/new usam SilentInstallUpdate e ignoram/refrescam o Install).
    /// Não usa File.Exists no server Linux — paths vêm do publish Windows.
    /// </summary>
    private async Task<UpdateAvailableDto> BuildClientUpdateDtoAsync()
    {
        var release = await db.AppReleases.AsNoTracking()
            .FirstOrDefaultAsync(r => r.App == "client");
        if (release is null || string.IsNullOrWhiteSpace(release.Version))
            throw new HubException("Nenhum release de client registrado no servidor.");

        var packagePath = release.PackagePath?.Trim() ?? "";
        var clientOnShare = Path.Combine(
            SilentInstallUpdate.ShareRoot, "Client", "ComunicadorInterno.Client.exe");

        if (string.IsNullOrWhiteSpace(packagePath)
            || packagePath.Contains("comunicador-hold", StringComparison.OrdinalIgnoreCase))
        {
            packagePath = clientOnShare;
        }

        return new UpdateAvailableDto(
            "client", release.Version, packagePath, release.PackageSha256);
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

        var normalized = (state ?? "").Trim().ToLowerInvariant();
        if (normalized == "uninstalled")
        {
            person.ClientUninstalled = true;
            person.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            presence.SetUpdateState(personId, "uninstalled");
            presence.ForceOffline(personId);
            var offlineDto = ToDto(person, online: false);
            await Clients.Others.SendAsync(HubEvents.PersonUpserted, offlineDto);
            await Clients.All.SendAsync(HubEvents.PresenceChanged, personId, false);
            return;
        }

        if (person.ClientUninstalled && normalized is "ok" or "outdated" or "updating" or "failed")
        {
            person.ClientUninstalled = false;
            person.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        }

        presence.SetUpdateState(personId, state);
        var dto = ToDto(person, presence.IsOnline(personId));
        await Clients.Others.SendAsync(HubEvents.PersonUpserted, dto);
    }

    /// <summary>Client CLI / instalador: marca desinstalação pelo MachineId (sem hub elevado).</summary>
    public async Task ReportClientUninstalled(string machineId)
    {
        var key = AppConstants.MachineIdForRole(machineId ?? "", asAdmin: false);
        var mac = AppConstants.RawMacFromMachineId(key);
        var person = await FindPersonForRegisterAsync(key, mac, asAdmin: false, activeOnly: true, migrateId: false)
            ?? throw new HubException("Colaborador não encontrado.");

        await ReportUpdateState(person.Id, "uninstalled");
    }

    public async Task RemovePerson(int personId, int byAdminPersonId)
    {
        var admin = await db.People.Include(p => p.Sector)
            .FirstOrDefaultAsync(p => p.Id == byAdminPersonId && p.IsActive)
            ?? throw new HubException("Administrador não encontrado.");

        if (!admin.Sector.IsAdmin)
            throw new HubException("Apenas o grupo ADM pode remover colaboradores.");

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

    public async Task<PersonDto> RenamePerson(int personId, string newFullName, int byAdminPersonId)
    {
        var admin = await db.People.Include(p => p.Sector)
            .FirstOrDefaultAsync(p => p.Id == byAdminPersonId && p.IsActive)
            ?? throw new HubException("Administrador não encontrado.");

        if (!admin.Sector.IsAdmin)
            throw new HubException("Apenas o grupo ADM pode editar nomes.");

        var name = (newFullName ?? "").Trim();
        if (name.Length < 2)
            throw new HubException("Informe um nome válido (mín. 2 caracteres).");

        var person = await db.People.Include(p => p.Sector)
            .FirstOrDefaultAsync(p => p.Id == personId && p.IsActive)
            ?? throw new HubException("Colaborador não encontrado.");

        person.FullName = name;
        person.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();

        var dto = ToDto(person, presence.IsOnline(person.Id));
        await Clients.All.SendAsync(HubEvents.PersonUpserted, dto);
        return dto;
    }

    public async Task<PersonDto> SetPersonNickname(int personId, string? nickname, int byAdminPersonId)
    {
        var admin = await db.People.Include(p => p.Sector)
            .FirstOrDefaultAsync(p => p.Id == byAdminPersonId && p.IsActive)
            ?? throw new HubException("Administrador não encontrado.");

        if (!admin.Sector.IsAdmin)
            throw new HubException("Apenas o grupo ADM pode editar apelidos.");

        var person = await db.People.Include(p => p.Sector)
            .FirstOrDefaultAsync(p => p.Id == personId && p.IsActive)
            ?? throw new HubException("Colaborador não encontrado.");

        var trimmed = (nickname ?? "").Trim();
        person.Nickname = trimmed.Length == 0 ? null : trimmed;
        person.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();

        var dto = ToDto(person, presence.IsOnline(person.Id));
        await Clients.All.SendAsync(HubEvents.PersonUpserted, dto);
        return dto;
    }

    public async Task<PersonDto> SetPersonExtension(int personId, string? extension, int byAdminPersonId)
    {
        var admin = await db.People.Include(p => p.Sector)
            .FirstOrDefaultAsync(p => p.Id == byAdminPersonId && p.IsActive)
            ?? throw new HubException("Administrador não encontrado.");

        if (!admin.Sector.IsAdmin)
            throw new HubException("Apenas o grupo ADM pode editar ramais.");

        var person = await db.People.Include(p => p.Sector)
            .FirstOrDefaultAsync(p => p.Id == personId && p.IsActive)
            ?? throw new HubException("Colaborador não encontrado.");

        var trimmed = (extension ?? "").Trim();
        person.Extension = trimmed.Length == 0 ? null : trimmed;
        person.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();

        var dto = ToDto(person, presence.IsOnline(person.Id));
        await Clients.All.SendAsync(HubEvents.PersonUpserted, dto);
        return dto;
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

        await SupersedeOpenRootsAsync(to.Id);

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

        var status = new CallStatusDto(call.Id, to.Id, "sent", null, null, null, call.SentAt, title);
        await Clients.Group(GroupFor(from.Id)).SendAsync(HubEvents.CallStatusChanged, status);

        if (!presence.IsOnline(to.Id))
        {
            var offline = new CallStatusDto(call.Id, to.Id, "offline", null, null, null, call.SentAt, title);
            await Clients.Group(GroupFor(from.Id)).SendAsync(HubEvents.CallStatusChanged, offline);
        }
        else if (!presence.IsAvailable(to.Id))
        {
            var unavailable = new CallStatusDto(
                call.Id, to.Id, "unavailable", null, null, null, call.SentAt, title);
            await Clients.Group(GroupFor(from.Id)).SendAsync(HubEvents.CallStatusChanged, unavailable);
        }
        else
        {
            await Clients.Group(GroupFor(to.Id)).SendAsync(HubEvents.IncomingCall, evt);
        }

        // Escalação só para colaboradores (não ADM)
        if (!to.Sector.IsAdmin)
            ScheduleEscalation(call.Id);

        return evt;
    }

    public async Task AckCall(AckCallRequest request)
    {
        var call = await db.Calls
            .Include(c => c.FromPerson)
            .Include(c => c.ToPerson)
            .FirstOrDefaultAsync(c => c.Id == request.CallId)
            ?? throw new HubException("Chamada não encontrada.");

        if (!request.Seen)
        {
            call.DeliveredAt ??= DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();

            var delivered = new CallStatusDto(
                call.Id, call.ToPersonId, "delivered",
                call.DeliveredAt, call.SeenAt, call.ResponseText,
                call.SentAt, call.MessageTitle);
            await Clients.Group(GroupFor(call.FromPersonId)).SendAsync(HubEvents.CallStatusChanged, delivered);
            return;
        }

        // Já resolvida (outra resposta ganhou a corrida)
        if (call.SeenAt is not null)
        {
            await Clients.Caller.SendAsync(HubEvents.CallDismissed, call.Id);
            return;
        }

        var now = DateTimeOffset.UtcNow;
        call.SeenAt = now;
        call.DeliveredAt ??= now;
        if (!string.IsNullOrWhiteSpace(request.Response))
            call.ResponseText = request.Response.Trim();

        call.ResponderPersonId = call.ToPersonId;
        var responder = await db.People.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == call.ToPersonId);
        var responderName = responder?.FullName;

        Call root = call;
        var notifyAdm = true;
        if (call.ParentCallId is int parentId)
        {
            CancelEscalation(parentId);
            root = await db.Calls
                .Include(c => c.FromPerson)
                .Include(c => c.ToPerson)
                .FirstOrDefaultAsync(c => c.Id == parentId)
                ?? call;

            if (root.SeenAt is null)
            {
                root.SeenAt = now;
                root.DeliveredAt ??= now;
                root.ResponseText = call.ResponseText;
                root.ResponderPersonId = call.ToPersonId;
            }
            else
            {
                // Colaborador já respondeu — só fecha overlays
                notifyAdm = false;
            }
        }
        else
        {
            CancelEscalation(call.Id);
        }

        await db.SaveChangesAsync();

        if (notifyAdm)
        {
            string? responseColor = null;
            if (!string.IsNullOrWhiteSpace(root.ResponseText))
            {
                var optionsJson = call.ParentCallId is null ? call.ResponsesJson : EscalationResponsesJson;
                var options = DbSeed.ParseResponses(optionsJson);
                responseColor = options
                    .FirstOrDefault(o => string.Equals(o.Label, root.ResponseText, StringComparison.OrdinalIgnoreCase))
                    ?.ColorHex;
                if (responseColor is null && call.ParentCallId is not null)
                    responseColor = "#2ECC71";
            }

            var status = new CallStatusDto(
                root.Id,
                root.ToPersonId,
                "seen",
                root.DeliveredAt,
                root.SeenAt,
                root.ResponseText,
                root.SentAt,
                root.MessageTitle,
                responseColor,
                responderName);

            await Clients.Group(GroupFor(root.FromPersonId)).SendAsync(HubEvents.CallStatusChanged, status);
        }

        await DismissCallTreeAsync(root.Id, exceptCallId: call.Id, exceptPersonId: call.ToPersonId);
    }

    private void ScheduleEscalation(int callId)
    {
        var cts = new CancellationTokenSource();
        if (!PendingEscalations.TryAdd(callId, cts))
        {
            cts.Dispose();
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(EscalateAfter, cts.Token);
                await EscalateIfUnansweredAsync(callId);
            }
            catch (OperationCanceledException)
            {
                // respondido a tempo
            }
            finally
            {
                if (PendingEscalations.TryRemove(callId, out var removed))
                    removed.Dispose();
            }
        });
    }

    private static void CancelEscalation(int callId)
    {
        if (PendingEscalations.TryRemove(callId, out var cts))
        {
            try { cts.Cancel(); } catch { /* ignore */ }
            cts.Dispose();
        }
    }

    private async Task EscalateIfUnansweredAsync(int callId)
    {
        await using var scope = scopes.CreateAsyncScope();
        var scopedDb = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var scopedPresence = scope.ServiceProvider.GetRequiredService<PresenceTracker>();

        var call = await scopedDb.Calls
            .Include(c => c.FromPerson)
            .Include(c => c.ToPerson).ThenInclude(p => p.Sector)
            .FirstOrDefaultAsync(c => c.Id == callId);
        if (call is null || call.SeenAt is not null || call.ParentCallId is not null)
            return;

        var managers = await scopedDb.People
            .Where(p => p.IsActive && p.IsManager
                        && p.SectorId == call.ToPerson.SectorId
                        && p.Id != call.ToPersonId)
            .ToListAsync();

        var onlineManagers = managers.Where(m => scopedPresence.IsOnline(m.Id)).ToList();
        var freeManagers = new List<Person>();
        foreach (var manager in onlineManagers)
        {
            var busy = await scopedDb.Calls.AnyAsync(c =>
                c.ToPersonId == manager.Id && c.SeenAt == null);
            if (!busy)
                freeManagers.Add(manager);
        }

        if (freeManagers.Count == 0)
        {
            var unanswered = new CallStatusDto(
                call.Id, call.ToPersonId, "unanswered",
                call.DeliveredAt, null, null,
                call.SentAt, call.MessageTitle);
            await hub.Clients.Group(GroupFor(call.FromPersonId))
                .SendAsync(HubEvents.CallStatusChanged, unanswered);
            return;
        }

        var info =
            $"ADM {call.FromPerson.FullName} chamou {call.ToPerson.FullName} e o ADM não obteve resposta.";
        var responses = DbSeed.ParseResponses(EscalationResponsesJson);

        foreach (var manager in freeManagers)
        {
            var child = new Call
            {
                FromPersonId = call.FromPersonId,
                ToPersonId = manager.Id,
                ParentCallId = call.Id,
                MessageTitle = "Aviso ao gestor",
                MessageBody = info,
                BackgroundHex = "#C0392B",
                ResponsesJson = EscalationResponsesJson,
                SentAt = DateTimeOffset.UtcNow
            };
            scopedDb.Calls.Add(child);
            await scopedDb.SaveChangesAsync();

            var evt = new CallEventDto(
                child.Id,
                call.FromPersonId,
                call.FromPerson.FullName,
                manager.Id,
                child.MessageTitle,
                child.MessageBody,
                child.BackgroundHex,
                responses,
                child.SentAt,
                IsEscalation: true,
                EscalationInfo: info);

            await hub.Clients.Group(GroupFor(manager.Id)).SendAsync(HubEvents.IncomingCall, evt);
        }

        var escalated = new CallStatusDto(
            call.Id, call.ToPersonId, "escalated",
            call.DeliveredAt, null, null,
            call.SentAt, call.MessageTitle);
        await hub.Clients.Group(GroupFor(call.FromPersonId))
            .SendAsync(HubEvents.CallStatusChanged, escalated);
    }

    /// <summary>Fecha roots abertos do destinatário antes de uma nova call (uma ativa por pessoa).</summary>
    private async Task SupersedeOpenRootsAsync(int toPersonId)
    {
        var openRoots = await db.Calls
            .Where(c => c.ToPersonId == toPersonId && c.ParentCallId == null && c.SeenAt == null)
            .ToListAsync();
        if (openRoots.Count == 0)
            return;

        var now = DateTimeOffset.UtcNow;
        foreach (var root in openRoots)
        {
            CancelEscalation(root.Id);
            root.SeenAt = now;
            root.DeliveredAt ??= now;

            var children = await db.Calls
                .Where(c => c.ParentCallId == root.Id && c.SeenAt == null)
                .ToListAsync();
            foreach (var child in children)
            {
                child.SeenAt = now;
                child.DeliveredAt ??= now;
            }

            await db.SaveChangesAsync();

            var superseded = new CallStatusDto(
                root.Id, root.ToPersonId, "superseded",
                root.DeliveredAt, root.SeenAt, null,
                root.SentAt, root.MessageTitle);
            await Clients.Group(GroupFor(root.FromPersonId))
                .SendAsync(HubEvents.CallStatusChanged, superseded);

            await DismissCallTreeAsync(root.Id, exceptCallId: -1, exceptPersonId: -1);
        }
    }

    /// <summary>Fecha overlays da chamada original e escalações irmãs (exceto quem acabou de responder).</summary>
    private async Task DismissCallTreeAsync(int rootCallId, int exceptCallId, int exceptPersonId)
    {
        await hub.Clients.Group(GroupFor(
                (await db.Calls.AsNoTracking().FirstAsync(c => c.Id == rootCallId)).ToPersonId))
            .SendAsync(HubEvents.CallDismissed, rootCallId);

        // Se quem respondeu foi o colaborador Y, o dismiss acima fecha o dele — ok.
        // Se quem respondeu foi gestor, Y ainda precisa fechar: já enviado.
        // Gestores (filhos) precisam fechar, exceto o que acabou de responder.
        var siblings = await db.Calls.AsNoTracking()
            .Where(c => c.ParentCallId == rootCallId)
            .Select(c => new { c.Id, c.ToPersonId })
            .ToListAsync();

        foreach (var s in siblings)
        {
            if (s.Id == exceptCallId && s.ToPersonId == exceptPersonId)
                continue;
            await hub.Clients.Group(GroupFor(s.ToPersonId)).SendAsync(HubEvents.CallDismissed, s.Id);
        }

        // Marca irmãos não respondidos como vistos (sem texto) para não re-escalar
        var unresolved = await db.Calls
            .Where(c => c.ParentCallId == rootCallId && c.SeenAt == null && c.Id != exceptCallId)
            .ToListAsync();
        if (unresolved.Count > 0)
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var u in unresolved)
            {
                u.SeenAt = now;
                u.DeliveredAt ??= now;
            }
            await db.SaveChangesAsync();
        }
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var personId = presence.SetOffline(Context.ConnectionId);
        if (personId is int id)
        {
            if (!presence.IsOnline(id))
            {
                await Clients.Others.SendAsync(HubEvents.PresenceChanged, id, false);
            }
            else
            {
                // Ainda online (ex.: serviço ficou) — atualiza disponibilidade
                var person = await db.People.Include(p => p.Sector)
                    .FirstOrDefaultAsync(p => p.Id == id);
                if (person is not null)
                    await Clients.Others.SendAsync(HubEvents.PersonUpserted, ToDto(person, true));
            }
        }
        await base.OnDisconnectedAsync(exception);
    }

    private async Task<List<PersonDto>> SnapshotAsync()
    {
        var people = await db.People.Include(p => p.Sector)
            .Where(p => p.IsActive)
            .OrderBy(p => p.Sector.Order).ThenBy(p => p.Sector.Name).ThenBy(p => p.FullName)
            .ToListAsync();
        return people.Select(p => ToDto(p, presence.IsOnline(p.Id))).ToList();
    }

    private PersonDto ToDto(Person p, bool online)
    {
        var updateState = p.ClientUninstalled
            ? "uninstalled"
            : presence.GetUpdateState(p.Id);
        var effectivelyOnline = online && !p.ClientUninstalled;
        return new(p.Id, p.FullName, p.MachineId, p.SectorId, p.Sector?.Name ?? "", p.Sector?.IsAdmin ?? false,
            effectivelyOnline, presence.GetAppVersion(p.Id), updateState,
            p.LastIpAddress, p.HostName, p.IsManager,
            effectivelyOnline && presence.IsAvailable(p.Id),
            p.Nickname, p.Extension);
    }

    private static string GroupFor(int personId) => $"person:{personId}";
}
