#!/usr/bin/env node
/**
 * One-shot: copia dados de data/comunicador.db → Postgres (IDs/FKs preservados).
 *
 * Uso:
 *   node tools/migrate-sqlite-to-pg.mjs
 *   node tools/migrate-sqlite-to-pg.mjs --sqlite path/to/comunicador.db
 *   node tools/migrate-sqlite-to-pg.mjs --force   # apaga tabelas PG e reimporta
 *
 * Requer DATABASE_URL (postgresql://...) e schema já aplicado (npm run db:deploy).
 */
import Database from "better-sqlite3";
import fs from "node:fs";
import path from "node:path";
import pg from "pg";
import { fileURLToPath } from "node:url";

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const root = path.resolve(__dirname, "..");

const args = process.argv.slice(2);
const force = args.includes("--force");
const sqliteIdx = args.indexOf("--sqlite");
const sqlitePath =
  sqliteIdx >= 0 && args[sqliteIdx + 1]
    ? path.resolve(args[sqliteIdx + 1])
    : path.join(root, "data", "comunicador.db");

const databaseUrl = process.env.DATABASE_URL;
if (!databaseUrl) {
  console.error("DATABASE_URL não definida (ex.: postgresql://comunicador:comunicador@127.0.0.1:5432/comunicador)");
  process.exit(1);
}

if (!fs.existsSync(sqlitePath)) {
  console.error(`SQLite não encontrado: ${sqlitePath}`);
  process.exit(1);
}

const TABLES = ["Sectors", "People", "MessageTemplates", "AppReleases", "Calls"];

function asBool(v) {
  if (typeof v === "boolean") return v;
  if (typeof v === "number") return v !== 0;
  if (typeof v === "string") return v === "1" || v.toLowerCase() === "true";
  return Boolean(v);
}

function asDate(v) {
  if (v == null || v === "") return null;
  if (v instanceof Date) return v;
  const d = new Date(v);
  if (Number.isNaN(d.getTime())) throw new Error(`Data inválida: ${v}`);
  return d;
}

function quoteIdent(name) {
  return `"${name.replace(/"/g, '""')}"`;
}

async function tableCount(client, table) {
  const r = await client.query(`SELECT COUNT(*)::int AS c FROM ${quoteIdent(table)}`);
  return r.rows[0].c;
}

async function resetSequence(client, table) {
  await client.query(
    `SELECT setval(pg_get_serial_sequence('${table}', 'Id'), COALESCE((SELECT MAX("Id") FROM ${quoteIdent(table)}), 1), true)`
  );
}

async function insertRows(client, table, rows) {
  if (rows.length === 0) {
    console.log(`  ${table}: 0 linhas`);
    return;
  }
  const cols = Object.keys(rows[0]);
  const colList = cols.map(quoteIdent).join(", ");
  let n = 0;
  for (const row of rows) {
    const values = cols.map((c) => row[c]);
    const placeholders = values.map((_, i) => `$${i + 1}`).join(", ");
    await client.query(
      `INSERT INTO ${quoteIdent(table)} (${colList}) VALUES (${placeholders})`,
      values
    );
    n++;
  }
  console.log(`  ${table}: ${n} linhas`);
}

function mapSector(r) {
  return {
    Id: r.Id,
    Name: r.Name,
    NormalizedName: r.NormalizedName,
    IsAdmin: asBool(r.IsAdmin),
    Order: r.Order,
  };
}

function mapPerson(r) {
  return {
    Id: r.Id,
    FullName: r.FullName,
    Nickname: r.Nickname ?? null,
    Extension: r.Extension ?? null,
    MachineId: r.MachineId,
    MacAddress: r.MacAddress ?? "",
    MachineGuid: r.MachineGuid ?? null,
    LastIpAddress: r.LastIpAddress ?? null,
    HostName: r.HostName ?? null,
    LastSeenAt: asDate(r.LastSeenAt),
    SectorId: r.SectorId,
    IsManager: asBool(r.IsManager ?? 0),
    ClientUninstalled: asBool(r.ClientUninstalled ?? 0),
    IsActive: asBool(r.IsActive ?? 1),
    CreatedAt: asDate(r.CreatedAt) ?? new Date(),
    UpdatedAt: asDate(r.UpdatedAt) ?? new Date(),
  };
}

function mapTemplate(r) {
  return {
    Id: r.Id,
    Code: r.Code ?? "",
    Title: r.Title,
    Body: r.Body,
    BackgroundHex: r.BackgroundHex ?? "#1A2332",
    ResponsesJson: r.ResponsesJson ?? "[]",
    IsActive: asBool(r.IsActive ?? 1),
  };
}

function mapRelease(r) {
  return {
    Id: r.Id,
    App: r.App,
    Version: r.Version,
    PackagePath: r.PackagePath,
    PackageSha256: r.PackageSha256 ?? "",
    UpdatedAt: asDate(r.UpdatedAt) ?? new Date(),
  };
}

function mapCall(r) {
  return {
    Id: r.Id,
    FromPersonId: r.FromPersonId,
    ToPersonId: r.ToPersonId,
    MessageTitle: r.MessageTitle,
    MessageBody: r.MessageBody,
    BackgroundHex: r.BackgroundHex ?? "#1A2332",
    ResponsesJson: r.ResponsesJson ?? "[]",
    ResponseText: r.ResponseText ?? null,
    ParentCallId: r.ParentCallId ?? null,
    ResponderPersonId: r.ResponderPersonId ?? null,
    SentAt: asDate(r.SentAt) ?? new Date(),
    DeliveredAt: asDate(r.DeliveredAt),
    SeenAt: asDate(r.SeenAt),
  };
}

function readTable(sqlite, name) {
  const exists = sqlite
    .prepare("SELECT 1 FROM sqlite_master WHERE type='table' AND name=? LIMIT 1")
    .get(name);
  if (!exists) return [];
  return sqlite.prepare(`SELECT * FROM "${name}"`).all();
}

async function main() {
  console.log(`SQLite: ${sqlitePath}`);
  console.log(`Postgres: ${databaseUrl.replace(/:[^:@/]+@/, ":***@")}`);

  const sqlite = new Database(sqlitePath, { readonly: true, fileMustExist: true });
  const client = new pg.Client({ connectionString: databaseUrl });
  await client.connect();

  try {
    const totals = {};
    for (const t of TABLES) totals[t] = await tableCount(client, t);
    const anyRows = Object.values(totals).some((c) => c > 0);

    if (anyRows && !force) {
      console.error(
        "Postgres já tem dados. Pare o Server e rode com --force para limpar e reimportar, ou use um DB vazio."
      );
      console.error(totals);
      process.exit(1);
    }

    await client.query("BEGIN");

    if (force && anyRows) {
      console.log("Limpando tabelas (--force)...");
      await client.query(
        `TRUNCATE TABLE ${TABLES.map(quoteIdent).reverse().join(", ")} RESTART IDENTITY CASCADE`
      );
    }

    const sectors = readTable(sqlite, "Sectors").map(mapSector);
    const people = readTable(sqlite, "People").map(mapPerson);
    const templates = readTable(sqlite, "MessageTemplates").map(mapTemplate);
    const releases = readTable(sqlite, "AppReleases").map(mapRelease);
    const calls = readTable(sqlite, "Calls").map(mapCall);

    console.log("Importando...");
    await insertRows(client, "Sectors", sectors);
    await insertRows(client, "People", people);
    await insertRows(client, "MessageTemplates", templates);
    await insertRows(client, "AppReleases", releases);
    await insertRows(client, "Calls", calls);

    for (const t of TABLES) await resetSequence(client, t);

    await client.query("COMMIT");
    console.log("OK — dados migrados. O arquivo SQLite não foi apagado (backup manual).");
  } catch (err) {
    await client.query("ROLLBACK").catch(() => {});
    console.error("Falha na migração:", err.message ?? err);
    process.exit(1);
  } finally {
    sqlite.close();
    await client.end();
  }
}

main();
