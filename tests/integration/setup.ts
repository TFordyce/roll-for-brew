import { createClient, type SupabaseClient } from "@supabase/supabase-js";

export const TEST_URL = process.env.SUPABASE_TEST_URL;
export const TEST_ANON_KEY = process.env.SUPABASE_TEST_ANON_KEY;
export const TEST_SERVICE_ROLE_KEY = process.env.SUPABASE_TEST_SERVICE_ROLE_KEY;

export const hasTestEnv = Boolean(TEST_URL && TEST_SERVICE_ROLE_KEY);
export const hasAnonTestEnv = Boolean(hasTestEnv && TEST_ANON_KEY);

/**
 * Service-role client against the dedicated test Supabase project. Bypasses
 * RLS, so it can seed the server-side-only whitelist table and drive the
 * Admin API the way the real GoTrue auth flow does.
 */
export function createTestAdminClient(): SupabaseClient {
  if (!hasTestEnv) {
    throw new Error(
      "SUPABASE_TEST_URL / SUPABASE_TEST_SERVICE_ROLE_KEY are not set — " +
        "integration tests should have been skipped via hasTestEnv.",
    );
  }

  return createClient(TEST_URL!, TEST_SERVICE_ROLE_KEY!, {
    auth: { autoRefreshToken: false, persistSession: false },
  });
}

/**
 * Anon-key client against the dedicated test Supabase project. Used only to
 * sign in as a real user (not via the Admin API), which is the only way to
 * drive GoTrue's actual token-issuance path — and therefore the Custom
 * Access Token hook — the same way a real login does.
 */
export function createTestAnonClient(): SupabaseClient {
  if (!hasAnonTestEnv) {
    throw new Error(
      "SUPABASE_TEST_ANON_KEY is not set — integration tests should have " +
        "been skipped via hasAnonTestEnv.",
    );
  }

  return createClient(TEST_URL!, TEST_ANON_KEY!, {
    auth: { autoRefreshToken: false, persistSession: false },
  });
}

export function uniqueTestEmail(label: string) {
  return `roll-for-brew-test-${label}-${Date.now()}-${Math.random()
    .toString(36)
    .slice(2)}@example.com`;
}

export async function deleteTestUser(admin: SupabaseClient, userId: string) {
  await admin.auth.admin.deleteUser(userId);
}

export async function removeFromWhitelist(admin: SupabaseClient, email: string) {
  await admin.from("whitelist").delete().eq("email", email.toLowerCase());
}

/**
 * Signs up a whitelisted test user, signs them in via the anon client (the
 * only way to drive GoTrue's real token-issuance path, same as
 * createTestAnonClient's docs above), and enters today's room — the common
 * setup every RPC-level integration test in this suite starts from.
 *
 * The sign-in is passwordless: the user is created with no password and the
 * session is minted from an admin-generated magiclink. Password create +
 * password verify were each a bcrypt op at GoTrue's default cost (~350 ms of
 * the ~590 ms per user) and dominated the suite's wall-clock (issue #332).
 * verifyOtp still runs GoTrue's real token-issuance path, so the
 * custom_access_token hook — and therefore the per-login whitelist
 * revocation check — is exercised exactly as a password sign-in would be.
 * (whitelist-gate.test.ts keeps a dedicated password sign-in for the
 * revocation assertion.)
 */
export async function signUpSignInAndEnterRoom(
  admin: SupabaseClient,
  cleanup: ReturnType<typeof createTestCleanup>,
  label: string,
) {
  const email = uniqueTestEmail(label);
  const googleSub = `google-sub-${label}-${Date.now()}-${Math.random().toString(36).slice(2)}`;
  cleanup.trackWhitelistedEmail(email);
  cleanup.trackPlayerId(googleSub);

  await admin.from("whitelist").insert({ email: email.toLowerCase() });
  const { data, error } = await admin.auth.admin.createUser({
    email,
    email_confirm: true,
    user_metadata: { sub: googleSub, name: `Player ${label}` },
  });
  if (error) throw error;
  cleanup.trackUser(data.user!.id);

  const client = createTestAnonClient();
  const { data: link, error: linkError } = await admin.auth.admin.generateLink({
    type: "magiclink",
    email,
  });
  if (linkError) throw linkError;
  const { error: signInError } = await client.auth.verifyOtp({
    type: "magiclink",
    token_hash: link.properties.hashed_token,
  });
  if (signInError) throw signInError;

  const roomId = await seatInTodaysRoom(admin, googleSub);

  return { client, googleSub, roomId };
}

/**
 * Seats a player in today's (Europe/London) real room, creating the room if
 * needed: what room entry does, written as the service role. The SQL
 * `enter_todays_room` this replaced was dropped with #568; room entry is the
 * API's `POST /rooms/today/entry` now.
 */
async function seatInTodaysRoom(admin: SupabaseClient, playerId: string): Promise<string> {
  const today = new Intl.DateTimeFormat("en-CA", { timeZone: "Europe/London" }).format(new Date());
  const find = () => admin.from("rooms").select("id").eq("date", today).eq("is_test", false).maybeSingle();

  let { data: room, error } = await find();
  if (error) throw error;
  if (!room) {
    // A concurrent caller may win the insert (rooms_date_key); re-read either way.
    await admin.from("rooms").insert({ date: today });
    ({ data: room, error } = await find());
    if (error) throw error;
    if (!room) throw new Error(`seatInTodaysRoom: no room for ${today}`);
  }

  const { error: seatError } = await admin
    .from("room_players")
    .upsert({ room_id: room.id, player_id: playerId }, { onConflict: "room_id,player_id", ignoreDuplicates: true });
  if (seatError) throw seatError;
  return room.id as string;
}

// `data` is typed as present, like an untyped `.rpc`'s: callers check `error` first.
type SeedResult<T> = { data: T; error: { message: string; code?: string } | null };

let seedAdmin: SupabaseClient | undefined;
const seeder = () => (seedAdmin ??= createTestAdminClient());

async function seeded<T>(write: () => Promise<T>): Promise<SeedResult<T>> {
  try {
    return { data: await write(), error: null };
  } catch (error) {
    return { data: null as T, error: error as { message: string; code?: string } };
  }
}

/**
 * Who `client` acts as, as the API resolves it (#665 dropped SQL `current_player_id`): the token's
 * `user_metadata.sub`, else the auth id, replaced by an admin's Acting As pointer only in the Test Room.
 */
async function actingPlayer(client: SupabaseClient, args: { p_round_id?: string; p_room_id?: string }) {
  const { data: auth, error: authErr } = await client.auth.getUser();
  if (authErr) throw authErr;
  const real = (auth.user.user_metadata.sub as string | undefined) ?? auth.user.id;
  const admin = seeder();
  let roomId = args.p_room_id ?? null;
  if (!roomId && args.p_round_id) {
    const { data, error } = await admin.from("rounds").select("room_id").eq("id", args.p_round_id).maybeSingle();
    if (error) throw error;
    roomId = (data?.room_id as string | undefined) ?? null;
  }
  if (!roomId) return real;
  const [{ data: player, error: pErr }, { data: pointer, error: aErr }, { data: room, error: rErr }] = await Promise.all([
    admin.from("players").select("is_admin").eq("id", real).maybeSingle(),
    admin.from("admin_acting_as").select("acting_as_player_id").eq("admin_player_id", real).maybeSingle(),
    admin.from("rooms").select("is_test").eq("id", roomId).maybeSingle(),
  ]);
  if (pErr ?? aErr ?? rErr) throw pErr ?? aErr ?? rErr;
  const actingAs = pointer?.acting_as_player_id as string | null | undefined;
  return player?.is_admin && actingAs && room?.is_test ? actingAs : real;
}

/**
 * Whether `roundId` is a Brew Debt round: a participant owes a Brew IOU from an earlier resolved round of the same
 * kind, not yet paid, and has no Brewer Immunity live. The API decides this in C# (`Rules.BrewDebtDue`); #665 dropped
 * the SQL `_brew_debt_due` this helper used to call.
 */
async function brewDebtDue(roundId: string): Promise<boolean> {
  const admin = seeder();
  const { data: round, error } = await admin.from("rounds").select("room_id, closed_at, rooms(is_test)").eq("id", roundId).single();
  if (error) throw error;
  const { count, error: rollErr } = await admin
    .from("rolls").select("*", { count: "exact", head: true }).eq("round_id", roundId).eq("layer", 0);
  if (rollErr) throw rollErr;
  if ((count ?? 0) > 0) return false;

  const { data: parts, error: partErr } = await admin
    .from("round_participants").select("player_id").eq("round_id", roundId).is("excluded_at", null);
  if (partErr) throw partErr;
  const players = (parts ?? []).map((p) => p.player_id as string);
  if (players.length === 0) return false;

  const { data: live, error: liveErr } = await admin.rpc("_rr_active_effects_as_of", {
    p_room_id: round.room_id,
    p_as_of_round_id: roundId,
  });
  if (liveErr) throw liveErr;
  const immune = new Set(
    (live as { effect_kind: string; target_player_id: string }[])
      .filter((e) => e.effect_kind === "brewer_immunity")
      .map((e) => e.target_player_id),
  );

  const { data: casts, error: castErr } = await admin.from("spell_casts").select("id, caster_id").in("caster_id", players);
  if (castErr) throw castErr;
  const castIds = (casts ?? []).filter((c) => !immune.has(c.caster_id as string)).map((c) => c.id as string);
  if (castIds.length === 0) return false;

  const { data: sourced, error: srcErr } = await admin
    .from("rounds")
    .select("id, status, resolved_at, brewer_source, brewer_source_cast_id, rooms(is_test)")
    .in("brewer_source_cast_id", castIds)
    .neq("id", roundId);
  if (srcErr) throw srcErr;
  const isTest = (round.rooms as unknown as { is_test: boolean }).is_test;
  const cutoff = round.closed_at ? new Date(round.closed_at as string) : new Date();
  const paid = new Set(
    (sourced ?? []).filter((r) => r.brewer_source === "brew_debt").map((r) => r.brewer_source_cast_id as string),
  );
  return (sourced ?? []).some(
    (r) =>
      r.brewer_source === "brew_iou" &&
      r.status === "resolved" &&
      new Date(r.resolved_at as string) < cutoff &&
      (r.rooms as unknown as { is_test: boolean }).is_test === isTest &&
      !paid.has(r.brewer_source_cast_id as string),
  );
}

/** A player's live Courage Tokens as of `roundId`, oldest first: what `_unspent_courage_tokens` read (dropped at #665). */
export async function liveCourageTokens(roundId: string, playerId: string) {
  const admin = seeder();
  const { data: round, error } = await admin.from("rounds").select("room_id").eq("id", roundId).single();
  if (error) throw error;
  const { data, error: liveErr } = await admin.rpc("_rr_active_effects_as_of", {
    p_room_id: round.room_id,
    p_as_of_round_id: roundId,
  });
  if (liveErr) throw liveErr;
  return (data as { id: string; source_cast_id: string; effect_kind: string; target_player_id: string; created_at: string }[])
    .filter((e) => e.effect_kind === "courage_token" && e.target_player_id === playerId)
    .sort((a, b) => (a.created_at < b.created_at ? -1 : a.created_at > b.created_at ? 1 : a.id < b.id ? -1 : 1))
    .map((e) => ({ effect_id: e.id, source_cast_id: e.source_cast_id }));
}

/**
 * Round setup the API owns now (#552 dropped `start_round`, `declare_in` and `close_round`). These write the same
 * rows as the service role, with no rule checks: a test that wants a refusal belongs in the C# suite. Each returns
 * `{ data, error }` like the `.rpc` it replaced. This starts a round in `roomId`, or today's real room.
 */
export function startRoundAs(client: SupabaseClient, roomId?: string | null): Promise<SeedResult<string>> {
  return seeded(async () => {
    const admin = seeder();
    let room = roomId ?? undefined;
    if (!room) {
      const today = new Intl.DateTimeFormat("en-CA", { timeZone: "Europe/London" }).format(new Date());
      const { data, error } = await admin.from("rooms").select("id").eq("date", today).eq("is_test", false).single();
      if (error) throw error;
      room = data.id as string;
    }
    const playerId = await actingPlayer(client, { p_room_id: room });
    const { data: round, error } = await admin
      .from("rounds")
      .insert({ room_id: room, started_by: playerId, status: "open" })
      .select("id")
      .single();
    if (error) throw error;
    const { error: pErr } = await admin.from("round_participants").insert({ round_id: round.id, player_id: playerId });
    if (pErr) throw pErr;
    return round.id as string;
  });
}

/** Declares `client`'s player into an open round. See `startRoundAs`. */
export function declareInAs(client: SupabaseClient, roundId: string): Promise<SeedResult<null>> {
  return seeded(async () => {
    const playerId = await actingPlayer(client, { p_round_id: roundId });
    const { error } = await seeder()
      .from("round_participants")
      .upsert({ round_id: roundId, player_id: playerId }, { onConflict: "round_id,player_id", ignoreDuplicates: true });
    if (error) throw error;
    return null;
  });
}

/**
 * Closes declarations: locks the roster, fans out TABLE / ALL_OTHER_PLAYERS placeholders and fixes Brewmageddon's
 * compelled set outside a debt round, through the same bridges the API's close calls. See `startRoundAs`.
 */
export function closeRoundAs(roundId: string): Promise<SeedResult<null>> {
  return seeded(async () => {
    const admin = seeder();
    const { error } = await admin
      .from("rounds")
      .update({ status: "closed", closed_at: new Date().toISOString() })
      .eq("id", roundId);
    if (error) throw error;
    const { error: fanErr } = await admin.rpc("_fan_out_table_placeholder_casts", { p_round_id: roundId });
    if (fanErr) throw fanErr;
    if (!(await brewDebtDue(roundId))) {
      const { error: fixErr } = await admin.rpc("_fix_compelled_set", { p_round_id: roundId });
      if (fixErr) throw fixErr;
    }
    return null;
  });
}

/** One drawn card, in the shape the dropped draw RPCs returned. */
export type DrawRow = { instance_id: string; needs_swap_decision: boolean };

/**
 * Spell draws the API owns now (#554 dropped `record_pending_spell_draw` and the draw RPCs). Like `startRoundAs`,
 * these write as the service role with no rule checks, through the Draw Redirect bridges the API calls:
 * `_apply_crit_redirect` picks a crit's recipient, `_land_drawn_instance` places the card. This records a crit's
 * Pending Spell Draw for `client`'s player in `roundId`.
 */
export function recordPendingDrawAs(
  client: SupabaseClient,
  roundId: string,
  trigger: "nat1" | "nat20",
): Promise<SeedResult<null>> {
  return seeded(async () => {
    const admin = seeder();
    const playerId = await actingPlayer(client, { p_round_id: roundId });
    const { data: recipient, error } = await admin.rpc("_apply_crit_redirect", {
      p_round_id: roundId,
      p_player_id: playerId,
    });
    if (error) throw error;
    if (recipient === null) return null;
    const { error: insErr } = await admin
      .from("pending_spell_draws")
      .upsert({ round_id: roundId, player_id: recipient, trigger }, { onConflict: "round_id,player_id", ignoreDuplicates: true });
    if (insErr) throw insErr;
    return null;
  });
}

/** Draws `client`'s Pending Spell Draw for `roundId`: a random card, or `cardId` ("I drew this IRL"). */
export function drawPendingAs(client: SupabaseClient, roundId: string, cardId?: string): Promise<SeedResult<DrawRow[]>> {
  return seeded(async () => {
    const admin = seeder();
    const playerId = await actingPlayer(client, { p_round_id: roundId });
    const { data: pending, error } = await admin
      .from("pending_spell_draws")
      .select("trigger")
      .eq("round_id", roundId)
      .eq("player_id", playerId)
      .maybeSingle();
    if (error) throw error;
    if (!pending) throw new Error(`drawPendingAs: no pending spell draw for ${playerId} in ${roundId}`);
    const instanceId = await claimInDeck(cardId);
    const { error: delErr } = await admin
      .from("pending_spell_draws")
      .delete()
      .eq("round_id", roundId)
      .eq("player_id", playerId);
    if (delErr) throw delErr;
    return instanceId ? [await land(playerId, instanceId, pending.trigger as string)] : [];
  });
}

/** Draws a random card for `client`'s player with no round or pending row (what `draw_spell_card` did). */
export function drawCardAs(client: SupabaseClient, trigger: "nat1" | "nat20"): Promise<SeedResult<DrawRow[]>> {
  return seeded(async () => {
    const playerId = await actingPlayer(client, {});
    const instanceId = await claimInDeck();
    return instanceId ? [await land(playerId, instanceId, trigger)] : [];
  });
}

/**
 * Casts `client`'s held Action card pre-roll (#557 dropped `cast_spell_card`). Like `startRoundAs`, this writes as
 * the service role with no rule checks, and only for a card the generic `spell_card_effects` loop handles (no
 * CHOSEN_PLAYERS, no by-name card). It writes the rows the API's loop writes, through the same bridges:
 * `record_active_effect_if_persistent` projects each targeted row. Brewmageddon's bookkeeping runs as the API's
 * `LayerReadiness.FinishCompelledCast` does it (#664 dropped `_rr_finish_compelled_cast`): an outstanding compulsion
 * (`_compelled_outstanding`) fans the card's placeholders out, then every row is stamped `compelled_by`. An OPPONENT card with no `targetPlayerId` is deferred (`target_pending`). Returns the first cast id.
 */
export function castCardAs(
  client: SupabaseClient,
  roundId: string,
  opts: { targetPlayerId?: string; declaredNumber?: number } = {},
): Promise<SeedResult<string>> {
  return seeded(async () => {
    const admin = seeder();
    const casterId = await actingPlayer(client, { p_round_id: roundId });
    const { data: round, error: roundErr } = await admin.from("rounds").select("room_id").eq("id", roundId).single();
    if (roundErr) throw roundErr;
    const roomId = round.room_id as string;
    const { data: held, error: heldErr } = await admin
      .from("spell_deck_instances")
      .select("id, card_id")
      .eq("held_by_player", casterId)
      .eq("location", "held")
      .single();
    if (heldErr) throw heldErr;
    const { data: effects, error: effErr } = await admin
      .from("spell_card_effects")
      .select("target_role, effect_kind, effect_params")
      .eq("card_id", held.card_id)
      .neq("target_role", "WILD")
      .order("ordinal");
    if (effErr) throw effErr;
    if (!effects?.length) throw new Error("castCardAs: the held card has no generic effect rows");

    const { error: returnErr } = await admin
      .from("spell_deck_instances")
      .update({ location: "in_deck", held_by_player: null })
      .eq("id", held.id);
    if (returnErr) throw returnErr;

    const placeholderKinds = ["flat_modifier", "dice_modifier", "modifier_multiplier", "set_modifier", "forced_reroll"];
    let firstCastId: string | null = null;
    for (const e of effects) {
      const role = e.target_role as string;
      const kind = e.effect_kind as string;
      if (role === "CHOSEN_PLAYERS") throw new Error("castCardAs: CHOSEN_PLAYERS cards are not supported");
      let params = e.effect_params as Record<string, unknown>;
      let target: string | null = null;
      let pending = false;
      if (kind === "declared_number_tea_maker") params = { number: opts.declaredNumber };
      else if (role === "CASTER") target = casterId;
      else if (role === "TABLE" || role === "ALL_OTHER_PLAYERS") pending = placeholderKinds.includes(kind);
      else {
        target = opts.targetPlayerId ?? null;
        pending = target === null;
      }

      const { data: cast, error: castErr } = await admin
        .from("spell_casts")
        .insert({
          round_id: roundId,
          caster_id: casterId,
          card_instance_id: held.id,
          target_player_id: target,
          target_pending: pending,
          effect_kind: kind,
          effect_params: params,
          target_role: role,
        })
        .select("id")
        .single();
      if (castErr) throw castErr;
      firstCastId ??= cast.id as string;

      if (kind === "declared_number_tea_maker") {
        const { error: sentinelErr } = await admin.from("spell_active_effects").insert({
          room_id: roomId,
          target_player_id: casterId,
          caster_id: casterId,
          source_cast_id: cast.id,
          card_id: held.card_id,
          effect_kind: kind,
          effect_params: params,
          rounds_remaining: 1,
        });
        if (sentinelErr) throw sentinelErr;
      } else if (kind === "reset_persistent_modifier") {
        const { error: resetErr } = await admin.from("room_players").update({ modifier: 0 }).eq("room_id", roomId);
        if (resetErr) throw resetErr;
      } else if (target !== null) {
        const { error: projErr } = await admin.rpc("record_active_effect_if_persistent", {
          p_room_id: roomId,
          p_caster_id: casterId,
          p_target_player_id: target,
          p_card_id: held.card_id,
          p_effect_kind: kind,
          p_effect_params: params,
          p_source_cast_id: cast.id,
        });
        if (projErr) throw projErr;
      }
    }

    const { data: outstanding, error: outErr } = await admin.rpc("_compelled_outstanding", { p_round_id: roundId });
    if (outErr) throw outErr;
    const owed = (outstanding as { player_id: string; card_instance_id: string; brewmageddon_cast_id: string }[]).find(
      (o) => o.player_id === casterId && o.card_instance_id === held.id,
    );
    if (owed) {
      const { error: fanErr } = await admin.rpc("_fan_out_table_placeholder_casts", {
        p_round_id: roundId,
        p_card_instance_id: held.id,
      });
      if (fanErr) throw fanErr;
      const { data: rows, error: rowsErr } = await admin
        .from("spell_casts")
        .select("id, cast_inputs")
        .eq("round_id", roundId)
        .eq("card_instance_id", held.id)
        .eq("caster_id", casterId);
      if (rowsErr) throw rowsErr;
      for (const row of rows as { id: string; cast_inputs: Record<string, unknown> | null }[]) {
        const { error } = await admin
          .from("spell_casts")
          .update({ cast_inputs: { ...(row.cast_inputs ?? {}), compelled_by: owed.brewmageddon_cast_id } })
          .eq("id", row.id);
        if (error) throw error;
      }
    }
    return firstCastId as string;
  });
}

/**
 * Names a deferred cast's target after declarations close (#557 dropped `set_spell_cast_target`), as the API does:
 * the cast row gets the target, a cast named while the layer-0 Reaction Window is open is attached to it
 * (the API's `AttachPreRollForcedRerolls`; #664 dropped the SQL), and the row is projected through `record_active_effect_if_persistent`.
 */
export function setCastTargetAs(castId: string, targetPlayerId: string): Promise<SeedResult<null>> {
  return seeded(async () => {
    const admin = seeder();
    const { data: cast, error: castErr } = await admin
      .from("spell_casts")
      .update({ target_player_id: targetPlayerId, target_pending: false })
      .eq("id", castId)
      .select("round_id, caster_id, effect_kind, effect_params, spell_deck_instances(card_id), rounds(room_id)")
      .single();
    if (castErr) throw castErr;
    const { data: window, error: winErr } = await admin
      .from("spell_reaction_windows")
      .select("id")
      .eq("round_id", cast.round_id)
      .eq("layer", 0)
      .eq("status", "open")
      .maybeSingle();
    if (winErr) throw winErr;
    if (window) {
      const { error } = await admin
        .from("spell_casts")
        .update({ reaction_window_id: window.id })
        .eq("round_id", cast.round_id)
        .eq("effect_kind", "forced_reroll")
        .is("reaction_window_id", null)
        .eq("target_pending", false)
        .eq("negated", false);
      if (error) throw error;
    }
    const one = <T>(v: T | T[]) => (Array.isArray(v) ? v[0]! : v);
    const { error } = await admin.rpc("record_active_effect_if_persistent", {
      p_room_id: one(cast.rounds as { room_id: string } | { room_id: string }[]).room_id,
      p_caster_id: cast.caster_id,
      p_target_player_id: targetPlayerId,
      p_card_id: one(cast.spell_deck_instances as { card_id: string } | { card_id: string }[]).card_id,
      p_effect_kind: cast.effect_kind,
      p_effect_params: cast.effect_params,
      p_source_cast_id: castId,
    });
    if (error) throw error;
    return null;
  });
}

/** One in-deck instance, of `cardId` or at random; null for an empty deck. */
async function claimInDeck(cardId?: string): Promise<string | null> {
  let query = seeder().from("spell_deck_instances").select("id").eq("location", "in_deck");
  if (cardId) query = query.eq("card_id", cardId);
  const { data, error } = await query;
  if (error) throw error;
  const ids = (data ?? []).map((r) => r.id as string);
  if (cardId && ids.length === 0) throw new Error(`claimInDeck: card ${cardId} is not in the deck`);
  return ids.length ? ids[Math.floor(Math.random() * ids.length)]! : null;
}

async function land(playerId: string, instanceId: string, trigger: string): Promise<DrawRow> {
  const { data, error } = await seeder().rpc("_land_drawn_instance", {
    p_player_id: playerId,
    p_instance_id: instanceId,
    p_trigger: trigger,
  });
  if (error) throw error;
  return { instance_id: instanceId, needs_swap_decision: data === true };
}

/**
 * Creates a fresh room with `is_test = false` and returns its id.
 *
 * `rooms.date` is nullable (0024, for the dateless Test Room), so this
 * leaves it null -- the `rooms_date_key` partial unique index is on `date`
 * `where not is_test`, and NULLs never collide there, so every call yields
 * an independent room with no date bookkeeping.
 *
 * ADR 0002 frames a null `rooms.date` as the Test Room's property and warns
 * that sentinel dates "read as real data"; a null-dated non-test room is the
 * mirror-image anomaly. It's tolerated here because it never leaves the test
 * suite: nothing in the app creates one, and `stats_room_history` (the only
 * reader that surfaces `date`) just sorts it last.
 *
 * `rounds`, `round_participants` and `rooms` are all world-readable to
 * `authenticated` (RLS `using (true)`), so a signed-in client reads back
 * rounds seeded here with no room_players membership needed.
 */
export async function seedNonTestRoom(
  admin: SupabaseClient,
  cleanup: ReturnType<typeof createTestCleanup>,
) {
  const { data, error } = await admin
    .from("rooms")
    .insert({ is_test: false })
    .select("id")
    .single();
  if (error) throw error;
  const roomId = (data as { id: string }).id;
  cleanup.trackRoom(roomId);
  return roomId;
}

/**
 * `signUpSignInAndEnterRoom` but with `roomId` pointing at a fresh
 * `seedNonTestRoom` instead of today's shared room.
 *
 * Use this in any file that asserts on the `stats_*` views (they filter
 * `not rooms.is_test`) or anything else gated on a room's `is_test` flag:
 * today's shared room is joined by every `signUpSignInAndEnterRoom` call and
 * never deleted per test, and it collects every round another file resolved
 * there today (which closes the Order and Rating windows) and every player a
 * teardown leaked. Seeding into an own room sidesteps all of that.
 */
export async function signUpSignInIntoNonTestRoom(
  admin: SupabaseClient,
  cleanup: ReturnType<typeof createTestCleanup>,
  label: string,
) {
  const player = await signUpSignInAndEnterRoom(admin, cleanup, label);
  const roomId = await seedNonTestRoom(admin, cleanup);
  return { ...player, roomId };
}

/**
 * A fresh null-dated room whose room_players are exactly `playerIds`
 * (modifier 0), for tests that start real rounds and need to know who else is
 * in the room — pass the id to `start_round({ p_room_id })`. Today's shared
 * room collects every player a teardown ever leaked, so a room-wide pick
 * (Wild Brew Surge's random swap partner, say) can land on a stranger there
 * (issue #422).
 *
 * `isTest: true` gives an admin-puppet Test Room (submit_roll_as,
 * the puppet draw) without flipping today's shared room: once that one is
 * `is_test`, room entry makes a second today-dated room and it and
 * start_round() then pick between them arbitrarily.
 */
export async function seedDedicatedRoom(
  admin: SupabaseClient,
  cleanup: ReturnType<typeof createTestCleanup>,
  playerIds: string[],
  opts: { isTest?: boolean } = {},
) {
  const { data, error: roomError } = await admin
    .from("rooms")
    .insert({ is_test: opts.isTest ?? false })
    .select("id")
    .single();
  if (roomError) throw roomError;
  const roomId = (data as { id: string }).id;
  cleanup.trackRoom(roomId);
  const { error } = await admin
    .from("room_players")
    .insert(playerIds.map((player_id) => ({ room_id: roomId, player_id })));
  if (error) throw error;
  return roomId;
}

/**
 * Seeds a past round in `roomId` directly (admin bypasses RLS): its
 * participants and layer-0 rolls, with `status` (default 'resolved') and a
 * `started_at` in the past so it sorts before any round opened afterwards.
 * For cards that read an earlier round, e.g. Last Drip (issue #426).
 */
export async function seedPastRound(
  admin: SupabaseClient,
  cleanup: ReturnType<typeof createTestCleanup>,
  roomId: string,
  rolls: { playerId: string; value: number; modifierSnapshot?: number }[],
  opts: { status?: "resolved" | "cancelled"; minutesAgo?: number } = {},
) {
  const startedAt = new Date(Date.now() - (opts.minutesAgo ?? 60) * 60_000);
  const status = opts.status ?? "resolved";
  const { data, error } = await admin
    .from("rounds")
    .insert({
      room_id: roomId,
      started_by: rolls[0]!.playerId,
      status,
      started_at: startedAt.toISOString(),
      resolved_at: status === "resolved" ? startedAt.toISOString() : null,
    })
    .select("id")
    .single();
  if (error) throw error;
  const roundId = (data as { id: string }).id;
  cleanup.trackRound(roundId);

  const { error: pErr } = await admin
    .from("round_participants")
    .insert(rolls.map((r) => ({ round_id: roundId, player_id: r.playerId })));
  if (pErr) throw pErr;
  const { error: rErr } = await admin.from("rolls").insert(
    rolls.map((r) => ({
      round_id: roundId,
      player_id: r.playerId,
      layer: 0,
      value: r.value,
      input_mode: "manual",
      modifier_snapshot: r.modifierSnapshot ?? 0,
    })),
  );
  if (rErr) throw rErr;
  return roundId;
}

/**
 * The non-working spell cards still parked at location 'benched' (migration
 * 0074, issue #284) so the deck claim skips them. Kept in sync by hand as
 * each card is implemented and un-benched: 0074 benched 39; Yorkshire Terror
 * (#286, migration 0075), Saving Steep (#308, migration 0081), the four ward
 * cards — Jinxed Biscuit, Cast-Iron Kettle, Bag for Life, Eternal Steep
 * (#309, migration 0082) — the three round-scoped modifier snapshot cards —
 * Bes-Tea, Tea Leaf, Spillage (#343, migration 0087) — the three durable
 * persistent-modifier cards — Chai-nge of Heart, Tea-tally Spent, Bitter
 * Leech (#342, migration 0088) — the three Effect Invocation cards —
 * Saucerer's Apprentice, Genie in the Teapot, Brew-merang (#316, migration
 * 0093) — the four chosen-pair roll-transform cards — Brew-tal Swap, Stir the
 * Pot, Steaming Mug Bond, Tea for Two (#318, migration 0096) — Gambler's
 * Infusion (conditional advantage, #319, migration 0095) — the two
 * fixed-roll cards — Steady Hand, Sleeping Camomile (#317, migration 0094) —
 * Prophe-Tea (persistent advantage, #320, migration 0097) — Cloud of Cream
 * (targeting skip, #321, migration 0099) — Tea Heist (#438, migration 0117) —
 * Brewmageddon (Compelled Cast, #440, migration 0119) — Last Drip (#426,
 * migration 0124) — PG Tipped (conditional override, #427, migration 0126) —
 * The Last Cuppa (brewer immunity, #428, migration 0128) — Tea Party Revolt
 * (lowest roller picks, #430, migration 0131) — Earl of Earl Grey (#429,
 * migration 0133) — Loose Leaf (roll-off, #431, migration 0135) — Brew IOU
 * (Brew Debt, #432, migration 0137) — Loaf of Lipton (Roll Exemption,
 * #433, migration 0139) — Tea Cosy (immunity + Roll Exemption, #434,
 * migration 0141) — Marked for Brew (Draw Redirect, #436, migration 0143) —
 * Stale Biscuit (Draw Redirect, #437, migration 0145) — and Liquid Courage
 * (Courage Token, #439, migration 0147) — are now live. Kettle Crash was
 * un-benched long ago (#285, migration 0076) but lingered on this list, so
 * releaseHeldCards re-benched it after any test that held it. None remain.
 * A test that force-holds one of these must return it to the bench, not the
 * deck, on cleanup — releaseHeldCards below does that.
 */
export const BENCHED_SPELL_CARDS: readonly string[] = [];

/**
 * Forces a specific catalog card into a player's hand directly (admin
 * bypasses RLS) rather than relying on a random draw landing on the exact
 * card a test needs.
 */
export async function forceHold(
  admin: SupabaseClient,
  playerId: string,
  cardName: string,
): Promise<string> {
  const { data: card, error: cardError } = await admin
    .from("spell_cards")
    .select("id")
    .eq("name", cardName)
    .single();
  if (cardError) throw cardError;

  const { data: instance, error: instanceError } = await admin
    .from("spell_deck_instances")
    .select("id")
    .eq("card_id", card.id)
    .single();
  if (instanceError) throw instanceError;

  const { error: updateError } = await admin
    .from("spell_deck_instances")
    .update({ location: "held", held_by_player: playerId })
    .eq("id", instance.id);
  if (updateError) throw updateError;

  return instance.id as string;
}

/**
 * Records a spell_draws row for a specific catalog card directly (admin
 * bypasses RLS), the same "force it rather than rely on a random draw"
 * approach as forceHold above — but for draw *history* (spell_draws) rather
 * than current hold state (spell_deck_instances). Doesn't touch
 * spell_deck_instances location, so it's safe to call repeatedly against
 * the same card to build up a draw_count without fighting the one-held-
 * card-per-player constraint.
 */
export async function forceDraw(
  admin: SupabaseClient,
  playerId: string,
  cardName: string,
): Promise<void> {
  const { data: card, error: cardError } = await admin
    .from("spell_cards")
    .select("id")
    .eq("name", cardName)
    .single();
  if (cardError) throw cardError;

  const { data: instance, error: instanceError } = await admin
    .from("spell_deck_instances")
    .select("id")
    .eq("card_id", card.id)
    .single();
  if (instanceError) throw instanceError;

  const { error: drawError } = await admin
    .from("spell_draws")
    .insert({ player_id: playerId, card_instance_id: instance.id, trigger: "nat1" });
  if (drawError) throw drawError;
}

/**
 * Seeds a persistent active effect the way it exists after #310: a real
 * spell_casts row (the Cast Log anchor — spell_active_effects.source_cast_id
 * is NOT NULL) plus the projected spell_active_effects row pointing at it.
 *
 * By default the source cast lands in a fresh `resolved` round created just
 * for the seed (tracked for teardown), so the effect reads as "carried
 * forward from an earlier round" without colliding with a test's own
 * start_round (rounds_one_active_per_room only guards open/closed rounds).
 * Pass `roundId` to anchor the cast in an existing round instead.
 *
 * rounds_remaining is stored verbatim as the immutable duration snapshot
 * (#310); how many rounds are actually left is derived by
 * _rr_active_effects_as_of at read time.
 */
export async function seedActiveEffect(
  admin: SupabaseClient,
  cleanup: ReturnType<typeof createTestCleanup>,
  opts: {
    roomId: string;
    targetPlayerId: string;
    casterId: string;
    cardName: string;
    effectKind: string;
    effectParams?: Record<string, unknown>;
    roundsRemaining?: number | null;
    roundId?: string;
  },
): Promise<{ effectId: string; castId: string; roundId: string }> {
  const {
    roomId,
    targetPlayerId,
    casterId,
    cardName,
    effectKind,
    effectParams = {},
    roundsRemaining = null,
  } = opts;

  const { data: card, error: cardError } = await admin
    .from("spell_cards")
    .select("id")
    .eq("name", cardName)
    .single();
  if (cardError) throw cardError;

  const { data: instance, error: instanceError } = await admin
    .from("spell_deck_instances")
    .select("id")
    .eq("card_id", card.id)
    .single();
  if (instanceError) throw instanceError;

  let roundId = opts.roundId;
  if (!roundId) {
    const { data: round, error: roundError } = await admin
      .from("rounds")
      .insert({
        room_id: roomId,
        started_by: casterId,
        status: "resolved",
        resolved_at: new Date().toISOString(),
      })
      .select("id")
      .single();
    if (roundError) throw roundError;
    roundId = round.id as string;
    cleanup.trackRound(roundId);
  }

  const { data: cast, error: castError } = await admin
    .from("spell_casts")
    .insert({
      round_id: roundId,
      caster_id: casterId,
      card_instance_id: instance.id,
      target_player_id: targetPlayerId,
      target_pending: false,
      effect_kind: effectKind,
      effect_params: effectParams,
    })
    .select("id")
    .single();
  if (castError) throw castError;

  const { data: effect, error: effectError } = await admin
    .from("spell_active_effects")
    .insert({
      room_id: roomId,
      target_player_id: targetPlayerId,
      caster_id: casterId,
      source_cast_id: cast.id,
      card_id: card.id,
      effect_kind: effectKind,
      effect_params: effectParams,
      rounds_remaining: roundsRemaining,
    })
    .select("id")
    .single();
  if (effectError) throw effectError;

  return { effectId: effect.id as string, castId: cast.id as string, roundId };
}

export type RoundModifierEffectRow = {
  target_player_id: string;
  effect_kind: string;
  effect_params: Record<string, unknown>;
  resolved_value: number | null;
  card_name: string;
  caster_player_id: string;
};

const ROUND_CAST_EFFECT_KINDS = [
  "flat_modifier",
  "dice_modifier",
  "modifier_multiplier",
  "set_modifier",
  "advantage",
  "disadvantage",
];
const CARRIED_EFFECT_KINDS = ["flat_modifier", "dice_modifier", "modifier_multiplier", "set_modifier"];

/**
 * Test-only observation seam: the modifier-bucket effects a round's Cast Log
 * and active effects carry, in the row shape the retired
 * get_round_modifier_effects RPC returned. That RPC fed the TS badge
 * recomposition #402 deleted (ADR 0007); the production app now reads the
 * resolver's Resolution Summary instead, but these tests still want to see
 * "this cast landed as this effect on this player" before any roll exists.
 *
 * Same rows as the RPC: live (not negated, target set) casts of the modifier
 * / advantage kinds from non-persistent cards, plus the live carried-forward
 * modifier effects (via `client`, which `_rr_active_effects_as_of` is granted
 * to), ordered by cast / creation time.
 */
export async function roundModifierEffects(
  admin: SupabaseClient,
  client: SupabaseClient,
  roundId: string,
): Promise<{ data: RoundModifierEffectRow[] | null; error: Error | null }> {
  const { data: round, error: rErr } = await admin.from("rounds").select("room_id").eq("id", roundId).single();
  if (rErr) return { data: null, error: rErr };

  const { data: casts, error: cErr } = await admin
    .from("spell_casts")
    .select(
      "target_player_id, effect_kind, effect_params, cast_inputs, caster_id, cast_at, spell_deck_instances!inner(spell_cards!inner(name, duration_rounds))",
    )
    .eq("round_id", roundId)
    .eq("target_pending", false)
    .eq("negated", false)
    .in("effect_kind", ROUND_CAST_EFFECT_KINDS);
  if (cErr) return { data: null, error: cErr };

  const { data: carried, error: aErr } = await admin.rpc("_rr_active_effects_as_of", {
    p_room_id: round!.room_id,
    p_as_of_round_id: roundId,
  });
  if (aErr) return { data: null, error: aErr };
  const carriedRows = ((carried ?? []) as {
    target_player_id: string;
    effect_kind: string;
    effect_params: Record<string, unknown>;
    caster_id: string;
    card_id: string;
    created_at: string;
  }[]).filter((e) => CARRIED_EFFECT_KINDS.includes(e.effect_kind));
  const cardIds = [...new Set(carriedRows.map((e) => e.card_id))];
  const { data: cards, error: kErr } = cardIds.length
    ? await admin.from("spell_cards").select("id, name").in("id", cardIds)
    : { data: [], error: null };
  if (kErr) return { data: null, error: kErr };
  const cardName = new Map((cards ?? []).map((c) => [c.id as string, c.name as string]));

  type Card = { name: string; duration_rounds: number | null };
  const rows: (RoundModifierEffectRow & { ts: string })[] = [
    ...(casts ?? [])
      .filter((c) => {
        const card = (c.spell_deck_instances as unknown as { spell_cards: Card }).spell_cards;
        return card.duration_rounds === null;
      })
      .map((c) => {
        const card = (c.spell_deck_instances as unknown as { spell_cards: Card }).spell_cards;
        const inputs = (c.cast_inputs ?? {}) as { dice_roll?: number };
        const params = (c.effect_params ?? {}) as { sign?: number };
        return {
          target_player_id: c.target_player_id as string,
          effect_kind: c.effect_kind as string,
          effect_params: c.effect_params as Record<string, unknown>,
          resolved_value:
            c.effect_kind === "dice_modifier" && inputs.dice_roll != null
              ? Number(inputs.dice_roll) * (params.sign ?? 1)
              : null,
          card_name: card.name,
          caster_player_id: c.caster_id as string,
          ts: c.cast_at as string,
        };
      }),
    ...carriedRows.map((e) => ({
      target_player_id: e.target_player_id,
      effect_kind: e.effect_kind,
      effect_params: e.effect_params,
      resolved_value: null,
      card_name: cardName.get(e.card_id) ?? "",
      caster_player_id: e.caster_id,
      ts: e.created_at,
    })),
  ];
  rows.sort((a, b) => (a.ts < b.ts ? -1 : a.ts > b.ts ? 1 : 0));
  return { data: rows.map(({ ts: _ts, ...row }) => row), error: null };
}

/**
 * Narrows a room-scoped result (roundModifierEffects, and anything else
 * shaped with a target_player_id column) down to the row(s) for one or more
 * player ids.
 *
 * These RPCs are intentionally room-wide, not test-wide (persistent effects
 * must keep composing across every round in the room, and roster badges
 * must show every active effect on the roster) — so once the full suite
 * shares the daily room, a test asserting the RPC's *entire* result set
 * breaks as soon as another test leaves casts/effects behind in that same
 * room, even though the RPC returned exactly what it's supposed to (issue
 * #147). Player ids are generated fresh per test (signUpSignInAndEnterRoom),
 * so filtering by them is enough to isolate a test's own rows without
 * touching the RPCs themselves.
 */
export function byTarget<T extends { target_player_id: string }>(
  rows: T[],
  ...targetPlayerIds: string[]
): T[] {
  const wanted = new Set(targetPlayerIds);
  return rows.filter((row) => wanted.has(row.target_player_id));
}

export type LayerRollRow = {
  player_id: string;
  value: number;
  modifier_snapshot: number;
  discarded_value: number | null;
  entered_by_admin: boolean;
};

/**
 * Test-only observation seam: a Layer's rolls read directly as the service
 * role (rolls stay hidden from players until reveal), ordered by player.
 */
export async function getLayerRolls(admin: SupabaseClient, roundId: string, layer: number): Promise<LayerRollRow[]> {
  const { data, error } = await admin
    .from("rolls")
    .select("player_id, value, modifier_snapshot, discarded_value, entered_by_admin")
    .eq("round_id", roundId)
    .eq("layer", layer)
    .order("player_id");
  if (error) throw error;
  return (data ?? []) as LayerRollRow[];
}

/**
 * Tracks entities created during a test so they can be torn down in one
 * afterEach, instead of every test file hand-rolling the same arrays.
 */
export function createTestCleanup(admin: SupabaseClient) {
  const userIds: string[] = [];
  const whitelistedEmails: string[] = [];
  const playerIds: string[] = [];
  const roomIds: string[] = [];
  const roundIds: string[] = [];

  /**
   * Resets any spell_deck_instances row still pointing at a player back to
   * in_deck before the player row itself is deleted. held_by_player
   * references public.players(id) with no ON DELETE clause (0018) — a test
   * that forces a hold (or leaves a draw parked as pending_swap) and never
   * resolves it would otherwise block the player delete below, which
   * silently no-ops on error and permanently leaks both the orphaned
   * player row and the card's held state into later tests/runs (issue
   * #175).
   *
   * Player-scoped, so it's safe to run concurrently for every tracked
   * player/user in a teardown layer. The benched cards a release like this
   * un-parks are re-parked once per layer by reBenchLooseBenchedCards().
   */
  async function releaseHeldCards(playerId: string) {
    const { error } = await admin
      .from("spell_deck_instances")
      .update({ location: "in_deck", held_by_player: null })
      .eq("held_by_player", playerId);
    if (error) throw error;
  }

  /**
   * Any card migration 0074 parks at 'benched' (issue #284) that a test
   * force-held was just sent back to 'in_deck' by releaseHeldCards, quietly
   * un-benching it for the rest of the run. Re-park every benched card
   * sitting loose in the deck so the non-working-card pool stays out of
   * the deck. This scans the whole deck rather than one player's
   * rows, so run() calls it once per teardown layer, not once per entity.
   *
   * Gated on an existing 'benched' row so this is a no-op — and, crucially,
   * won't trip the pre-0074 three-value location check constraint — when
   * run against a DB where migration 0074 hasn't been applied.
   */
  async function reBenchLooseBenchedCards() {
    const { data: benchedProbe, error: probeErr } = await admin
      .from("spell_deck_instances")
      .select("id")
      .eq("location", "benched")
      .limit(1);
    if (probeErr) throw probeErr;
    if (!benchedProbe || benchedProbe.length === 0) return;

    const { data: benchedCards, error: benchedErr } = await admin
      .from("spell_cards")
      .select("id")
      .in("name", [...BENCHED_SPELL_CARDS]);
    if (benchedErr) throw benchedErr;

    const { error: reBenchErr } = await admin
      .from("spell_deck_instances")
      .update({ location: "benched", held_by_player: null })
      .is("held_by_player", null)
      .eq("location", "in_deck")
      .in(
        "card_id",
        (benchedCards ?? []).map((c) => c.id),
      );
    if (reBenchErr) throw reBenchErr;
  }

  /**
   * Deletes any spell_active_effects row still referencing a player, as
   * either caster or target. Unlike spell_casts (cascades away with its
   * round, which cleanup always deletes), spell_active_effects cascades
   * only off room_id (0020) — and this suite's rooms are the shared
   * "today's room" from room entry, never deleted per test. A
   * persistent effect left active past its owning test (e.g. Calami-Tea's
   * immediate-resolve CHOSEN_PLAYERS effect) would otherwise block the
   * caster's or target's player delete below the same way held cards did
   * (issue #175).
   */
  async function releaseActiveEffects(playerId: string) {
    const { error } = await admin
      .from("spell_active_effects")
      .delete()
      .or(`caster_id.eq.${playerId},target_player_id.eq.${playerId}`);
    if (error) throw error;
  }

  /**
   * Deletes the tracked rounds concurrently, retrying any that fail until a
   * pass makes no progress. Until 0116 (issue #441), spell_casts.source_cast_id
   * had no ON DELETE clause and points across rounds — a later round's Bitter
   * Leech / Calami-Tea tick rows reference the earlier round's cast — so the
   * earlier round's delete was rejected whenever it raced ahead of the later
   * one. That used to fail silently, leaving the round's casts to block the
   * player delete below with a spell_casts_*_player_id_fkey error (issue #422).
   * That FK is now ON DELETE SET NULL; the retry stays as a guard for any other
   * backwards cross-round reference. Such references always point backwards,
   * so each pass frees at least one round; a pass with no progress is a real
   * leak and throws.
   */
  async function deleteRounds(ids: string[]) {
    let pending = ids;
    while (pending.length > 0) {
      const results = await Promise.all(
        pending.map(async (roundId) => {
          const { error } = await admin.from("rounds").delete().eq("id", roundId);
          return { roundId, error };
        }),
      );
      const failed = results.filter((r) => r.error);
      if (failed.length === pending.length) {
        throw new Error(
          `cleanup: could not delete rounds ${failed.map((f) => f.roundId).join(", ")}: ` +
            failed[0]!.error!.message,
        );
      }
      pending = failed.map((f) => f.roundId);
    }
  }

  async function deletePlayer(playerId: string) {
    const { error } = await admin.from("players").delete().eq("id", playerId);
    if (error) throw error;
  }

  return {
    trackUser(userId: string) {
      userIds.push(userId);
    },
    trackWhitelistedEmail(email: string) {
      whitelistedEmails.push(email.toLowerCase());
    },
    /**
     * Tracks a public.players.id (the Google sub, not the auth.users id —
     * see googlePlayerId) created directly (not via trackUser's auth-user
     * path) so its row, and its room_players rows via cascade, get cleaned
     * up too.
     */
    trackPlayerId(playerId: string) {
      playerIds.push(playerId);
    },
    /**
     * Tracks a public.rooms.id created directly for a test (e.g. seeded
     * with an explicit past date), so both it and its room_players rows
     * get torn down.
     */
    trackRoom(roomId: string) {
      roomIds.push(roomId);
    },
    /**
     * Tracks a public.rounds.id created via start_round/direct seeding.
     * Rounds created against *today's* shared room can't be cleaned up by
     * deleting the room (other tests/real usage share it), so they need
     * their own teardown; round_participants cascade off the round.
     */
    trackRound(roundId: string) {
      roundIds.push(roundId);
    },
    async run() {
      // Teardown runs one FK layer at a time — rounds, then rooms, then
      // players, then auth users, then whitelist rows — but the entities
      // within a layer are independent, so they're deleted concurrently
      // (issue #332). The per-entity await chains below preserve the
      // child-before-parent order that matters.
      await deleteRounds(roundIds.splice(0));
      await Promise.all(
        roomIds.splice(0).map(async (roomId) => {
          await admin.from("room_players").delete().eq("room_id", roomId);
          await admin.from("rooms").delete().eq("id", roomId);
        }),
      );
      await Promise.all(
        playerIds.splice(0).map(async (playerId) => {
          // spell_draws.player_id has no ON DELETE CASCADE (0018), so a row
          // forced in via forceDraw would otherwise block this delete.
          await admin.from("spell_draws").delete().eq("player_id", playerId);
          await releaseHeldCards(playerId);
          await releaseActiveEffects(playerId);
          await deletePlayer(playerId);
        }),
      );
      await reBenchLooseBenchedCards();
      await Promise.all(
        userIds.splice(0).map(async (id) => {
          await admin.from("spell_draws").delete().eq("player_id", id);
          await releaseHeldCards(id);
          await releaseActiveEffects(id);
          await deletePlayer(id);
          await deleteTestUser(admin, id);
        }),
      );
      await reBenchLooseBenchedCards();
      await Promise.all(
        whitelistedEmails.splice(0).map((email) => removeFromWhitelist(admin, email)),
      );
    },
  };
}
