using ComunicadorInterno.Server.Data;
using ComunicadorInterno.Server.Hubs;
using ComunicadorInterno.Server.Services;
using ComunicadorInterno.Shared;
using Microsoft.EntityFrameworkCore;

PersonMachine.SelfCheck();
HardwareId.SelfCheck();
AppFileLog.SelfCheck();
CallBusyRules.SelfCheck();

var builder = WebApplication.CreateBuilder(args);

var dataDir = Environment.GetEnvironmentVariable("COMUNICADOR_DATA_DIR");
if (string.IsNullOrWhiteSpace(dataDir))
    dataDir = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", "..", "data"));
Directory.CreateDirectory(dataDir);
var dbPath = Path.Combine(dataDir, "comunicador.db");

builder.Services.AddDbContext<AppDbContext>(o =>
    o.UseSqlite($"Data Source={dbPath};Cache=Shared;Default Timeout=5"));
builder.Services.AddSingleton<PresenceTracker>();
builder.Services.AddSignalR();
builder.Services.AddHostedService<LanDiscoveryBeacon>();
builder.Services.AddHostedService<UpdateStateSweeper>();
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
    p.AllowAnyHeader().AllowAnyMethod().SetIsOriginAllowed(_ => true).AllowCredentials()));

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await DbSeed.InitializeAsync(db);
}

app.UseCors();

app.MapGet("/health", () => Results.Ok(new { status = "ok", service = AppConstants.ServiceName }));

app.MapGet("/api/sectors", async (AppDbContext db) =>
{
    var sectors = await db.Sectors
        .OrderBy(s => s.Order).ThenBy(s => s.Name)
        .Select(s => new SectorDto(s.Id, s.Name, s.IsAdmin, s.Order))
        .ToListAsync();
    return Results.Ok(sectors);
});

app.MapGet("/api/people", async (AppDbContext db, PresenceTracker presence) =>
{
    var people = await db.People.Include(p => p.Sector)
        .Where(p => p.IsActive)
        .OrderBy(p => p.Sector.Order).ThenBy(p => p.Sector.Name).ThenBy(p => p.FullName)
        .ToListAsync();
    return Results.Ok(people.Select(p =>
    {
        var updateState = p.ClientUninstalled ? "uninstalled" : presence.GetUpdateState(p.Id);
        var online = !p.ClientUninstalled && presence.IsOnline(p.Id);
        var available = online && presence.IsAvailable(p.Id);
        return new PersonDto(p.Id, p.FullName, p.MachineId, p.SectorId, p.Sector.Name, p.Sector.IsAdmin,
            online, presence.GetAppVersion(p.Id), updateState,
            p.LastIpAddress, p.HostName, p.IsManager, available, p.Nickname, p.Extension);
    }));
});

// Install.exe hospedado no server — fallback LAN se GitHub Releases estiver inacessível.
// Rotas literais ANTES de /api/releases/{app}.
var packagesDir = Path.Combine(dataDir, "packages");
Directory.CreateDirectory(packagesDir);
var installPackagePath = Path.Combine(packagesDir, "Install.exe");

app.MapGet("/api/releases/install-package", () =>
{
    if (!File.Exists(installPackagePath))
        return Results.NotFound(new { error = "Install.exe ainda não foi publicado no server" });
    return Results.File(installPackagePath, "application/octet-stream", fileDownloadName: "Install.exe");
});

app.MapPut("/api/releases/install-package", async (HttpRequest request) =>
{
    Directory.CreateDirectory(packagesDir);
    var tmp = installPackagePath + ".upload";
    try
    {
        await using (var fs = File.Create(tmp))
            await request.Body.CopyToAsync(fs);
        if (new FileInfo(tmp).Length < 1024)
            return Results.BadRequest(new { error = "pacote vazio" });
        File.Copy(tmp, installPackagePath, overwrite: true);
        return Results.Ok(new
        {
            path = installPackagePath,
            bytes = new FileInfo(installPackagePath).Length
        });
    }
    finally
    {
        try { File.Delete(tmp); } catch { /* ignore */ }
    }
});

// packagePath = URL HTTPS do Install.exe no GitHub Releases (clients baixam direto).
app.MapPut("/api/releases", async (AppReleaseDto body, AppDbContext db) =>
{
    var app = (body.App ?? "").Trim().ToLowerInvariant();
    if (app is not ("client" or "admin" or "admin-simple"))
        return Results.BadRequest(new { error = "app deve ser client, admin ou admin-simple" });
    if (string.IsNullOrWhiteSpace(body.Version) || string.IsNullOrWhiteSpace(body.PackagePath))
        return Results.BadRequest(new { error = "version e packagePath são obrigatórios" });

    var packagePath = body.PackagePath.Trim();
    if (!(packagePath.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
          || packagePath.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
        return Results.BadRequest(new { error = "packagePath deve ser URL http(s) do asset (GitHub Releases)" });

    var row = await db.AppReleases.FirstOrDefaultAsync(r => r.App == app);
    if (row is null)
    {
        row = new AppRelease { App = app };
        db.AppReleases.Add(row);
    }

    row.Version = body.Version.Trim();
    row.PackagePath = packagePath;
    row.PackageSha256 = (body.PackageSha256 ?? "").Trim().ToUpperInvariant();
    row.UpdatedAt = DateTimeOffset.UtcNow;
    await db.SaveChangesAsync();
    return Results.Ok(new AppReleaseDto(row.App, row.Version, row.PackagePath, row.PackageSha256));
});

app.MapGet("/api/releases/{app}", async (string app, AppDbContext db) =>
{
    var key = app.Trim().ToLowerInvariant();
    var row = await db.AppReleases.AsNoTracking().FirstOrDefaultAsync(r => r.App == key);
    if (row is null)
        return Results.NotFound();
    return Results.Ok(new AppReleaseDto(row.App, row.Version, row.PackagePath, row.PackageSha256));
});

app.MapGet("/api/templates", async (AppDbContext db) =>
{
    var templates = await db.MessageTemplates.Where(t => t.IsActive)
        .OrderBy(t => t.Title)
        .ToListAsync();
    return Results.Ok(templates.Select(t =>
        new MessageTemplateDto(t.Id, t.Code, t.Title, t.Body, t.BackgroundHex, DbSeed.ParseResponses(t.ResponsesJson))));
});

app.MapGet("/api/people/{personId:int}/calls", async (int personId, AppDbContext db) =>
{
    try
    {
        // SQLite não ordena DateTimeOffset no SQL — ordena em memória
        var rows = await db.Calls.AsNoTracking()
            .Where(c => c.ToPersonId == personId)
            .Select(c => new
            {
                c.Id,
                c.MessageTitle,
                c.MessageBody,
                c.SentAt,
                c.DeliveredAt,
                c.SeenAt,
                c.ResponseText,
                FromName = c.FromPerson.FullName,
                ToName = c.ToPerson.FullName,
                ToSectorName = c.ToPerson.Sector.Name
            })
            .ToListAsync();

        return Results.Ok(rows
            .OrderByDescending(c => c.SentAt)
            .Take(100)
            .Select(c => new CallHistoryItemDto(
                c.Id,
                c.MessageTitle,
                c.MessageBody,
                c.SentAt,
                c.DeliveredAt,
                c.SeenAt,
                c.ResponseText,
                c.FromName,
                c.ToName,
                c.ToSectorName)));
    }
    catch (Exception ex)
    {
        return Results.Problem(
            detail: ex.Message,
            title: "Falha ao carregar histórico",
            statusCode: 500);
    }
});

app.MapGet("/api/calls", async (AppDbContext db, string? range) =>
{
    try
    {
        var now = DateTimeOffset.Now;
        var start = range?.Trim().ToLowerInvariant() switch
        {
            "week" => StartOfWeek(now),
            "month" => new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, now.Offset),
            _ => new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, now.Offset)
        };

        var rows = await db.Calls.AsNoTracking()
            .Select(c => new
            {
                c.Id,
                c.MessageTitle,
                c.MessageBody,
                c.SentAt,
                c.DeliveredAt,
                c.SeenAt,
                c.ResponseText,
                FromName = c.FromPerson.FullName,
                ToName = c.ToPerson.FullName,
                ToSectorName = c.ToPerson.Sector.Name
            })
            .ToListAsync();

        return Results.Ok(rows
            .Where(c => c.SentAt >= start)
            .OrderByDescending(c => c.SentAt)
            .Take(500)
            .Select(c => new CallHistoryItemDto(
                c.Id,
                c.MessageTitle,
                c.MessageBody,
                c.SentAt,
                c.DeliveredAt,
                c.SeenAt,
                c.ResponseText,
                c.FromName,
                c.ToName,
                c.ToSectorName)));
    }
    catch (Exception ex)
    {
        return Results.Problem(
            detail: ex.Message,
            title: "Falha ao carregar solicitações",
            statusCode: 500);
    }
});

static DateTimeOffset StartOfWeek(DateTimeOffset now)
{
    // Segunda-feira como início da semana
    var diff = ((int)now.DayOfWeek + 6) % 7;
    var day = now.Date.AddDays(-diff);
    return new DateTimeOffset(day, now.Offset);
}

app.MapHub<CallsHub>(AppConstants.HubPath);

app.Run();
