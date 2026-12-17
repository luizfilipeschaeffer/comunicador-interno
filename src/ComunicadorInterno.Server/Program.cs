using ComunicadorInterno.Server.Data;
using ComunicadorInterno.Server.Hubs;
using ComunicadorInterno.Server.Services;
using ComunicadorInterno.Shared;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

PersonMachine.SelfCheck();
HardwareId.SelfCheck();
AppFileLog.SelfCheck();
CallBusyRules.SelfCheck();
CallAbortRules.SelfCheck();

var builder = WebApplication.CreateBuilder(args);

var dataDir = Environment.GetEnvironmentVariable("COMUNICADOR_DATA_DIR");
if (string.IsNullOrWhiteSpace(dataDir))
    dataDir = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", "..", "data"));
Directory.CreateDirectory(dataDir);

var databaseUrl = Environment.GetEnvironmentVariable("COMUNICADOR_DATABASE_URL");
if (string.IsNullOrWhiteSpace(databaseUrl))
    databaseUrl = "Host=127.0.0.1;Port=5433;Database=comunicador;Username=comunicador;Password=comunicador";

builder.Services.AddDbContext<AppDbContext>(o => o.UseNpgsql(databaseUrl));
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
    var log = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DbBootstrap");
    // Portainer-safe: retry PG → prisma migrate → import SQLite do volume → seed
    await DbBootstrap.RunAsync(db, dataDir, databaseUrl, log);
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
var installPackageInfoPath = installPackagePath + ".json";

// PUT de release dispara instalação como SYSTEM em toda a frota → exige token.
var releaseToken = Environment.GetEnvironmentVariable("COMUNICADOR_RELEASE_TOKEN")?.Trim();
if (string.IsNullOrWhiteSpace(releaseToken))
    app.Logger.LogWarning("COMUNICADOR_RELEASE_TOKEN não configurado — PUT /api/releases* recusado (503).");

IResult? RejectWithoutReleaseToken(HttpRequest request)
{
    if (string.IsNullOrWhiteSpace(releaseToken))
        return Results.Problem("COMUNICADOR_RELEASE_TOKEN não configurado no servidor.", statusCode: 503);
    var got = Encoding.UTF8.GetBytes(request.Headers["X-Release-Token"].ToString());
    var expected = Encoding.UTF8.GetBytes(releaseToken);
    return CryptographicOperations.FixedTimeEquals(got, expected) ? null : Results.Unauthorized();
}

app.MapGet("/api/releases/install-package", () =>
{
    if (!File.Exists(installPackagePath))
        return Results.NotFound(new { error = "Install.exe ainda não foi publicado no server" });
    return Results.File(installPackagePath, "application/octet-stream", fileDownloadName: "Install.exe");
});

app.MapGet("/api/releases/install-package/info", () =>
{
    if (!File.Exists(installPackagePath) || !File.Exists(installPackageInfoPath))
        return Results.NotFound();
    var info = JsonSerializer.Deserialize<SilentInstallUpdate.InstallPackageInfo>(
        File.ReadAllText(installPackageInfoPath), new JsonSerializerOptions(JsonSerializerDefaults.Web));
    return info is null ? Results.NotFound() : Results.Ok(info);
});

app.MapPut("/api/releases/install-package", async (HttpRequest request, IHubContext<CallsHub> hub) =>
{
    if (RejectWithoutReleaseToken(request) is { } rejected)
        return rejected;

    // Install.exe self-contained passa do limite padrão do Kestrel (30 MB).
    if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } sizeLimit)
        sizeLimit.MaxRequestBodySize = 512L * 1024 * 1024;

    var version = request.Headers["X-Release-Version"].ToString().Trim().TrimStart('v', 'V');
    if (string.IsNullOrWhiteSpace(version))
        return Results.BadRequest(new { error = "header X-Release-Version é obrigatório" });

    Directory.CreateDirectory(packagesDir);
    var tmp = installPackagePath + ".upload";
    try
    {
        await using (var fs = File.Create(tmp))
            await request.Body.CopyToAsync(fs);
        if (new FileInfo(tmp).Length < 1024)
            return Results.BadRequest(new { error = "pacote vazio" });
        string sha;
        await using (var fs = File.OpenRead(tmp))
            sha = Convert.ToHexString(await SHA256.HashDataAsync(fs));

        File.Copy(tmp, installPackagePath, overwrite: true);
        var info = new SilentInstallUpdate.InstallPackageInfo(version, sha);
        File.WriteAllText(installPackageInfoPath,
            JsonSerializer.Serialize(info, new JsonSerializerOptions(JsonSerializerDefaults.Web)));

        // Avisa toda a frota: o serviço (SYSTEM) de cada PC dispara o quiet update com jitter.
        // App "all": agentes antigos ignoram (só tratavam "client") — não geram falso "failed".
        await hub.Clients.All.SendAsync(HubEvents.UpdateAvailable,
            new UpdateAvailableDto("all", version, SilentInstallUpdate.InstallPackageApiPath, sha));
        AppFileLog.Info("Server", $"install-package {version} sha={sha} publicado + broadcast UpdateAvailable");

        return Results.Ok(new
        {
            path = installPackagePath,
            bytes = new FileInfo(installPackagePath).Length,
            version,
            sha256 = sha
        });
    }
    finally
    {
        try { File.Delete(tmp); } catch { /* ignore */ }
    }
});

// packagePath = URL HTTPS do Install.exe no GitHub Releases (clients baixam direto).
app.MapPut("/api/releases", async (HttpRequest request, AppReleaseDto body, AppDbContext db) =>
{
    if (RejectWithoutReleaseToken(request) is { } rejected)
        return rejected;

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
        var rows = await db.Calls.AsNoTracking()
            .Where(c => c.ToPersonId == personId)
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
                c.FromPerson.FullName,
                c.ToPerson.FullName,
                c.ToPerson.Sector.Name))
            .ToListAsync();

        return Results.Ok(rows);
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
                c.FromPerson.FullName,
                c.ToPerson.FullName,
                c.ToPerson.Sector.Name))
            .ToListAsync();

        return Results.Ok(rows);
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
