using Npgsql;
using RollForBrew.Api.Data;
using RollForBrew.Domain.Commands;

namespace RollForBrew.Api.Draws;

/// <summary>A player's current hand state read directly from <c>spell_deck_instances</c>.</summary>
public sealed record PlayerHandState(Guid? HeldInstanceId, bool HasPendingSwap)
{
    /// <summary>First free hand slot: <c>held</c>, else <c>pending_swap</c>, else null.</summary>
    public string? FreeSlot => HeldInstanceId is null ? "held" : !HasPendingSwap ? "pending_swap" : null;
}

/// <summary>
/// Batched DB reads/locks supporting <see cref="DrawLanding"/>: locking the oldest live Stale Biscuit
/// (<c>next_draw</c>) mark across rooms in one statement, and reading a cross-room player's hand slots.
/// All Draw Redirect and landing decisions live in pure <see cref="DrawLanding"/>; all writes go
/// through <see cref="WritePersister"/>.
/// </summary>
public static class DrawRedirects
{
    /// <summary>
    /// Locks and returns the player's oldest live Stale Biscuit (<c>next_draw</c>) mark whose cast
    /// round has resolved, in one query. <c>for update of src</c> serialises concurrent draws across
    /// rooms: under READ COMMITTED, if a concurrent draw spends the first mark before committing,
    /// Postgres EvalPlanQual re-checks the predicate and locks the next live mark automatically.
    /// </summary>
    public static async Task<LiveDrawMark?> LockNextDrawMark(StoreSession s, string player, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select sae.caster_id, sae.source_cast_id
              from public.spell_active_effects sae
              join public.spell_casts src on src.id = sae.source_cast_id
              join public.rounds sr on sr.id = src.round_id
             where sae.target_player_id = @player
               and sae.effect_kind = 'draw_redirect'
               and sae.effect_params ->> 'trigger' = 'next_draw'
               and sr.resolved_at is not null
               and not src.negated
               and src.cast_inputs ->> 'consumed_by_round' is null
               and src.cast_inputs ->> 'consumed_by_draw' is null
               and (sae.is_undispellable
                    or not exists (
                      select 1 from public.spell_casts dc
                       where dc.effect_kind = 'dispel'
                         and dc.effect_params ->> 'ended_effect_id' = sae.id::text
                         and not dc.negated))
               and sae.ended_in_round_id is null
             order by sae.created_at, sae.id
             limit 1
               for update of src
            """, s.Connection, s.Transaction);
        cmd.Parameters.AddWithValue("player", player);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new LiveDrawMark(r.GetString(0), r.GetGuid(1)) : null;
    }

    /// <summary>Reads a player's <c>held</c> and <c>pending_swap</c> slots in one query.</summary>
    public static async Task<PlayerHandState> PlayerHand(StoreSession s, string player, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select id, location
              from public.spell_deck_instances
             where held_by_player = @player and location in ('held', 'pending_swap')
            """, s.Connection, s.Transaction);
        cmd.Parameters.AddWithValue("player", player);
        Guid? held = null;
        var hasPending = false;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var loc = r.GetString(1);
            if (loc == "held" && held is null) held = r.GetGuid(0);
            else if (loc == "pending_swap") hasPending = true;
        }
        return new PlayerHandState(held, hasPending);
    }

    /// <summary>First free hand slot (<c>held</c>, <c>pending_swap</c>, or null for a full hand).</summary>
    public static async Task<string?> FreeHandSlot(StoreSession s, string player, CancellationToken ct) =>
        (await PlayerHand(s, player, ct)).FreeSlot;
}
