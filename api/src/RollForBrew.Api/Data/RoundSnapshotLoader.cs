using Npgsql;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Api.Data;

public static class RoundSnapshotLoader
{
    public static async Task<RoundSnapshot> Load(this StoreSession session, Guid roomId, CancellationToken ct = default) =>
        RoundSnapshot.Parse(await session.LoadJson(roomId, ct));

    /// <summary>The snapshot the room view reads (#665): the room's players and the viewer count as the room's
    /// players too, so their hands and the effects carried onto them load even before they declare. The
    /// viewer's reads (hand, badges, Courage Tokens) need them; every rule reads round participants only.</summary>
    public static async Task<RoundSnapshot> LoadForViewer(this StoreSession session, Guid roomId, string viewer, CancellationToken ct = default) =>
        RoundSnapshot.Parse(await session.LoadJson(roomId, ct, viewer));

    public static async Task<string> LoadJson(this StoreSession session, Guid roomId, CancellationToken ct = default, string? viewer = null)
    {
        await using var cmd = new NpgsqlCommand(Sql, session.Connection, session.Transaction);
        cmd.Parameters.Add(new NpgsqlParameter("room", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = roomId });
        cmd.Parameters.Add(new NpgsqlParameter("viewer", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)viewer ?? DBNull.Value });
        return (string)(await cmd.ExecuteScalarAsync(ct))!;
    }

    /// <summary>
    /// Single-round-trip snapshot loader (#617). Loads the target room in full plus only the bounded
    /// cross-room history that domain rules can reach.
    ///
    /// Cross-room inventory (all other rules — BaseModifier, SpellModifierDelta, LastDripTarget,
    /// EndOlderEarlTitles, RoundRecapPreview, RollExemptions, CastLogResolution, InvocationResolution,
    /// StallCheck — are strictly same-room):
    /// 1. Carried Effects &amp; Participation Clock (ActiveEffects.AsOf, RoomViewProjector.Project,
    ///    DrawRedirects.NextCritMark/LockNextDrawMark): cross-room spell_active_effects of the same
    ///    rooms.is_test kind targeting today's participants that are not negated, consumed, ended,
    ///    dispelled, spent, or expired before the room's earliest round (carried_candidates -&gt; player_clock
    ///    -&gt; carried_eff), plus their source/dispel/spend casts and only the resolved same-is_test rounds
    ///    needed to evaluate Elapsed() and firstAfter (clock_rounds).
    /// 2. Unpaid Brew Debts (Rules.BrewDebtDue, AdvanceRound.IsDebtRound, LayerReadiness.ExpectedRollers,
    ///    RoundLifecycle.Close, Evaluator.CheckAllRolled, Phase5TeaMaker): cross-room resolved brew_iou
    ///    rounds of the same rooms.is_test kind whose debtor is a participant of the room and whose debt
    ///    has not been paid by a brew_debt round outside this room (unpaid_iou), plus their source cast
    ///    and card instance.
    /// 3. Cross-room Draw Redirects consumed in this room (Phase6HeistsAndMarks): draw_redirect casts
    ///    stamped consumed_by_round for a round in this room, so the Round Recap emits their trace step.
    /// </summary>
    private const string Sql = """
        with target_room as (
          select id, is_test from public.rooms where id = @room
        ),
        room_rounds as (
          select id, started_at from public.rounds where room_id = @room
        ),
        room_bounds as (
          select min(started_at) as min_started, max(started_at) as max_started from room_rounds
        ),
        participants as (
          select player_id from public.round_participants where round_id in (select id from room_rounds)
          union select player_id from public.room_players where room_id = @room and @viewer is not null
          union select @viewer where @viewer is not null
        ),
        carried_candidates as (
          select e.id, e.source_cast_id, e.target_player_id, e.effect_kind, e.is_undispellable, e.ended_in_round_id,
                 e.rounds_remaining,
                 (e.effect_params ->> 'participated_rounds_from_cast')::integer as from_cast,
                 (e.effect_params ->> 'participated_rounds_after_cast')::integer as after_cast,
                 src_round.started_at as src_started_at
            from public.spell_active_effects e
            join public.rooms er on er.id = e.room_id
            join target_room tr on tr.is_test = er.is_test
            join public.spell_casts src on src.id = e.source_cast_id
            join public.rounds src_round on src_round.id = src.round_id
            cross join room_bounds rb
           where e.room_id <> @room
             and rb.max_started is not null
             and e.target_player_id in (select player_id from participants)
             and (e.rounds_remaining is not null
                  or e.effect_params ->> 'participated_rounds_after_cast' is not null
                  or e.effect_params ->> 'participated_rounds_from_cast' is not null)
             and src_round.started_at < rb.max_started
             and not src.negated
             and src.cast_inputs ->> 'consumed_by_round' is null
             and src.cast_inputs ->> 'consumed_by_draw' is null
        ),
        candidate_targets as (
          select target_player_id as player_id,
                 max(greatest(coalesce(rounds_remaining, 0), coalesce(from_cast, 0), coalesce(after_cast, 0))) as max_dur
            from carried_candidates
           group by target_player_id
        ),
        player_clock as (
          -- Top max_dur resolved same-is_test rounds before @room's earliest round per candidate target.
          -- Duration K has expired before @room iff the K-th newest resolved round is >= src_started_at (> for after_cast).
          select ct.player_id, top.started_at, top.rn
            from candidate_targets ct
            cross join target_room tr
            cross join room_bounds rb
            cross join lateral (
              select r.started_at, row_number() over (order by r.started_at desc) as rn
                from public.round_participants rp
                join public.rounds r on r.id = rp.round_id
                join public.rooms rm on rm.id = r.room_id
               where rp.player_id = ct.player_id
                 and rm.is_test = tr.is_test
                 and r.status = 'resolved'
                 and r.started_at < rb.min_started
               order by r.started_at desc
               limit ct.max_dur
            ) top
        ),
        carried_eff as (
          select cc.id, cc.target_player_id, cc.src_started_at
            from carried_candidates cc
            cross join room_bounds rb
           where (cc.rounds_remaining is null
                  or (cc.rounds_remaining > 0
                      and not exists (select 1 from player_clock pc
                                       where pc.player_id = cc.target_player_id
                                         and pc.rn = cc.rounds_remaining
                                         and pc.started_at >= cc.src_started_at)))
             and (cc.from_cast is null
                  or (cc.from_cast > 0
                      and not exists (select 1 from player_clock pc
                                       where pc.player_id = cc.target_player_id
                                         and pc.rn = cc.from_cast
                                         and pc.started_at >= cc.src_started_at)))
             and (cc.after_cast is null
                  or (cc.after_cast > 0
                      and not exists (select 1 from player_clock pc
                                       where pc.player_id = cc.target_player_id
                                         and pc.rn = cc.after_cast
                                         and pc.started_at > cc.src_started_at)))
             and (cc.ended_in_round_id is null
                  or not exists (select 1 from public.rounds ernd
                                  where ernd.id = cc.ended_in_round_id and ernd.started_at <= rb.min_started))
             and (cc.is_undispellable
                  or not exists (select 1 from public.spell_casts dc
                                   join public.rounds dr on dr.id = dc.round_id
                                  where dc.effect_kind = 'dispel'
                                    and dc.effect_params ->> 'ended_effect_id' = cc.id::text
                                    and not dc.negated
                                    and dr.started_at < rb.min_started))
             and (cc.effect_kind <> 'courage_token'
                  or not exists (select 1 from public.spell_casts sp
                                   join public.rounds spr on spr.id = sp.round_id
                                  where sp.cast_inputs ->> 'courage_token_cast_id' = cc.source_cast_id::text
                                    and not sp.negated
                                    and spr.started_at < rb.min_started))
        ),
        eff as (
          select e.* from public.spell_active_effects e where e.room_id = @room
          union
          select e.* from public.spell_active_effects e join carried_eff ce on ce.id = e.id
        ),
        unpaid_iou as (
          select r.id, r.brewer_source_cast_id
            from public.rounds r
            join public.rooms rm on rm.id = r.room_id
            join target_room tr on tr.is_test = rm.is_test
            join public.spell_casts c on c.id = r.brewer_source_cast_id
           where r.room_id <> @room
             and r.brewer_source = 'brew_iou'
             and r.status = 'resolved'
             and r.resolved_at is not null
             and c.caster_id in (select player_id from participants)
             and not exists (select 1 from public.rounds pay
                              where pay.brewer_source = 'brew_debt'
                                and pay.brewer_source_cast_id = r.brewer_source_cast_id
                                and pay.room_id <> @room)
        ),
        needed_cast_ids as (
          select c.id from public.spell_casts c join room_rounds rr on rr.id = c.round_id
          union select source_cast_id from eff
          union select c.id from public.spell_casts c
                 where c.effect_kind = 'dispel'
                   and c.effect_params ->> 'ended_effect_id' in (select id::text from eff where not is_undispellable)
          union select c.id from public.spell_casts c
                 where c.cast_inputs ->> 'courage_token_cast_id' in (select source_cast_id::text from eff where effect_kind = 'courage_token')
          union select brewer_source_cast_id from unpaid_iou
          union select c.id from public.spell_casts c
                 where c.effect_kind = 'draw_redirect'
                   and c.cast_inputs ->> 'consumed_by_round' in (select id::text from room_rounds)
        ),
        casts as (
          select c.* from public.spell_casts c join needed_cast_ids nc on nc.id = c.id
        ),
        clock_rounds as (
          select distinct rp.round_id
            from carried_eff ce
            cross join target_room tr
            cross join room_bounds rb
            join public.round_participants rp on rp.player_id = ce.target_player_id
            join public.rounds r on r.id = rp.round_id
            join public.rooms rm on rm.id = r.room_id
           where rm.is_test = tr.is_test
             and r.status = 'resolved'
             and r.started_at >= ce.src_started_at
             and r.started_at < rb.max_started
        ),
        needed_round_ids as (
          select id from room_rounds
          union select round_id from clock_rounds
          union select id from unpaid_iou
          union select round_id from casts
          union select ended_in_round_id from eff where ended_in_round_id is not null
        ),
        rnds as (
          -- Not the Trace or Summary: no rule reads them.
          select r.id, r.room_id, r.started_by, r.status, r.started_at, r.resolved_at, r.closed_at, r.brewer_id,
                 r.cups_made, r.current_layer, r.brewer_modifier_gain, r.replay_generation, r.replay_frozen_rollers,
                 r.brewer_source, r.brewer_source_cast_id, r.scrapped_generations
            from public.rounds r
            join needed_round_ids nr on nr.id = r.id
        ),
        needed_room_ids as (
          select @room as id
          union select room_id from rnds
          union select room_id from eff
        ),
        rms as (
          select rm.* from public.rooms rm join needed_room_ids nr on nr.id = rm.id
        )
        select jsonb_build_object(
          'room_id', @room,
          'db_now', now(),
          'rooms', (select coalesce(jsonb_agg(to_jsonb(t) order by t.id), '[]') from rms t),
          'rounds', (select coalesce(jsonb_agg(to_jsonb(t) order by t.started_at, t.id), '[]') from rnds t),
          'round_participants', (select coalesce(jsonb_agg(to_jsonb(t) order by t.round_id, t.player_id), '[]')
              from public.round_participants t
              join rnds r on r.id = t.round_id
             where r.room_id = @room
                or t.player_id in (select player_id from participants)),
          'round_layer_participants', (select coalesce(jsonb_agg(to_jsonb(t) order by t.round_id, t.layer, t.player_id), '[]')
              from public.round_layer_participants t where t.round_id in (select id from room_rounds)),
          'rolls', (select coalesce(jsonb_agg(to_jsonb(t) order by t.round_id, t.layer, t.player_id), '[]')
              from public.rolls t where t.round_id in (select id from room_rounds)),
          'spell_casts', (select coalesce(jsonb_agg(to_jsonb(t) order by t.seq), '[]') from casts t),
          'active_effects', (select coalesce(jsonb_agg(to_jsonb(t) order by t.created_at, t.id), '[]') from eff t),
          'deck_instances', (select coalesce(jsonb_agg(to_jsonb(t) order by t.id), '[]')
              from public.spell_deck_instances t
             where t.held_by_player in (select player_id from participants)
                or t.id in (select card_instance_id from casts)),
          'spell_cards', (select coalesce(jsonb_agg(to_jsonb(t) order by t.id), '[]') from public.spell_cards t),
          'spell_card_effects', (select coalesce(jsonb_agg(to_jsonb(t) order by t.id), '[]') from public.spell_card_effects t),
          'room_players', (select coalesce(jsonb_agg(to_jsonb(t) order by t.player_id), '[]')
              from public.room_players t where t.room_id = @room),
          'reaction_windows', (select coalesce(jsonb_agg(to_jsonb(t) order by t.round_id, t.layer, t.id), '[]')
              from public.spell_reaction_windows t where t.round_id in (select id from room_rounds)),
          'reaction_passes', (select coalesce(jsonb_agg(to_jsonb(t) order by t.window_id, t.poll_round, t.player_id), '[]')
              from public.spell_reaction_passes t
             where t.window_id in (select id from public.spell_reaction_windows where round_id in (select id from room_rounds))),
          'reaction_skip_votes', (select coalesce(jsonb_agg(to_jsonb(t) order by t.window_id, t.poll_round, t.player_id), '[]')
              from public.spell_reaction_skip_votes t
             where t.window_id in (select id from public.spell_reaction_windows where round_id in (select id from room_rounds))),
          'modifier_adjustments', (select coalesce(jsonb_agg(to_jsonb(t) order by t.created_at, t.id), '[]')
              from public.modifier_adjustments t where t.room_id = @room),
          'pending_round_replays', (select coalesce(jsonb_agg(to_jsonb(t) order by t.created_at, t.round_id), '[]')
              from public.pending_round_replay t where t.room_id = @room),
          'in_deck_card_ids', (select coalesce(jsonb_agg(distinct t.card_id), '[]')
              from public.spell_deck_instances t where t.location = 'in_deck'),
          'pending_spell_draws', (select coalesce(jsonb_agg(to_jsonb(t) order by t.round_id, t.player_id), '[]')
              from public.pending_spell_draws t where t.round_id in (select id from room_rounds))
        )::text
        """;
}
