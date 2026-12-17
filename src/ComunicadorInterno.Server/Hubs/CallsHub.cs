using ComunicadorInterno.Server.Data;
using ComunicadorInterno.Server.Services;
using ComunicadorInterno.Shared;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace ComunicadorInterno.Server.Hubs;

public class CallsHub(
    AppDbContext db,
    PresenceTracker presence) : Hub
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
        var person = await FindPersonForRegisterAsync(
            machineId, mac, request.AsAdmin,
            machineGuid: request.MachineGuid,
            hostName: request.HostName);
        var isManager = !request.AsAdmin && request.IsManager;

        if (person is null)
        {
            await EnsureNoMacHostCollisionAsync(mac, request.HostName, request.AsAdmin, exceptPersonId: null);
            person = new Person
            {
                MachineId = machineId,
                MacAddress = mac,
                MachineGuid = NormalizeGuid(request.MachineGuid),
                FullName = request.FullName.Trim(),
                SectorId = sector.Id,
                Sector = sector,
                IsManager = isManager
            };
            db.People.Add(person);
        }
        else if (!person.IsActive)
        {
            await EnsureNoMacHostCollisionAsync(mac, request.HostName, request.AsAdmin, person.Id);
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
            await EnsureNoMacHostCollisionAsync(mac, request.HostName, request.AsAdmin, person.Id);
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

        ApplyHardware(person, machineId, mac, request.IpAddress, request.HostName, request.MachineGuid);
        await db.SaveChangesAsync();
        await db.Entry(person).Reference(p => p.Sector).LoadAsync();

        await KickForeignMacAsync(person.Id, mac);
        presence.SetOnline(person.Id, Context.ConnectionId, available: true, rawMac: mac);
        // Não zerar update state aqui — agente reporta outdated/ok; Join forçando "ok" mascarava falha.
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupFor(person.Id));
        var dto = ToDto(person, true);
        await Clients.Others.SendAsync(HubEvents.PersonUpserted, dto);
        await Clients.Others.SendAsync(HubEvents.PresenceChanged, person.Id, true);

        // Snapshot no Register: o client não precisa chamar Join em seguida.
        var people = await SnapshotAsync();
        await Clients.Caller.SendAsync(HubEvents.PeopleSnapshot, people);
        return dto;
    }

    public async Task<PersonDto?> FindByMachine(string machineId, string? machineGuid = null)
    {
        var key = (machineId ?? "").Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(key) && string.IsNullOrWhiteSpace(machineGuid))
            return null;

        var asAdmin = key.EndsWith(AppConstants.AdminMachineSuffix, StringComparison.Ordinal);
        var qualified = string.IsNullOrWhiteSpace(key)
            ? ""
            : AppConstants.MachineIdForRole(key, asAdmin);
        var mac = AppConstants.RawMacFromMachineId(qualified);

        var person = await FindPersonForRegisterAsync(
            qualified, mac, asAdmin, activeOnly: true, migrateId: false, machineGuid: machineGuid);
        return person is null ? null : ToDto(person, presence.IsOnline(person.Id));
    }

    private async Task<Person?> FindPersonForRegisterAsync(
        string machineId,
        string mac,
        bool asAdmin,
        bool activeOnly = false,
        bool migrateId = true,
        string? machineGuid = null,
        string? hostName = null)
    {
        var guid = NormalizeGuid(machineGuid);

        // 1) MachineGuid + papel (sobrevive a troca de MAC virtual→físico)
        if (!string.IsNullOrWhiteSpace(guid))
        {
            var byGuid = await db.People.Include(p => p.Sector)
                .Where(p => (!activeOnly || p.IsActive) && p.MachineGuid == guid)
                .ToListAsync();
            var hit = byGuid.FirstOrDefault(p => p.Sector.IsAdmin == asAdmin);
            if (hit is not null)
            {
                if (migrateId && !string.IsNullOrWhiteSpace(machineId) && hit.MachineId != machineId)
                    hit.MachineId = machineId;
                return hit;
            }
        }

        // 2) Match exato do MachineId (MAC ou MAC|ADM) — ignora MAC unstable compartilhado
        if (!string.IsNullOrWhiteSpace(machineId) && !HardwareId.IsUnstableMac(machineId))
        {
            var person = await db.People.Include(p => p.Sector)
                .FirstOrDefaultAsync(p => p.MachineId == machineId && (!activeOnly || p.IsActive));
            if (person is not null)
                return person;
        }

        // 3) MAC físico + papel
        if (!string.IsNullOrWhiteSpace(mac) && !HardwareId.IsUnstableMac(mac))
        {
            var candidates = await db.People.Include(p => p.Sector)
                .Where(p => (!activeOnly || p.IsActive) && (p.MachineId == mac || p.MacAddress == mac
                    || p.MachineId == mac + AppConstants.AdminMachineSuffix))
                .ToListAsync();

            var person = candidates.FirstOrDefault(p => p.Sector.IsAdmin == asAdmin);
            if (person is not null)
            {
                if (migrateId && !string.IsNullOrWhiteSpace(machineId) && person.MachineId != machineId)
                    person.MachineId = machineId;
                return person;
            }
        }

        // 4) Heal: mesmo HostName + papel com MAC unstable antigo → migra para MAC novo
        var host = (hostName ?? "").Trim();
        if (!string.IsNullOrWhiteSpace(host) && !string.IsNullOrWhiteSpace(mac) && !HardwareId.IsUnstableMac(mac))
        {
            var byHost = await db.People.Include(p => p.Sector)
                .Where(p => (!activeOnly || p.IsActive) && p.HostName != null)
                .ToListAsync();
            var heal = byHost.FirstOrDefault(p =>
                p.Sector.IsAdmin == asAdmin
                && string.Equals(p.HostName, host, StringComparison.OrdinalIgnoreCase)
                && HardwareId.IsUnstableMac(p.MacAddress));
            if (heal is not null)
            {
                AppFileLog.Warn("Server",
                    $"heal unstable mac personId={heal.Id} name={heal.FullName} old={heal.MacAddress} new={mac} host={host}");
                if (migrateId && !string.IsNullOrWhiteSpace(machineId))
                    heal.MachineId = machineId;
                heal.MacAddress = mac;
                return heal;
            }
        }

        return null;
    }

    /// <summary>
    /// Mesmo MAC (não-unstable) + mesmo papel + outro HostName = colisão — não misturar PCs.
    /// </summary>
    private async Task EnsureNoMacHostCollisionAsync(
        string mac, string? hostName, bool asAdmin, int? exceptPersonId)
    {
        if (string.IsNullOrWhiteSpace(mac) || HardwareId.IsUnstableMac(mac))
            return;
        var host = (hostName ?? "").Trim();
        if (string.IsNullOrWhiteSpace(host))
            return;

        var others = await db.People.Include(p => p.Sector)
            .Where(p => p.IsActive
                && (exceptPersonId == null || p.Id != exceptPersonId)
                && (p.MacAddress == mac
                    || p.MachineId == mac
                    || p.MachineId == mac + AppConstants.AdminMachineSuffix))
            .ToListAsync();

        var clash = others.FirstOrDefault(p =>
            p.Sector.IsAdmin == asAdmin
            && !string.IsNullOrWhiteSpace(p.HostName)
            && !string.Equals(p.HostName, host, StringComparison.OrdinalIgnoreCase));
        if (clash is null)
            return;

        AppFileLog.Warn("Server",
            $"mac/host collision reject mac={mac} offeredHost={host} heldBy={clash.Id}:{clash.FullName}@{clash.HostName}");
        throw new HubException(
            $"MAC {mac} já está ligado a '{clash.FullName}' ({clash.HostName}). Não pode registrar '{host}' no mesmo papel.");
    }

    private static string? NormalizeGuid(string? machineGuid)
    {
        var g = (machineGuid ?? "").Trim();
        return string.IsNullOrWhiteSpace(g) ? null : g.ToUpperInvariant();
    }

    public async Task Join(
        int personId,
        string? appVersion = null,
        bool available = true,
        string? machineId = null,
        string? machineGuid = null)
    {
        var person = await db.People.Include(p => p.Sector)
            .FirstOrDefaultAsync(p => p.Id == personId && p.IsActive)
            ?? throw new HubException("Pessoa não encontrada.");

        // machineId obrigatório — Join sem MAC misturava PCs distintos no mesmo person:{id}
        if (string.IsNullOrWhiteSpace(machineId))
        {
            AppFileLog.Warn("Server", $"join reject personId={personId}: MachineId vazio");
            throw new HubException("MachineId é obrigatório no Join.");
        }

        var guid = NormalizeGuid(machineGuid);
        var macOk = PersonMachine.Matches(machineId, person.MachineId, person.MacAddress);
        var guidOk = !string.IsNullOrWhiteSpace(guid)
            && !string.IsNullOrWhiteSpace(person.MachineGuid)
            && string.Equals(guid, person.MachineGuid, StringComparison.OrdinalIgnoreCase);

        // Heal Join: PersonId certo (MachineGuid) mas MAC mudou de Npcap→físico
        if (!macOk && guidOk && !HardwareId.IsUnstableMac(machineId))
        {
            var newMac = AppConstants.RawMacFromMachineId(machineId);
            AppFileLog.Warn("Server",
                $"join heal mac personId={personId} old={person.MacAddress} new={newMac} guid={guid}");
            person.MachineId = AppConstants.MachineIdForRole(machineId, person.Sector.IsAdmin);
            person.MacAddress = newMac;
            person.UpdatedAt = DateTimeOffset.UtcNow;
            macOk = true;
        }

        if (!macOk)
        {
            AppFileLog.Warn("Server",
                $"join reject personId={personId} offered={machineId} stored={person.MachineId}/{person.MacAddress} name={person.FullName}");
            throw new HubException("MachineId não corresponde a esta pessoa.");
        }

        var rawMac = AppConstants.RawMacFromMachineId(machineId);
        if (!string.IsNullOrWhiteSpace(guid))
            person.MachineGuid = guid;

        if (person.ClientUninstalled)
        {
            person.ClientUninstalled = false;
            person.UpdatedAt = DateTimeOffset.UtcNow;
        }

        if (db.ChangeTracker.HasChanges())
            await db.SaveChangesAsync();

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

        // Reentrega call que caiu numa janela offline/reconexão (só clients; Admin não recebe calls).
        if (!person.Sector.IsAdmin)
        {
            try { await RedeliverPendingAsync(personId); }
            catch (Exception ex) { AppFileLog.Warn("Server", $"redeliver fail personId={personId}: {ex.Message}"); }
        }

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
        var localVer = presence.GetAppVersion(targetPersonId);
        if (!AppVersion.IsNewer(dto.Version, localVer))
        {
            // Já na versão alvo — não deixa o card preso em "Atualizando…"
            presence.SetUpdateState(targetPersonId, "ok");
            await Clients.Others.SendAsync(HubEvents.PersonUpserted, ToDto(target, online: true));
            return;
        }

        await Clients.Group(GroupFor(targetPersonId)).SendAsync(HubEvents.UpdateAvailable, dto);
        presence.SetUpdateState(targetPersonId, "updating");
        await Clients.Others.SendAsync(HubEvents.PersonUpserted, ToDto(target, online: true));
    }

    /// <summary>
    /// Preferir latest do GitHub; fallback AppReleases no DB.
    /// PackagePath = URL HTTPS do Install.exe.
    /// </summary>
    private async Task<UpdateAvailableDto> BuildClientUpdateDtoAsync()
    {
        var gh = await GitHubRelease.TryGetLatestAsync();
        if (gh is not null)
            return new UpdateAvailableDto("client", gh.Version, gh.InstallDownloadUrl, null);

        var release = await db.AppReleases.AsNoTracking()
            .FirstOrDefaultAsync(r => r.App == "client");
        if (release is null || string.IsNullOrWhiteSpace(release.Version))
            throw new HubException("Nenhum release de client no GitHub nem no servidor.");

        var packagePath = release.PackagePath?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(packagePath)
            || packagePath.Contains("comunicador-hold", StringComparison.OrdinalIgnoreCase)
            || (!SilentInstallUpdate.IsHttpUrl(packagePath)
                && packagePath.Contains('\\', StringComparison.Ordinal)))
        {
            packagePath = SilentInstallUpdate.ReleaseDownloadUrl(release.Version);
        }

        return new UpdateAvailableDto(
            "client", release.Version, packagePath, release.PackageSha256);
    }

    private static void ApplyHardware(
        Person person, string machineId, string mac, string? ip, string? hostName, string? machineGuid = null)
    {
        person.MachineId = machineId;
        person.MacAddress = mac;
        var guid = NormalizeGuid(machineGuid);
        if (!string.IsNullOrWhiteSpace(guid))
            person.MachineGuid = guid;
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
            await DeactivatePersonAsync(person);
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

    /// <summary>CLI / instalador: soft-delete pelo MachineId (Client ou Admin via sufixo |ADM).</summary>
    public async Task ReportClientUninstalled(string machineId)
    {
        var raw = (machineId ?? "").Trim().ToUpperInvariant();
        var asAdmin = raw.EndsWith(AppConstants.AdminMachineSuffix, StringComparison.Ordinal);
        var key = AppConstants.MachineIdForRole(raw, asAdmin);
        var mac = AppConstants.RawMacFromMachineId(key);
        var person = await FindPersonForRegisterAsync(key, mac, asAdmin, activeOnly: true, migrateId: false)
            ?? throw new HubException("Colaborador não encontrado.");

        await DeactivatePersonAsync(person);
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

        await DeactivatePersonAsync(person);
    }

    /// <summary>Soft-delete: some do painel; RegisterPerson reativa no reinstall.</summary>
    private async Task DeactivatePersonAsync(Person person)
    {
        person.IsActive = false;
        person.ClientUninstalled = true;
        person.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();

        var personId = person.Id;
        presence.SetUpdateState(personId, "uninstalled");
        var connections = presence.GetConnections(personId).ToList();
        await Clients.All.SendAsync(HubEvents.PersonRemoved, personId);
        await Clients.All.SendAsync(HubEvents.PresenceChanged, personId, false);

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
        else
        {
            if (!presence.IsAvailable(to.Id))
            {
                var unavailable = new CallStatusDto(
                    call.Id, to.Id, "unavailable", null, null, null, call.SentAt, title);
                await Clients.Group(GroupFor(from.Id)).SendAsync(HubEvents.CallStatusChanged, unavailable);
            }

            // Entrega mesmo "indisponível": o flag pode estar desatualizado (desbloqueio durante
            // reconexão) e, se a tela estiver bloqueada, o alerta aguarda o desbloqueio.
            // A conexão do serviço (Session 0) não trata IncomingCall — sem efeito lá.
            await Clients.Group(GroupFor(to.Id)).SendAsync(HubEvents.IncomingCall, evt);
        }

        return evt;
    }

    /// <summary>Janela para reentregar call aberta que nunca chegou ao agente (offline / queda).</summary>
    private static readonly TimeSpan RedeliverWindow = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Reentrega à conexão que acabou de entrar a call raiz aberta e ainda não entregue.
    /// Só DeliveredAt == null: evita duplicar overlay já exibido antes da queda.
    /// </summary>
    private async Task RedeliverPendingAsync(int personId)
    {
        var since = DateTimeOffset.UtcNow - RedeliverWindow;
        var pending = await db.Calls.AsNoTracking()
            .Include(c => c.FromPerson)
            .Where(c => c.ToPersonId == personId
                        && c.ParentCallId == null
                        && c.SeenAt == null
                        && c.DeliveredAt == null
                        && c.SentAt >= since)
            .OrderByDescending(c => c.SentAt)
            .FirstOrDefaultAsync();
        if (pending is null)
            return;

        var evt = new CallEventDto(
            pending.Id,
            pending.FromPersonId,
            pending.FromPerson.FullName,
            pending.ToPersonId,
            pending.MessageTitle,
            pending.MessageBody,
            pending.BackgroundHex,
            DbSeed.ParseResponses(pending.ResponsesJson),
            pending.SentAt);

        AppFileLog.Info("Server", $"redeliver callId={pending.Id} toPersonId={personId} conn={Context.ConnectionId}");
        await Clients.Caller.SendAsync(HubEvents.IncomingCall, evt);
    }

    public async Task AckCall(AckCallRequest request)
    {
        var call = await db.Calls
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

        await db.SaveChangesAsync();

        string? responseColor = null;
        if (!string.IsNullOrWhiteSpace(call.ResponseText))
        {
            var options = DbSeed.ParseResponses(call.ResponsesJson);
            responseColor = options
                .FirstOrDefault(o => string.Equals(o.Label, call.ResponseText, StringComparison.OrdinalIgnoreCase))
                ?.ColorHex;
        }

        var status = new CallStatusDto(
            call.Id,
            call.ToPersonId,
            "seen",
            call.DeliveredAt,
            call.SeenAt,
            call.ResponseText,
            call.SentAt,
            call.MessageTitle,
            responseColor,
            responderName);

        await Clients.Group(GroupFor(call.FromPersonId)).SendAsync(HubEvents.CallStatusChanged, status);
        await DismissCallAsync(call.Id);
    }

    /// <summary>Admin cancela calls abertas dos destinatários (overlay some no Client).</summary>
    public async Task AbortOpenCalls(int byAdminPersonId, int[] toPersonIds)
    {
        var from = await db.People.Include(p => p.Sector)
            .FirstOrDefaultAsync(p => p.Id == byAdminPersonId && p.IsActive)
            ?? throw new HubException("Remetente não encontrado.");

        if (!from.Sector.IsAdmin)
            throw new HubException("Apenas o grupo ADM pode abortar mensagens.");

        if (toPersonIds is null || toPersonIds.Length == 0)
            return;

        foreach (var toPersonId in toPersonIds.Distinct())
            await CloseOpenRootsAsync(toPersonId, "aborted");
    }

    /// <summary>Fecha roots abertos do destinatário antes de uma nova call (uma ativa por pessoa).</summary>
    private Task SupersedeOpenRootsAsync(int toPersonId) =>
        CloseOpenRootsAsync(toPersonId, "superseded");

    private async Task CloseOpenRootsAsync(int toPersonId, string status)
    {
        var openRoots = await db.Calls
            .Where(c => c.ToPersonId == toPersonId && c.ParentCallId == null && c.SeenAt == null)
            .ToListAsync();
        if (openRoots.Count == 0)
            return;

        var now = DateTimeOffset.UtcNow;
        foreach (var root in openRoots)
        {
            root.SeenAt = now;
            root.DeliveredAt ??= now;

            await db.SaveChangesAsync();

            var dto = new CallStatusDto(
                root.Id, root.ToPersonId, status,
                root.DeliveredAt, root.SeenAt, null,
                root.SentAt, root.MessageTitle);
            await Clients.Group(GroupFor(root.FromPersonId))
                .SendAsync(HubEvents.CallStatusChanged, dto);

            await DismissCallAsync(root.Id);
        }
    }

    private async Task DismissCallAsync(int callId)
    {
        var toPersonId = (await db.Calls.AsNoTracking().FirstAsync(c => c.Id == callId)).ToPersonId;
        await Clients.Group(GroupFor(toPersonId)).SendAsync(HubEvents.CallDismissed, callId);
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
