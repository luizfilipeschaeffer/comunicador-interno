using System.Text.Json;
using ComunicadorInterno.Shared;
using Microsoft.EntityFrameworkCore;

namespace ComunicadorInterno.Server.Data;

public static class DbSeed
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static async Task InitializeAsync(AppDbContext db)
    {
        await db.Database.EnsureCreatedAsync();
        await EnsureSchemaAsync(db);

        if (!await db.Sectors.AnyAsync(s => s.IsAdmin))
        {
            db.Sectors.Add(new Sector
            {
                Name = AppConstants.AdminSectorName,
                NormalizedName = AppConstants.AdminSectorName.ToUpperInvariant(),
                IsAdmin = true,
                Order = 0
            });
        }

        var order = 10;
        foreach (var name in AppConstants.ClientSectors)
        {
            var normalized = name.ToUpperInvariant();
            if (!await db.Sectors.AnyAsync(s => s.NormalizedName == normalized))
            {
                db.Sectors.Add(new Sector
                {
                    Name = name,
                    NormalizedName = normalized,
                    IsAdmin = false,
                    Order = order
                });
            }

            order += 10;
        }

        await UpsertTemplatesAsync(db);
        await db.SaveChangesAsync();
    }

    private static async Task EnsureSchemaAsync(AppDbContext db)
    {
        // ponytail: EnsureCreated não recria tabela dropada se o DB já existe — CREATE explícito
        if (!await HasColumnAsync(db, "MessageTemplates", "Code"))
        {
            await db.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS MessageTemplates");
            await db.Database.ExecuteSqlRawAsync(
                """
                CREATE TABLE "MessageTemplates" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_MessageTemplates" PRIMARY KEY AUTOINCREMENT,
                    "Code" TEXT NOT NULL,
                    "Title" TEXT NOT NULL,
                    "Body" TEXT NOT NULL,
                    "BackgroundHex" TEXT NOT NULL,
                    "ResponsesJson" TEXT NOT NULL,
                    "IsActive" INTEGER NOT NULL
                )
                """);
            await db.Database.ExecuteSqlRawAsync(
                """CREATE UNIQUE INDEX "IX_MessageTemplates_Code" ON "MessageTemplates" ("Code")""");
        }

        if (!await TableExistsAsync(db, "AppReleases"))
        {
            await db.Database.ExecuteSqlRawAsync(
                """
                CREATE TABLE "AppReleases" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_AppReleases" PRIMARY KEY AUTOINCREMENT,
                    "App" TEXT NOT NULL,
                    "Version" TEXT NOT NULL,
                    "PackagePath" TEXT NOT NULL,
                    "PackageSha256" TEXT NOT NULL DEFAULT '',
                    "UpdatedAt" TEXT NOT NULL
                )
                """);
            await db.Database.ExecuteSqlRawAsync(
                """CREATE UNIQUE INDEX "IX_AppReleases_App" ON "AppReleases" ("App")""");
        }

        if (await TableExistsAsync(db, "AppReleases")
            && !await HasColumnAsync(db, "AppReleases", "PackageSha256"))
        {
            await db.Database.ExecuteSqlRawAsync(
                """ALTER TABLE "AppReleases" ADD COLUMN "PackageSha256" TEXT NOT NULL DEFAULT ''""");
        }

        if (!await HasColumnAsync(db, "Calls", "ResponseText")
            || !await HasColumnAsync(db, "Calls", "BackgroundHex")
            || !await HasColumnAsync(db, "Calls", "ResponsesJson"))
        {
            await db.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS Calls");
            await db.Database.ExecuteSqlRawAsync(
                """
                CREATE TABLE "Calls" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_Calls" PRIMARY KEY AUTOINCREMENT,
                    "FromPersonId" INTEGER NOT NULL,
                    "ToPersonId" INTEGER NOT NULL,
                    "MessageTitle" TEXT NOT NULL,
                    "MessageBody" TEXT NOT NULL,
                    "BackgroundHex" TEXT NOT NULL,
                    "ResponsesJson" TEXT NOT NULL,
                    "ResponseText" TEXT NULL,
                    "ParentCallId" INTEGER NULL,
                    "ResponderPersonId" INTEGER NULL,
                    "SentAt" TEXT NOT NULL,
                    "DeliveredAt" TEXT NULL,
                    "SeenAt" TEXT NULL,
                    CONSTRAINT "FK_Calls_People_FromPersonId" FOREIGN KEY ("FromPersonId") REFERENCES "People" ("Id") ON DELETE RESTRICT,
                    CONSTRAINT "FK_Calls_People_ToPersonId" FOREIGN KEY ("ToPersonId") REFERENCES "People" ("Id") ON DELETE RESTRICT
                )
                """);
        }

        if (await TableExistsAsync(db, "People"))
        {
            if (!await HasColumnAsync(db, "People", "MacAddress"))
                await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "People" ADD COLUMN "MacAddress" TEXT NOT NULL DEFAULT ''""");
            if (!await HasColumnAsync(db, "People", "LastIpAddress"))
                await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "People" ADD COLUMN "LastIpAddress" TEXT NULL""");
            if (!await HasColumnAsync(db, "People", "HostName"))
                await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "People" ADD COLUMN "HostName" TEXT NULL""");
            if (!await HasColumnAsync(db, "People", "LastSeenAt"))
                await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "People" ADD COLUMN "LastSeenAt" TEXT NULL""");
            if (!await HasColumnAsync(db, "People", "IsManager"))
                await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "People" ADD COLUMN "IsManager" INTEGER NOT NULL DEFAULT 0""");
            if (!await HasColumnAsync(db, "People", "ClientUninstalled"))
                await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "People" ADD COLUMN "ClientUninstalled" INTEGER NOT NULL DEFAULT 0""");
            if (!await HasColumnAsync(db, "People", "Nickname"))
                await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "People" ADD COLUMN "Nickname" TEXT NULL""");
            if (!await HasColumnAsync(db, "People", "Extension"))
                await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "People" ADD COLUMN "Extension" TEXT NULL""");
            if (!await HasColumnAsync(db, "People", "MachineGuid"))
                await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "People" ADD COLUMN "MachineGuid" TEXT NULL""");

            // Backfill MAC a partir do MachineId quando ainda vazio
            await db.Database.ExecuteSqlRawAsync(
                """
                UPDATE "People"
                SET "MacAddress" = "MachineId"
                WHERE ("MacAddress" IS NULL OR "MacAddress" = '')
                  AND length("MachineId") = 12
                """);
        }

        if (await TableExistsAsync(db, "Calls"))
        {
            if (!await HasColumnAsync(db, "Calls", "ParentCallId"))
                await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Calls" ADD COLUMN "ParentCallId" INTEGER NULL""");
            if (!await HasColumnAsync(db, "Calls", "ResponderPersonId"))
                await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Calls" ADD COLUMN "ResponderPersonId" INTEGER NULL""");
        }
    }

    private static async Task<bool> TableExistsAsync(AppDbContext db, string table)
    {
        var conn = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name LIMIT 1";
        var p = cmd.CreateParameter();
        p.ParameterName = "$name";
        p.Value = table;
        cmd.Parameters.Add(p);
        var result = await cmd.ExecuteScalarAsync();
        return result is not null && result is not DBNull;
    }

    private static async Task<bool> HasColumnAsync(AppDbContext db, string table, string column)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open)
            await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({table})";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (string.Equals(reader["name"]?.ToString(), column, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static async Task UpsertTemplatesAsync(AppDbContext db)
    {
        var defs = new[]
        {
            new MessageTemplate
            {
                Code = "comparecer",
                Title = "Comparecer agora",
                Body = "Por favor, compareça imediatamente à sala da diretoria.",
                BackgroundHex = "#1B3A5F",
                ResponsesJson = JsonSerializer.Serialize(new[]
                {
                    new { label = "Estou indo", color = "#2ECC71" },
                    new { label = "Ocupado", color = "#E67E22" }
                }, JsonOptions)
            },
            new MessageTemplate
            {
                Code = "urgente",
                Title = "Urgente",
                Body = "Há um assunto urgente para você. Responda o mais rápido possível.",
                BackgroundHex = "#5C1A1A",
                ResponsesJson = JsonSerializer.Serialize(new[]
                {
                    new { label = "Estou indo", color = "#E74C3C" }
                }, JsonOptions)
            },
            new MessageTemplate
            {
                Code = "ligacao",
                Title = "Ligação",
                Body = "Há uma ligação para você.",
                BackgroundHex = "#143D38",
                ResponsesJson = JsonSerializer.Serialize(new[]
                {
                    new { label = "Pode passar", color = "#27AE60" },
                    new { label = "Estou em ligação", color = "#3498DB" }
                }, JsonOptions)
            },
            new MessageTemplate
            {
                Code = "abrir-brazip",
                Title = "Abrir o Brazip",
                Body = "Por favor, abra o Brazip.",
                BackgroundHex = "#2C1A4D",
                ResponsesJson = JsonSerializer.Serialize(new[]
                {
                    new { label = "Ok, abrindo", color = "#2ECC71" }
                }, JsonOptions)
            },
            new MessageTemplate
            {
                Code = "entrega",
                Title = "Chegou entrega para você",
                Body = "Chegou uma entrega para você.",
                BackgroundHex = "#3D2A1A",
                ResponsesJson = JsonSerializer.Serialize(new[]
                {
                    new { label = "OK, ESTOU INDO", color = "#2ECC71" }
                }, JsonOptions)
            }
        };

        foreach (var def in defs)
        {
            var existing = await db.MessageTemplates.FirstOrDefaultAsync(t => t.Code == def.Code);
            if (existing is null)
            {
                db.MessageTemplates.Add(def);
            }
            else
            {
                existing.Title = def.Title;
                existing.Body = def.Body;
                existing.BackgroundHex = def.BackgroundHex;
                existing.ResponsesJson = def.ResponsesJson;
                existing.IsActive = true;
            }
        }

        // Desativa templates antigos sem Code conhecido
        var known = defs.Select(d => d.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var obsolete = await db.MessageTemplates.Where(t => t.Code == "" || !known.Contains(t.Code)).ToListAsync();
        foreach (var t in obsolete)
            t.IsActive = false;
    }

    public static IReadOnlyList<MessageResponseOptionDto> ParseResponses(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [new MessageResponseOptionDto("Recebido", "#2A9D8F")];

        try
        {
            using var doc = JsonDocument.Parse(json);
            var list = new List<MessageResponseOptionDto>();
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                var label = el.TryGetProperty("label", out var l) ? l.GetString()
                    : el.TryGetProperty("Label", out var L) ? L.GetString() : null;
                var color = el.TryGetProperty("color", out var c) ? c.GetString()
                    : el.TryGetProperty("Color", out var C) ? C.GetString() : "#2A9D8F";
                if (!string.IsNullOrWhiteSpace(label))
                    list.Add(new MessageResponseOptionDto(label!, color ?? "#2A9D8F"));
            }
            return list.Count > 0 ? list : [new MessageResponseOptionDto("Recebido", "#2A9D8F")];
        }
        catch
        {
            return [new MessageResponseOptionDto("Recebido", "#2A9D8F")];
        }
    }
}
