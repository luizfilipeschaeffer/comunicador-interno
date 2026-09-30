using ComunicadorInterno.Server.Data;
using ComunicadorInterno.Server.Hubs;
using ComunicadorInterno.Server.Services;
using ComunicadorInterno.Shared;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var dataDir = Environment.GetEnvironmentVariable("COMUNICADOR_DATA_DIR");
if (string.IsNullOrWhiteSpace(dataDir))
    dataDir = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", "..", "data"));
Directory.CreateDirectory(dataDir);
var dbPath = Path.Combine(dataDir, "comunicador.db");

builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite($"Data Source={dbPath}"));
builder.Services.AddSingleton<PresenceTracker>();
builder.Services.AddSignalR();
builder.Services.AddHostedService<LanDiscoveryBeacon>();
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
        new PersonDto(p.Id, p.FullName, p.MachineId, p.SectorId, p.Sector.Name, p.Sector.IsAdmin, presence.IsOnline(p.Id))));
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
                c.ResponseText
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
                c.ResponseText)));
    }
    catch (Exception ex)
    {
        return Results.Problem(
            detail: ex.Message,
            title: "Falha ao carregar histórico",
            statusCode: 500);
    }
});

app.MapHub<CallsHub>(AppConstants.HubPath);

app.Run();
