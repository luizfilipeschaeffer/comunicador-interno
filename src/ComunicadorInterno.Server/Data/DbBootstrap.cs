using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ComunicadorInterno.Server.Data;

/// <summary>
/// Boot à prova de Portainer: espera Postgres, aplica migrations Prisma e
/// importa comunicador.db do volume se a base PG ainda estiver vazia.
/// </summary>
public static class DbBootstrap
{
    private const int MaxAttempts = 45;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    public static async Task RunAsync(AppDbContext db, string dataDir, string npgsqlConnectionString, ILogger logger)
    {
        await WaitForPostgresAsync(db, logger);
        await ApplyPrismaMigrationsAsync(npgsqlConnectionString, logger);
        await TryImportSqliteAsync(db, dataDir, npgsqlConnectionString, logger);
    }

    private static async Task WaitForPostgresAsync(AppDbContext db, ILogger logger)
    {
        Exception? last = null;
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                if (await db.Database.CanConnectAsync())
                {
                    logger.LogInformation("Postgres ok (tentativa {Attempt}/{Max})", attempt, MaxAttempts);
                    return;
                }
            }
            catch (Exception ex)
            {
                last = ex;
            }

            logger.LogWarning(
                "Aguardando Postgres ({Attempt}/{Max}): {Message}",
                attempt, MaxAttempts, last?.Message ?? "sem conexão");
            await Task.Delay(RetryDelay);
        }

        throw new InvalidOperationException(
            $"Postgres indisponível após {MaxAttempts} tentativas. Verifique COMUNICADOR_DATABASE_URL e o serviço postgres.",
            last);
    }

    private static async Task ApplyPrismaMigrationsAsync(string npgsqlConnectionString, ILogger logger)
    {
        var migrationsDir = ResolveMigrationsDir();
        if (migrationsDir is null)
        {
            logger.LogWarning("Pasta prisma/migrations não encontrada — pulando migrate automático");
            return;
        }

        var dirs = Directory.GetDirectories(migrationsDir)
            .Select(d => new DirectoryInfo(d))
            .Where(d => File.Exists(Path.Combine(d.FullName, "migration.sql")))
            .OrderBy(d => d.Name, StringComparer.Ordinal)
            .ToList();

        await using var conn = new NpgsqlConnection(npgsqlConnectionString);
        await conn.OpenAsync();

        await EnsurePrismaMigrationsTableAsync(conn);

        foreach (var dir in dirs)
        {
            var name = dir.Name;
            await using (var check = conn.CreateCommand())
            {
                check.CommandText = """SELECT 1 FROM "_prisma_migrations" WHERE "migration_name" = @n LIMIT 1""";
                check.Parameters.AddWithValue("n", name);
                if (await check.ExecuteScalarAsync() is not null)
                    continue;
            }

            var sqlPath = Path.Combine(dir.FullName, "migration.sql");
            var sqlBytes = await File.ReadAllBytesAsync(sqlPath);
            var sql = Encoding.UTF8.GetString(sqlBytes);
            var checksum = Convert.ToHexString(SHA256.HashData(sqlBytes)).ToLowerInvariant();

            logger.LogInformation("Aplicando migration Prisma: {Name}", name);
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await using (var apply = conn.CreateCommand())
                {
                    apply.Transaction = tx;
                    apply.CommandText = sql;
                    await apply.ExecuteNonQueryAsync();
                }

                await using (var insert = conn.CreateCommand())
                {
                    insert.Transaction = tx;
                    insert.CommandText =
                        """
                        INSERT INTO "_prisma_migrations"
                            ("id", "checksum", "finished_at", "migration_name", "logs", "rolled_back_at", "started_at", "applied_steps_count")
                        VALUES
                            (@id, @checksum, now(), @name, NULL, NULL, now(), 1)
                        """;
                    insert.Parameters.AddWithValue("id", Guid.NewGuid().ToString());
                    insert.Parameters.AddWithValue("checksum", checksum);
                    insert.Parameters.AddWithValue("name", name);
                    await insert.ExecuteNonQueryAsync();
                }

                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }
    }

    private static async Task EnsurePrismaMigrationsTableAsync(NpgsqlConnection conn)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            CREATE TABLE IF NOT EXISTS "_prisma_migrations" (
                "id" VARCHAR(36) PRIMARY KEY,
                "checksum" VARCHAR(64) NOT NULL,
                "finished_at" TIMESTAMPTZ,
                "migration_name" VARCHAR(255) NOT NULL,
                "logs" TEXT,
                "rolled_back_at" TIMESTAMPTZ,
                "started_at" TIMESTAMPTZ NOT NULL DEFAULT now(),
                "applied_steps_count" INTEGER NOT NULL DEFAULT 0
            )
            """;
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task TryImportSqliteAsync(
        AppDbContext db, string dataDir, string npgsqlConnectionString, ILogger logger)
    {
        var marker = Path.Combine(dataDir, ".sqlite-imported");
        if (File.Exists(marker))
        {
            logger.LogInformation("Import SQLite já feito ({Marker})", marker);
            return;
        }

        var sqlitePath = Path.Combine(dataDir, "comunicador.db");
        if (!File.Exists(sqlitePath))
        {
            logger.LogInformation("Sem {Path} — base nova (só seed)", sqlitePath);
            return;
        }

        if (await db.People.AnyAsync() || await db.Sectors.AnyAsync())
        {
            logger.LogInformation("Postgres já tem dados — não importa SQLite automaticamente");
            await File.WriteAllTextAsync(marker, DateTimeOffset.UtcNow.ToString("O"));
            return;
        }

        logger.LogInformation("Importando SQLite → Postgres: {Path}", sqlitePath);
        await SqliteToPostgresImporter.ImportAsync(sqlitePath, npgsqlConnectionString, logger);
        await File.WriteAllTextAsync(marker, DateTimeOffset.UtcNow.ToString("O"));
        logger.LogInformation("Import SQLite concluído (arquivo .db preservado como backup)");
    }

    private static string? ResolveMigrationsDir()
    {
        var env = Environment.GetEnvironmentVariable("COMUNICADOR_MIGRATIONS_DIR");
        if (!string.IsNullOrWhiteSpace(env) && Directory.Exists(env))
            return env;

        // publish: /app/prisma/migrations ; dev: repo/prisma/migrations
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "prisma", "migrations"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "prisma", "migrations")),
            Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "prisma", "migrations")),
        };
        return candidates.FirstOrDefault(Directory.Exists);
    }

}

internal static class SqliteToPostgresImporter
{
    public static async Task ImportAsync(string sqlitePath, string npgsqlConnectionString, ILogger logger)
    {
        await using var sqlite = new SqliteConnection($"Data Source={sqlitePath};Mode=ReadOnly");
        await sqlite.OpenAsync();
        await using var pg = new NpgsqlConnection(npgsqlConnectionString);
        await pg.OpenAsync();
        await using var tx = await pg.BeginTransactionAsync();

        try
        {
            var sectors = await ReadAllAsync(sqlite, "Sectors");
            var people = await ReadAllAsync(sqlite, "People");
            var templates = await ReadAllAsync(sqlite, "MessageTemplates");
            var releases = await ReadAllAsync(sqlite, "AppReleases");
            var calls = await ReadAllAsync(sqlite, "Calls");

            await InsertSectorsAsync(pg, tx, sectors);
            await InsertPeopleAsync(pg, tx, people);
            await InsertTemplatesAsync(pg, tx, templates);
            await InsertReleasesAsync(pg, tx, releases);
            await InsertCallsAsync(pg, tx, calls);

            foreach (var table in new[] { "Sectors", "People", "MessageTemplates", "AppReleases", "Calls" })
                await ResetSequenceAsync(pg, tx, table);

            await tx.CommitAsync();
            logger.LogInformation(
                "Import: Sectors={S} People={P} Templates={T} Releases={R} Calls={C}",
                sectors.Count, people.Count, templates.Count, releases.Count, calls.Count);
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    private static async Task<List<Dictionary<string, object?>>> ReadAllAsync(SqliteConnection sqlite, string table)
    {
        await using var exists = sqlite.CreateCommand();
        exists.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$n LIMIT 1";
        exists.Parameters.AddWithValue("$n", table);
        if (await exists.ExecuteScalarAsync() is null)
            return [];

        await using var cmd = sqlite.CreateCommand();
        cmd.CommandText = $"SELECT * FROM \"{table}\"";
        await using var reader = await cmd.ExecuteReaderAsync();
        var rows = new List<Dictionary<string, object?>>();
        while (await reader.ReadAsync())
        {
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var i = 0; i < reader.FieldCount; i++)
                row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            rows.Add(row);
        }
        return rows;
    }

    private static async Task InsertSectorsAsync(NpgsqlConnection pg, NpgsqlTransaction tx, List<Dictionary<string, object?>> rows)
    {
        foreach (var r in rows)
        {
            await using var cmd = pg.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                INSERT INTO "Sectors" ("Id", "Name", "NormalizedName", "IsAdmin", "Order")
                VALUES (@Id, @Name, @NormalizedName, @IsAdmin, @Order)
                """;
            cmd.Parameters.AddWithValue("Id", AsInt(r, "Id"));
            cmd.Parameters.AddWithValue("Name", AsString(r, "Name"));
            cmd.Parameters.AddWithValue("NormalizedName", AsString(r, "NormalizedName"));
            cmd.Parameters.AddWithValue("IsAdmin", AsBool(r, "IsAdmin"));
            cmd.Parameters.AddWithValue("Order", AsInt(r, "Order"));
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static async Task InsertPeopleAsync(NpgsqlConnection pg, NpgsqlTransaction tx, List<Dictionary<string, object?>> rows)
    {
        foreach (var r in rows)
        {
            await using var cmd = pg.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                INSERT INTO "People" (
                    "Id", "FullName", "Nickname", "Extension", "MachineId", "MacAddress", "MachineGuid",
                    "LastIpAddress", "HostName", "LastSeenAt", "SectorId", "IsManager", "ClientUninstalled",
                    "IsActive", "CreatedAt", "UpdatedAt")
                VALUES (
                    @Id, @FullName, @Nickname, @Extension, @MachineId, @MacAddress, @MachineGuid,
                    @LastIpAddress, @HostName, @LastSeenAt, @SectorId, @IsManager, @ClientUninstalled,
                    @IsActive, @CreatedAt, @UpdatedAt)
                """;
            cmd.Parameters.AddWithValue("Id", AsInt(r, "Id"));
            cmd.Parameters.AddWithValue("FullName", AsString(r, "FullName"));
            cmd.Parameters.AddWithValue("Nickname", AsDbNull(AsStringOrNull(r, "Nickname")));
            cmd.Parameters.AddWithValue("Extension", AsDbNull(AsStringOrNull(r, "Extension")));
            cmd.Parameters.AddWithValue("MachineId", AsString(r, "MachineId"));
            cmd.Parameters.AddWithValue("MacAddress", AsString(r, "MacAddress") is { Length: > 0 } mac ? mac : "");
            cmd.Parameters.AddWithValue("MachineGuid", AsDbNull(AsStringOrNull(r, "MachineGuid")));
            cmd.Parameters.AddWithValue("LastIpAddress", AsDbNull(AsStringOrNull(r, "LastIpAddress")));
            cmd.Parameters.AddWithValue("HostName", AsDbNull(AsStringOrNull(r, "HostName")));
            cmd.Parameters.AddWithValue("LastSeenAt", AsDbNull(AsDateTime(r, "LastSeenAt")));
            cmd.Parameters.AddWithValue("SectorId", AsInt(r, "SectorId"));
            cmd.Parameters.AddWithValue("IsManager", AsBool(r, "IsManager"));
            cmd.Parameters.AddWithValue("ClientUninstalled", AsBool(r, "ClientUninstalled"));
            cmd.Parameters.AddWithValue("IsActive", r.ContainsKey("IsActive") ? AsBool(r, "IsActive") : true);
            cmd.Parameters.AddWithValue("CreatedAt", AsDateTime(r, "CreatedAt") ?? DateTimeOffset.UtcNow);
            cmd.Parameters.AddWithValue("UpdatedAt", AsDateTime(r, "UpdatedAt") ?? DateTimeOffset.UtcNow);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static async Task InsertTemplatesAsync(NpgsqlConnection pg, NpgsqlTransaction tx, List<Dictionary<string, object?>> rows)
    {
        foreach (var r in rows)
        {
            await using var cmd = pg.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                INSERT INTO "MessageTemplates" ("Id", "Code", "Title", "Body", "BackgroundHex", "ResponsesJson", "IsActive")
                VALUES (@Id, @Code, @Title, @Body, @BackgroundHex, @ResponsesJson, @IsActive)
                """;
            cmd.Parameters.AddWithValue("Id", AsInt(r, "Id"));
            cmd.Parameters.AddWithValue("Code", AsString(r, "Code"));
            cmd.Parameters.AddWithValue("Title", AsString(r, "Title"));
            cmd.Parameters.AddWithValue("Body", AsString(r, "Body"));
            cmd.Parameters.AddWithValue("BackgroundHex", string.IsNullOrEmpty(AsString(r, "BackgroundHex")) ? "#1A2332" : AsString(r, "BackgroundHex"));
            cmd.Parameters.AddWithValue("ResponsesJson", string.IsNullOrEmpty(AsString(r, "ResponsesJson")) ? "[]" : AsString(r, "ResponsesJson"));
            cmd.Parameters.AddWithValue("IsActive", r.ContainsKey("IsActive") ? AsBool(r, "IsActive") : true);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static async Task InsertReleasesAsync(NpgsqlConnection pg, NpgsqlTransaction tx, List<Dictionary<string, object?>> rows)
    {
        foreach (var r in rows)
        {
            await using var cmd = pg.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                INSERT INTO "AppReleases" ("Id", "App", "Version", "PackagePath", "PackageSha256", "UpdatedAt")
                VALUES (@Id, @App, @Version, @PackagePath, @PackageSha256, @UpdatedAt)
                """;
            cmd.Parameters.AddWithValue("Id", AsInt(r, "Id"));
            cmd.Parameters.AddWithValue("App", AsString(r, "App"));
            cmd.Parameters.AddWithValue("Version", AsString(r, "Version"));
            cmd.Parameters.AddWithValue("PackagePath", AsString(r, "PackagePath"));
            cmd.Parameters.AddWithValue("PackageSha256", AsString(r, "PackageSha256"));
            cmd.Parameters.AddWithValue("UpdatedAt", AsDateTime(r, "UpdatedAt") ?? DateTimeOffset.UtcNow);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static async Task InsertCallsAsync(NpgsqlConnection pg, NpgsqlTransaction tx, List<Dictionary<string, object?>> rows)
    {
        foreach (var r in rows)
        {
            await using var cmd = pg.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                INSERT INTO "Calls" (
                    "Id", "FromPersonId", "ToPersonId", "MessageTitle", "MessageBody", "BackgroundHex", "ResponsesJson",
                    "ResponseText", "ParentCallId", "ResponderPersonId", "SentAt", "DeliveredAt", "SeenAt")
                VALUES (
                    @Id, @FromPersonId, @ToPersonId, @MessageTitle, @MessageBody, @BackgroundHex, @ResponsesJson,
                    @ResponseText, @ParentCallId, @ResponderPersonId, @SentAt, @DeliveredAt, @SeenAt)
                """;
            cmd.Parameters.AddWithValue("Id", AsInt(r, "Id"));
            cmd.Parameters.AddWithValue("FromPersonId", AsInt(r, "FromPersonId"));
            cmd.Parameters.AddWithValue("ToPersonId", AsInt(r, "ToPersonId"));
            cmd.Parameters.AddWithValue("MessageTitle", AsString(r, "MessageTitle"));
            cmd.Parameters.AddWithValue("MessageBody", AsString(r, "MessageBody"));
            cmd.Parameters.AddWithValue("BackgroundHex", string.IsNullOrEmpty(AsString(r, "BackgroundHex")) ? "#1A2332" : AsString(r, "BackgroundHex"));
            cmd.Parameters.AddWithValue("ResponsesJson", string.IsNullOrEmpty(AsString(r, "ResponsesJson")) ? "[]" : AsString(r, "ResponsesJson"));
            cmd.Parameters.AddWithValue("ResponseText", AsDbNull(AsStringOrNull(r, "ResponseText")));
            cmd.Parameters.AddWithValue("ParentCallId", AsDbNull(AsIntOrNull(r, "ParentCallId")));
            cmd.Parameters.AddWithValue("ResponderPersonId", AsDbNull(AsIntOrNull(r, "ResponderPersonId")));
            cmd.Parameters.AddWithValue("SentAt", AsDateTime(r, "SentAt") ?? DateTimeOffset.UtcNow);
            cmd.Parameters.AddWithValue("DeliveredAt", AsDbNull(AsDateTime(r, "DeliveredAt")));
            cmd.Parameters.AddWithValue("SeenAt", AsDbNull(AsDateTime(r, "SeenAt")));
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static async Task ResetSequenceAsync(NpgsqlConnection pg, NpgsqlTransaction tx, string table)
    {
        await using var cmd = pg.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            $"""
            SELECT setval(
                pg_get_serial_sequence('public."{table}"', 'Id'),
                COALESCE((SELECT MAX("Id") FROM "{table}"), 1),
                true)
            """;
        await cmd.ExecuteNonQueryAsync();
    }

    private static object AsDbNull(object? v) => v ?? DBNull.Value;

    private static int AsInt(Dictionary<string, object?> r, string key) =>
        Convert.ToInt32(r.GetValueOrDefault(key) ?? 0, CultureInfo.InvariantCulture);

    private static int? AsIntOrNull(Dictionary<string, object?> r, string key)
    {
        var v = r.GetValueOrDefault(key);
        if (v is null or DBNull) return null;
        return Convert.ToInt32(v, CultureInfo.InvariantCulture);
    }

    private static string AsString(Dictionary<string, object?> r, string key) =>
        Convert.ToString(r.GetValueOrDefault(key) ?? "", CultureInfo.InvariantCulture) ?? "";

    private static string? AsStringOrNull(Dictionary<string, object?> r, string key)
    {
        var v = r.GetValueOrDefault(key);
        if (v is null or DBNull) return null;
        var s = Convert.ToString(v, CultureInfo.InvariantCulture);
        return string.IsNullOrEmpty(s) ? null : s;
    }

    private static bool AsBool(Dictionary<string, object?> r, string key)
    {
        var v = r.GetValueOrDefault(key);
        if (v is null or DBNull) return false;
        if (v is bool b) return b;
        if (v is long or int or short or byte)
            return Convert.ToInt64(v, CultureInfo.InvariantCulture) != 0;
        var s = Convert.ToString(v, CultureInfo.InvariantCulture);
        return s is "1" or "true" or "True";
    }

    private static DateTimeOffset? AsDateTime(Dictionary<string, object?> r, string key)
    {
        var v = r.GetValueOrDefault(key);
        if (v is null or DBNull) return null;
        if (v is DateTimeOffset dto) return dto;
        if (v is DateTime dt) return new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc));
        var s = Convert.ToString(v, CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
            return parsed;
        throw new FormatException($"Data inválida em {key}: {s}");
    }
}
