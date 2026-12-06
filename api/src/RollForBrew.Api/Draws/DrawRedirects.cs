using Npgsql;
using RollForBrew.Api.Data;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Api.Draws;

/// <summary>
/// The Draw Redirect rules, ported at #672 from the SQL bridges <c>_apply_crit_redirect</c> (Marked for
/// Brew), <c>_lock_next_draw_mark</c> and <c>_land_drawn_instance</c> (Stale Biscuit). They run inside the
/// caller's transaction with the same statements and locks SQL took: a crit takes advisory locks on the
/// draw slots and re-reads, and a draw locks the mark's cast row <c>for update</c> and looks again if a
/// concurrent draw spent it. Which mark is live is <see cref="ActiveEffects.AsOf"/> over a snapshot read
/// in the same transaction, loaded only when the player has a mark of that kind at all.
/// </summary>
public static class DrawRedirects
{
    /// <summary>A crit's Pending Spell Draw, for whoever the redirect hook names.</summary>
    public static async Task RecordCritDraw(StoreSession s, Guid roundId, string player, string trigger, CancellationToken ct)
    {
        var recipient = await ApplyCritRedirect(s, roundId, player, ct);
        await Exec(s, ct, """
            insert into public.pending_spell_draws (round_id, player_id, trigger)
            values (@round, @player, @trigger)
            on conflict (round_id, player_id) do nothing
            """, ("round", roundId), ("player", recipient), ("trigger", trigger));
    }

    /// <summary>_apply_crit_redirect: who draws for <paramref name="player"/>'s crit. The player's oldest live
    /// Marked for Brew mark from an earlier round sends it to the marker; the mark is spent either way, and
    /// fizzles (the roller keeps the draw) when the marker already has a draw this round. A retry of a crit
    /// already handled gets the same answer. The roller's draw slot is locked so a redirect onto them waits
    /// for this insert; with a mark, both slots are locked in a fixed order and the mark read again.</summary>
    public static async Task<string> ApplyCritRedirect(StoreSession s, Guid roundId, string player, CancellationToken ct)
    {
        Guid? room = null;
        DateTimeOffset startedAt = default;
        int? layer = null, generation = null;
        await using (var cmd = Command(s, "select room_id, started_at, current_layer, replay_generation from public.rounds where id = @round",
            ("round", roundId)))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            if (await r.ReadAsync(ct))
                (room, startedAt, layer, generation) = (r.GetGuid(0), r.GetFieldValue<DateTimeOffset>(1), r.GetInt32(2), r.GetInt32(3));

        LiveDrawMark? mark = null;
        for (var pass = 1; pass <= 2; pass++)
        {
            await using (var cmd = Command(s, """
                select src.caster_id, src.cast_inputs ->> 'draw_redirect_outcome'
                  from public.spell_casts src
                 where src.effect_kind = 'draw_redirect'
                   and src.target_player_id = @player
                   and src.cast_inputs ->> 'consumed_by_round' = @round::text
                   and (src.cast_inputs ->> 'consumed_at_layer')::integer = @layer
                   and (src.cast_inputs ->> 'consumed_in_generation')::integer = @generation
                 limit 1
                """, ("player", player), ("round", roundId), ("layer", layer), ("generation", generation)))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                if (await r.ReadAsync(ct))
                    return !r.IsDBNull(1) && r.GetString(1) == "redirected" ? r.GetString(0) : player;

            mark = room is { } rm ? await NextCritMark(s, rm, roundId, startedAt, player, ct) : null;
            if (mark is null)
            {
                await Exec(s, ct, "select pg_advisory_xact_lock(hashtextextended(@round::text || ':' || @player, 0))",
                    ("round", roundId), ("player", player));
                return player;
            }
            if (pass == 2) break;

            // A concurrent crit may spend the mark while this one waits, so the loop reads it again.
            await Exec(s, ct, """
                select pg_advisory_xact_lock(hashtextextended(@round::text || ':' || x, 0))
                  from unnest(array[@player, @beneficiary]::text[]) as x
                 order by x
                """, ("round", roundId), ("player", player), ("beneficiary", mark.BeneficiaryId));
        }

        var fizzled = await Scalar(s, ct,
            "select exists (select 1 from public.pending_spell_draws where round_id = @round and player_id = @beneficiary)",
            ("round", roundId), ("beneficiary", mark!.BeneficiaryId)) is true;
        var outcome = fizzled ? "fizzled" : "redirected";
        await Exec(s, ct, """
            update public.spell_casts
               set cast_inputs = coalesce(cast_inputs, '{}'::jsonb)
                                 || jsonb_build_object(
                                      'consumed_by_round', @round,
                                      'consumed_at_layer', @layer,
                                      'consumed_in_generation', @generation,
                                      'draw_redirect_outcome', @outcome::text
                                    )
             where id = @cast
            """, ("round", roundId), ("layer", layer), ("generation", generation), ("outcome", outcome), ("cast", mark.SourceCastId));
        return fizzled ? player : mark.BeneficiaryId;
    }

    /// <summary>The player's oldest live <c>next_crit</c> mark as of the round, cast in an earlier round.</summary>
    private static async Task<LiveDrawMark?> NextCritMark(
        StoreSession s, Guid room, Guid roundId, DateTimeOffset startedAt, string player, CancellationToken ct)
    {
        if (!await HasMark(s, player, "next_crit", ct)) return null;
        var snap = await s.LoadForViewer(room, player, ct);
        var rounds = snap.Rounds.ToDictionary(r => r.Id);
        var casts = snap.SpellCasts.ToDictionary(c => c.Id);
        return ActiveEffects.AsOf(snap, room, roundId)
            .Where(e => IsMark(e, player, "next_crit")
                && casts.TryGetValue(e.SourceCastId, out var src) && rounds.TryGetValue(src.RoundId, out var sr)
                && sr.StartedAt < startedAt)
            .Select(e => new LiveDrawMark(e.CasterId, e.SourceCastId))
            .FirstOrDefault();
    }

    /// <summary>_lock_next_draw_mark: the player's oldest live Stale Biscuit (<c>next_draw</c>) mark whose cast
    /// round has resolved, judged as of each mark room's latest round, with its cast row locked <c>for
    /// update</c>. When a concurrent draw spent it while this one waited, it looks again.</summary>
    public static async Task<LiveDrawMark?> LockNextDrawMark(StoreSession s, string player, CancellationToken ct)
    {
        while (true)
        {
            if (!await HasMark(s, player, "next_draw", ct)) return null;

            var rooms = new List<(Guid Room, Guid Latest)>();
            await using (var cmd = Command(s, """
                select mr.room_id,
                       (select r.id from public.rounds r where r.room_id = mr.room_id order by r.started_at desc limit 1)
                  from (select distinct sae.room_id
                          from public.spell_active_effects sae
                         where sae.target_player_id = @player
                           and sae.effect_kind = 'draw_redirect'
                           and sae.effect_params ->> 'trigger' = 'next_draw') mr
                """, ("player", player)))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct))
                    if (!r.IsDBNull(1)) rooms.Add((r.GetGuid(0), r.GetGuid(1)));

            var marks = new List<ActiveEffectRow>();
            foreach (var (room, latest) in rooms)
            {
                var snap = await s.LoadForViewer(room, player, ct);
                var rounds = snap.Rounds.ToDictionary(r => r.Id);
                var casts = snap.SpellCasts.ToDictionary(c => c.Id);
                marks.AddRange(ActiveEffects.AsOf(snap, room, latest).Where(e => IsMark(e, player, "next_draw")
                    && casts.TryGetValue(e.SourceCastId, out var src) && rounds.TryGetValue(src.RoundId, out var sr)
                    && sr.ResolvedAt is not null));
            }
            if (marks.OrderBy(e => e.CreatedAt).ThenBy(e => e.Id.ToString("N"), StringComparer.Ordinal).FirstOrDefault() is not { } m)
                return null;

            // Still unspent once locked: this is the mark. Otherwise a concurrent caller just spent it.
            if (await Scalar(s, ct, """
                    select 1 from public.spell_casts
                     where id = @cast and cast_inputs ->> 'consumed_by_draw' is null
                       for update
                    """, ("cast", m.SourceCastId)) is not null)
                return new LiveDrawMark(m.CasterId, m.SourceCastId);
        }
    }

    /// <summary>_land_drawn_instance: places a claimed card. A live Stale Biscuit mark on the drawer sends it
    /// to the marker's free slot (and fizzles on a full hand); otherwise the drawer holds it, keeps it
    /// pending a keep-or-swap decision when already holding one, or, on a nat 1, swaps it in for the held
    /// card. The result is whether the drawer now owes a keep-or-swap decision.</summary>
    public static async Task<bool> LandDrawnInstance(StoreSession s, string player, Guid instance, string trigger, CancellationToken ct)
    {
        var mark = await LockNextDrawMark(s, player, ct);
        string? outcome = null;
        Guid drawId = default;
        var needsSwap = false;

        if (mark is not null)
        {
            var slot = await FreeHandSlot(s, mark.BeneficiaryId, ct);
            outcome = slot is null ? "fizzled" : "redirected";
            if (slot is not null)
            {
                await Exec(s, ct, "update public.spell_deck_instances set location = @slot, held_by_player = @player where id = @id",
                    ("slot", slot), ("player", mark.BeneficiaryId), ("id", instance));
                drawId = await InsertDraw(s, mark.BeneficiaryId, instance, trigger, ct);
            }
        }

        if (outcome != "redirected")
        {
            var alreadyHeld = await Scalar(s, ct,
                "select exists (select 1 from public.spell_deck_instances where held_by_player = @player and location = 'held')",
                ("player", player)) is true;
            if (alreadyHeld && trigger == "nat1")
            {
                await Exec(s, ct, """
                    update public.spell_deck_instances set location = 'in_deck', held_by_player = null
                     where held_by_player = @player and location = 'held'
                    """, ("player", player));
                await Exec(s, ct, "update public.spell_deck_instances set location = 'held', held_by_player = @player where id = @id",
                    ("player", player), ("id", instance));
            }
            else
            {
                await Exec(s, ct, "update public.spell_deck_instances set location = @slot, held_by_player = @player where id = @id",
                    ("slot", alreadyHeld ? "pending_swap" : "held"), ("player", player), ("id", instance));
                needsSwap = alreadyHeld;
            }
            drawId = await InsertDraw(s, player, instance, trigger, ct);
        }

        if (outcome is not null)
            await Exec(s, ct, """
                update public.spell_casts
                   set cast_inputs = coalesce(cast_inputs, '{}'::jsonb)
                                     || jsonb_build_object('consumed_by_draw', @draw, 'draw_redirect_outcome', @outcome::text)
                 where id = @cast
                """, ("draw", drawId), ("outcome", outcome), ("cast", mark!.SourceCastId));
        return needsSwap;
    }

    /// <summary>_rr_free_hand_slot: held for an empty hand, pending_swap when holding one, null when both slots are taken.</summary>
    public static async Task<string?> FreeHandSlot(StoreSession s, string player, CancellationToken ct) =>
        await Scalar(s, ct, """
            select case
              when not exists (select 1 from public.spell_deck_instances where held_by_player = @player and location = 'held') then 'held'
              when not exists (select 1 from public.spell_deck_instances where held_by_player = @player and location = 'pending_swap') then 'pending_swap'
            end
            """, ("player", player)) as string;

    private static bool IsMark(ActiveEffectRow e, string player, string trigger) =>
        e.TargetPlayerId == player && e.EffectKind == "draw_redirect" && ActiveEffects.Param(e.EffectParams, "trigger") == trigger;

    /// <summary>Whether any Draw Redirect row of this trigger targets the player: no row, no live mark, no snapshot to load.</summary>
    private static async Task<bool> HasMark(StoreSession s, string player, string trigger, CancellationToken ct) =>
        await Scalar(s, ct, """
            select exists (
              select 1 from public.spell_active_effects
               where target_player_id = @player and effect_kind = 'draw_redirect' and effect_params ->> 'trigger' = @trigger)
            """, ("player", player), ("trigger", trigger)) is true;

    private static async Task<Guid> InsertDraw(StoreSession s, string player, Guid instance, string trigger, CancellationToken ct) =>
        (Guid)(await Scalar(s, ct, """
            insert into public.spell_draws (player_id, card_instance_id, trigger)
            values (@player, @instance, @trigger)
            returning id
            """, ("player", player), ("instance", instance), ("trigger", trigger)))!;

    private static NpgsqlCommand Command(StoreSession s, string sql, params (string Name, object? Value)[] args)
    {
        var cmd = new NpgsqlCommand(sql, s.Connection, s.Transaction);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    private static async Task<object?> Scalar(StoreSession s, CancellationToken ct, string sql, params (string Name, object? Value)[] args)
    {
        await using var cmd = Command(s, sql, args);
        return await cmd.ExecuteScalarAsync(ct) is { } v and not DBNull ? v : null;
    }

    private static async Task Exec(StoreSession s, CancellationToken ct, string sql, params (string Name, object? Value)[] args)
    {
        await using var cmd = Command(s, sql, args);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
