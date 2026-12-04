#!/usr/bin/env node
// ef:scaffold -- re-scaffold EF Core's model of the public schema (ADR 0012, #569).
//
// The schema is read from a THROWAWAY postgres:17 container built from the repo
// migrations, never from the live database and never from the shared local
// Supabase stack. The container gets the same Supabase stubs the Testcontainers
// harness uses (api/tests/RollForBrew.Tests/Harness/supabase-stubs.sql), then
// every supabase/migrations file in order, then `dotnet ef dbcontext scaffold`
// writes api/src/RollForBrew.Api/Data/Schema/ and the container is removed.
//
// The scaffold is generated output: do not hand-edit Data/Schema/. Change the
// schema by adding an EF migration (see docs/port/ef-migrations.md) and the
// model there; re-running this script afterwards must give no diff, which is
// the same thing the EfModel drift test checks.
//
//   npm run ef:scaffold

import { execFileSync, spawnSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const REPO = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const STUBS = path.join(REPO, 'api', 'tests', 'RollForBrew.Tests', 'Harness', 'supabase-stubs.sql');
const MIGRATIONS = path.join(REPO, 'supabase', 'migrations');
const PROJECT = path.join(REPO, 'api', 'src', 'RollForBrew.Api');
const NAME = `rfb-ef-scaffold-${process.pid}`;
const PASSWORD = 'scaffold';

const docker = (...args) => execFileSync('docker', args, { encoding: 'utf8' }).trim();

function psql(sql, label) {
  const r = spawnSync('docker', ['exec', '-i', NAME, 'psql', '-U', 'postgres', '-d', 'postgres', '-q', '-v', 'ON_ERROR_STOP=1'], {
    input: sql,
    encoding: 'utf8',
  });
  if (r.status !== 0) throw new Error(`${label} failed:\n${r.stderr}`);
}

function waitReady() {
  for (let i = 0; i < 60; i++) {
    if (spawnSync('docker', ['exec', NAME, 'pg_isready', '-U', 'postgres', '-h', '127.0.0.1']).status === 0) return;
    Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, 500);
  }
  throw new Error('postgres did not become ready');
}

docker('run', '-d', '--rm', '--name', NAME, '-e', `POSTGRES_PASSWORD=${PASSWORD}`, '-p', '127.0.0.1::5432', 'postgres:17');
try {
  waitReady();
  const port = docker('port', NAME, '5432/tcp').split('\n')[0].split(':').pop();

  psql(fs.readFileSync(STUBS, 'utf8'), 'supabase-stubs.sql');
  const files = fs.readdirSync(MIGRATIONS).filter((f) => /^\d+_.*\.sql$/.test(f)).sort();
  for (const f of files) psql(fs.readFileSync(path.join(MIGRATIONS, f), 'utf8'), f);
  console.log(`applied stubs + ${files.length} migrations`);

  const conn = `Host=127.0.0.1;Port=${port};Database=postgres;Username=postgres;Password=${PASSWORD}`;
  const r = spawnSync(
    'dotnet',
    [
      'tool', 'run', 'dotnet-ef', 'dbcontext', 'scaffold', conn, 'Npgsql.EntityFrameworkCore.PostgreSQL',
      '--project', PROJECT,
      '--schema', 'public',
      '--context', 'RfbDbContext',
      '--context-dir', 'Data/Schema',
      '--context-namespace', 'RollForBrew.Api.Data',
      '--output-dir', 'Data/Schema',
      '--namespace', 'RollForBrew.Api.Data.Schema',
      '--no-onconfiguring',
      '--force',
    ],
    { cwd: REPO, stdio: 'inherit' },
  );
  if (r.status !== 0) throw new Error('dotnet ef dbcontext scaffold failed');
} finally {
  spawnSync('docker', ['rm', '-f', NAME], { stdio: 'ignore' });
}
