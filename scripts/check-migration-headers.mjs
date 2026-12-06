#!/usr/bin/env node
// check:migration-headers -- since the EF consolidation (#569, ADR 0012), EF Core authors
// every schema change. A NEW supabase/migrations file must therefore be either
//   - an EF migration scripted by `npm run ef:script` (first line `-- ef-scripted: <id>`), or
//   - a db/sql function migration written by `npm run build:migrations` (first line
//     `-- GENERATED FROM db/sql/functions/`), which `verify:migrations` already checks
//     against its sources. That pipeline folds into EF at #570.
// Files up to LAST_HAND_WRITTEN came before the rule and stay as they are.
//
// Runs as part of `npm run verify:migrations`, so CI's ts job enforces it.

import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

export const LAST_HAND_WRITTEN = 182;
const ALLOWED = ['-- ef-scripted: ', '-- GENERATED FROM db/sql/functions/'];

/** Names of the migrations that break the rule, given each file's name and first line. */
export function offending(files) {
  return files
    .filter(({ name }) => {
      const n = /^(\d+)_.*\.sql$/.exec(name);
      return n && parseInt(n[1], 10) > LAST_HAND_WRITTEN;
    })
    .filter(({ firstLine }) => !ALLOWED.some((h) => firstLine.startsWith(h)))
    .map(({ name }) => name);
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const dir = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', 'supabase', 'migrations');
  const files = fs.readdirSync(dir).map((name) => ({
    name,
    firstLine: fs.readFileSync(path.join(dir, name), 'utf8').split(/\r?\n/, 1)[0],
  }));
  const bad = offending(files);
  if (bad.length > 0) {
    console.error(
      `These migrations are not EF-scripted. Author the change as an EF migration and run \`npm run ef:script\` (docs/port/ef-migrations.md):\n  ${bad.join('\n  ')}`,
    );
    process.exit(1);
  }
  console.log(`migration headers OK (${files.length} files)`);
}
