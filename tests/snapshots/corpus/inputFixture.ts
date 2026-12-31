// Golden INPUT fixtures (issue #537, spec #533).
//
// For each corpus scenario the runner emitted the state the scenario resolved from, serialised as the
// C# `RoundSnapshot` wire shape (api/src/RollForBrew.Domain/Snapshot) plus the SQL-computed oracle for the
// liveness port. They live in tests/snapshots/inputs/<scenario>.input.json, next to (never inside) the
// goldens, and are consumed by api/tests/RollForBrew.Tests/GoldenLivenessTests.cs.

// The fixtures are frozen. The capture went at #672 with the SQL oracle it called (`_rr_active_effects_as_of`,
// migration 0188); its runner, trace-snapshot.test.ts, had already gone at #549. The committed
// `expected.live_effect_ids` are what SQL returned, and `normaliseInput` stays, pinned by inputFixture.test.ts.

// Determinism: ids are random per run, so `normaliseInput` rewrites the capture into a stable form:
//   * player ids        -> `p-<label>` (roster)
//   * timestamps        -> fixed epoch + one second per distinct instant, ORDER-PRESERVING (ties stay ties)
//   * every uuid        -> `00000000-0000-4000-8000-<n>` numbered in first-seen order over tables sorted by a
//                          uuid-free natural key (so regeneration gives byte-identical files)
//   * rooms.date, rooms/room_players.created_at -> dropped (today / history of a long-lived room); spell_casts.seq -> rank 1..n; the catalog is trimmed to the cards the fixture references.

import type { Roster } from "./framework";

// eslint-disable-next-line @typescript-eslint/no-explicit-any -- captured database rows, read as untyped JSON
type Row = Record<string, any>;

export type InputFixture = {
  scenario: string;
  roster: Record<string, string>;
  as_of_round_id: string;
  snapshot: Row;
  /** Oracle: ids SQL `_rr_active_effects_as_of(room, round)` returned for the seeded round. */
  expected: { live_effect_ids: string[] };
};

const UUID = /[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/g;
const TS = /\d{4}-\d\d-\d\d[T ]\d\d:\d\d:\d\d(?:\.\d+)?(?:Z|[+-]\d\d(?::?\d\d)?)/g;

function instant(ts: string): [number, number] {
  const m = /^(\d{4}-\d\d-\d\d)[T ](\d\d:\d\d:\d\d)(?:\.(\d+))?(Z|[+-]\d\d(?::?\d\d)?)$/.exec(ts)!;
  const zone = m[4] === "Z" ? "Z" : m[4]!.length === 3 ? `${m[4]}:00` : m[4]!.includes(":") ? m[4]! : `${m[4]!.slice(0, 3)}:${m[4]!.slice(3)}`;
  const ms = Date.parse(`${m[1]}T${m[2]}${zone}`);
  return [ms / 1000, Number((m[3] ?? "").padEnd(6, "0").slice(0, 6) || 0)];
}

const cmp = (a: Row[string], b: Row[string]) => (a < b ? -1 : a > b ? 1 : 0);

/** Pure and deterministic: capture -> stable, byte-reproducible fixture. */
export function normaliseInput(name: string, roundId: string, raw: Row, live: string[], roster: Roster): InputFixture {
  const asOfRoundId = roundId;
  let text = JSON.stringify({ snapshot: raw, live, roundId: asOfRoundId });

  // players
  const ids = Object.keys(roster).sort((a, b) => b.length - a.length);
  for (const id of ids) text = text.split(id).join(`p-${roster[id]}`);

  // timestamps: order-preserving, one second per distinct instant
  const stamps = [...new Set(text.match(TS) ?? [])].map((s) => ({ s, k: instant(s) })).sort((a, b) => cmp(a.k[0], b.k[0]) || cmp(a.k[1], b.k[1]));
  const mapped = new Map<string, string>();
  let n = -1;
  let prev = "";
  for (const { s, k } of stamps) {
    const key = `${k[0]}.${k[1]}`;
    if (key !== prev) n++;
    prev = key;
    mapped.set(s, new Date(Date.UTC(2026, 0, 1) + n * 1000).toISOString().replace(".000Z", ".000000+00:00"));
  }
  text = text.replace(TS, (s) => mapped.get(s)!);

  const doc = JSON.parse(text) as { snapshot: Row; live: string[]; roundId: string };
  const s = doc.snapshot;
  for (const r of s.rooms as Row[]) { delete r.date; delete r.created_at; }
  for (const r of s.room_players as Row[]) delete r.created_at;

  // uuid-free natural sort of every table
  const cardName = new Map<string, string>((s.spell_cards as Row[]).map((c) => [c.id, c.name]));
  const blank = (r: Row) => JSON.stringify(r).replace(UUID, "");
  const sorts: Record<string, (a: Row, b: Row) => number> = {
    rounds: (a, b) => cmp(a.started_at, b.started_at) || cmp(blank(a), blank(b)),
    spell_casts: (a, b) => cmp(a.seq, b.seq),
    active_effects: (a, b) => cmp(a.created_at, b.created_at) || cmp(blank(a), blank(b)),
    deck_instances: (a, b) => cmp(a.held_by_player ?? "", b.held_by_player ?? "") || cmp(cardName.get(a.card_id), cardName.get(b.card_id)) || cmp(blank(a), blank(b)),
    spell_cards: (a, b) => cmp(a.name, b.name),
    spell_card_effects: (a, b) => cmp(cardName.get(a.card_id), cardName.get(b.card_id)) || cmp(a.ordinal, b.ordinal),
    modifier_adjustments: (a, b) => cmp(a.created_at, b.created_at) || cmp(blank(a), blank(b)),
    round_participants: (a, b) => cmp(blank(a), blank(b)),
    round_layer_participants: (a, b) => cmp(blank(a), blank(b)),
    rolls: (a, b) => cmp(blank(a), blank(b)),
    room_players: (a, b) => cmp(a.player_id, b.player_id),
    rooms: (a, b) => cmp(a.is_test, b.is_test) || cmp(blank(a), blank(b)),
  };
  // rooms and participants key off rounds: order them by their round's position so the order is uuid-free
  const roundPos = new Map<string, number>();
  (s.rounds as Row[]).sort(sorts.rounds!).forEach((r, i) => roundPos.set(r.id, i));
  const roomPos = new Map<string, number>();
  (s.rounds as Row[]).forEach((r) => { if (!roomPos.has(r.room_id)) roomPos.set(r.room_id, roomPos.size); });
  const posOf = (r: Row) => roundPos.get(r.round_id) ?? -1;
  sorts.round_participants = (a, b) => posOf(a) - posOf(b) || cmp(a.player_id, b.player_id);
  sorts.round_layer_participants = (a, b) => posOf(a) - posOf(b) || cmp(a.layer, b.layer) || cmp(a.player_id, b.player_id);
  sorts.rolls = (a, b) => posOf(a) - posOf(b) || cmp(a.layer, b.layer) || cmp(a.player_id, b.player_id);
  sorts.rooms = (a, b) => (roomPos.get(a.id) ?? 99) - (roomPos.get(b.id) ?? 99);
  for (const [table, fn] of Object.entries(sorts)) if (Array.isArray(s[table])) s[table].sort(fn);
  // seq is a database-global identity: keep the order, rebase to 1..n
  (s.spell_casts as Row[]).forEach((c, i) => { c.seq = i + 1; });

  // uuids: first-seen over tables in a fixed order, then the remaining scalars
  const order = ["rooms", "rounds", "spell_casts", "active_effects", "spell_cards", "spell_card_effects", "deck_instances", "round_participants", "round_layer_participants", "rolls", "room_players", "modifier_adjustments"];
  const map = new Map<string, string>();
  const see = (t: string) => { for (const u of t.match(UUID) ?? []) if (!map.has(u)) map.set(u, `00000000-0000-4000-8000-${String(map.size + 1).padStart(12, "0")}`); };
  see(JSON.stringify({ room_id: s.room_id }));
  for (const t of order) for (const row of s[t] as Row[]) see(JSON.stringify(row));
  see(JSON.stringify(doc.live));
  const swap = (t: string) => t.replace(UUID, (u) => map.get(u) ?? u);

  const fixture: InputFixture = {
    scenario: name,
    roster: Object.fromEntries(Object.values(roster).map((label) => [`p-${label}`, label]).sort(([a], [b]) => cmp(a, b))),
    as_of_round_id: swap(doc.roundId),
    snapshot: JSON.parse(swap(JSON.stringify(s))),
    expected: { live_effect_ids: doc.live.map(swap).sort() },
  };
  return fixture;
}
