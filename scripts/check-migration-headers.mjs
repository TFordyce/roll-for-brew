#!/usr/bin/env node
// check:migration-headers -- since the EF consolidation (#569, ADR 0012), EF Core authors
// every schema change. A NEW supabase/migrations file must be an EF migration scripted by
// `npm run ef:script` (first line `-- ef-scripted: <id>`). The db/sql function pipeline
// that was the one other source folded into EF at #664, so there is no exception.
// Files up to LAST_HAND_WRITTEN came before the rule and stay as they are.
//
// This is `npm run verify:migrations`, so CI's ts job enforces it.

import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

export const LAST_HAND_WRITTEN = 182;
const HEADER = '-- ef-scripted: ';

/** Names of the migrations that break the rule, given each file's name and first line. */
export function offending(files) {
  return files
    .filter(({ name }) => {
      const n = /^(\d+)_.*\.sql$/.exec(name);
      return n && parseInt(n[1], 10) > LAST_HAND_WRITTEN;
    })
    .filter(({ firstLine }) => !firstLine.startsWith(HEADER))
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
