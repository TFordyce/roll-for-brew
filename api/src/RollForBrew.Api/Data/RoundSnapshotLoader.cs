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

    private const string Sql = """
        with room_rounds as (select id from public.rounds where room_id = @room),
        participants as (
          select player_id from public.round_participants where round_id in (select id from room_rounds)
          union select player_id from public.room_players where room_id = @room and @viewer is not null
          union select @viewer where @viewer is not null
        ),
        eff as (
          select e.* from public.spell_active_effects e
           where e.room_id = @room
              or (e.target_player_id in (select player_id from participants)
                  and (e.rounds_remaining is not null
                       or e.effect_params ->> 'participated_rounds_after_cast' is not null
                       or e.effect_params ->> 'participated_rounds_from_cast' is not null))
        ),
        casts as (
          select c.* from public.spell_casts c
           where c.round_id in (select id from room_rounds)
              or c.id in (select source_cast_id from eff)
              or (c.effect_kind = 'dispel' and c.effect_params ->> 'ended_effect_id' in (select id::text from eff))
              or c.cast_inputs ->> 'courage_token_cast_id' in (select source_cast_id::text from eff)
              or c.id in (select r.brewer_source_cast_id from public.rounds r
                           where r.id in (select rp.round_id from public.round_participants rp
                                           where rp.player_id in (select player_id from participants)))
        ),
        rnds as (
          -- Not the Trace or Summary: a player's whole history comes through here, and no rule reads them.
          select r.id, r.room_id, r.started_by, r.status, r.started_at, r.resolved_at, r.closed_at, r.brewer_id,
                 r.cups_made, r.current_layer, r.brewer_modifier_gain, r.replay_generation, r.replay_frozen_rollers,
                 r.brewer_source, r.brewer_source_cast_id, r.scrapped_generations
            from public.rounds r
           where r.room_id = @room
              or r.id in (select round_id from public.round_participants where player_id in (select player_id from participants))
              or r.id in (select round_id from casts)
        ),
        rms as (
          select rm.* from public.rooms rm
           where rm.id = @room or rm.id in (select room_id from rnds) or rm.id in (select room_id from eff)
        )
        select jsonb_build_object(
          'room_id', @room,
          'db_now', now(),
          'rooms', (select coalesce(jsonb_agg(to_jsonb(t) order by t.id), '[]') from rms t),
          'rounds', (select coalesce(jsonb_agg(to_jsonb(t) order by t.started_at, t.id), '[]') from rnds t),
          'round_participants', (select coalesce(jsonb_agg(to_jsonb(t) order by t.round_id, t.player_id), '[]')
              from public.round_participants t
             where t.round_id in (select id from room_rounds)
                or (t.round_id in (select id from rnds) and t.player_id in (select player_id from participants))),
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
              from public.spell_deck_instances t where t.location = 'in_deck')
        )::text
        """;
}
