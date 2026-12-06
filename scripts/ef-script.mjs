#!/usr/bin/env node
// ef:script -- write an EF Core migration out as the next numbered supabase/migrations
// file (ADR 0012, #569). Supabase stays the only migration runner: EF authors the DDL,
// this script turns it into SQL, and the Supabase GitHub integration deploys it.
//
//   npm run ef:script                  script the newest EF migration
//   npm run ef:script -- <Name|Id>     script that one
//
// The file starts with `-- ef-scripted: <MigrationId>`. CI rejects any NEW
// supabase/migrations file without that header (scripts/check-migration-headers.mjs),
// and the EfModel tests fail if the committed SQL differs from what EF scripts now.
// Re-running for a migration that already has a file rewrites that file in place,
// keeping its number. A new migration takes (highest existing number) + 1, so
// rebase and re-run if another migration claims the number first.

import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const REPO = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const PROJECT = path.join(REPO, 'api', 'src', 'RollForBrew.Api');
const MIGRATIONS = path.join(REPO, 'supabase', 'migrations');
export const HEADER = '-- ef-scripted: ';

const ef = (...args) =>
  execFileSync('dotnet', ['tool', 'run', 'dotnet-ef', ...args, '--project', PROJECT], {
    cwd: REPO,
    encoding: 'utf8',
    stdio: ['ignore', 'pipe', 'inherit'],
    maxBuffer: 64 * 1024 * 1024,
  });

const list = JSON.parse(
  ef('migrations', 'list', '--no-connect', '--json', '--prefix-output')
    .split('\n')
    .filter((l) => l.startsWith('data:'))
    .map((l) => l.slice(5).trimStart())
    .join('\n'),
);
if (list.length === 0) throw new Error('no EF migrations');

const want = process.argv[2];
const index = want ? list.findIndex((m) => m.id === want || m.name === want) : list.length - 1;
if (index < 0) throw new Error(`no EF migration called ${want}`);
const target = list[index];
const from = index === 0 ? '0' : list[index - 1].id;

const out = path.join(fs.mkdtempSync(path.join(os.tmpdir(), 'ef-script-')), 'out.sql');
ef('migrations', 'script', from, target.id, '--no-transactions', '--output', out);
const sql = fs.readFileSync(out, 'utf8').replace(/^﻿/, '').replace(/\r\n/g, '\n').trim();
fs.rmSync(path.dirname(out), { recursive: true });

const files = fs.readdirSync(MIGRATIONS).filter((f) => /^\d+_.*\.sql$/.test(f)).sort();
const existing = files.find((f) => fs.readFileSync(path.join(MIGRATIONS, f), 'utf8').startsWith(HEADER + target.id + '\n'));
const next = Math.max(...files.map((f) => parseInt(f, 10))) + 1;
const snake = target.name.replace(/([a-z0-9])([A-Z])/g, '$1_$2').toLowerCase();
const file = existing ?? `${String(next).padStart(4, '0')}_ef_${snake}.sql`;

fs.writeFileSync(
  path.join(MIGRATIONS, file),
  `${HEADER}${target.id}\n` +
    `-- Written by \`npm run ef:script\` from api/src/RollForBrew.Api/Data/Migrations/${target.id}.cs.\n` +
    `-- DO NOT EDIT: change the EF migration and re-run the script (docs/port/ef-migrations.md).\n\n` +
    `${sql}\n`,
);
console.log(`${existing ? 'rewrote' : 'wrote'} supabase/migrations/${file}`);
