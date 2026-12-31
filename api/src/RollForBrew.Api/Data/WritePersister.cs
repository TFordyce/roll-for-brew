using Npgsql;
using NpgsqlTypes;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Api.Data;

/// <summary>The dumb persister (ADR 0010): one statement per <see cref="Write"/> case, no
/// rules and no decisions.</summary>
public static class WritePersister
{
    public static Task Apply(StoreSession s, Write write, CancellationToken ct) => write switch
    {
        InsertSpellCast w => InsertCast(s, w.Row, ct),
        UpdateCastFlags w => Run(s, """
            update public.spell_casts
               set negated = @negated, redirected_to_cast_id = @redirected, seized_by_cast_id = @seized,
                   copied_cast_id = @copied, target_player_id = @target, target_role = @role, target_pending = @pending,
                   cast_inputs = case when @kept then coalesce(cast_inputs, '{}'::jsonb) || '{"seized_kept": true}'::jsonb else cast_inputs end
             where id = @id
            """, ct, ("id", w.Flags.CastId), ("negated", w.Flags.Negated), ("redirected", w.Flags.RedirectedToCastId),
            ("seized", w.Flags.SeizedByCastId), ("copied", w.Flags.CopiedCastId), ("target", w.Flags.TargetPlayerId),
            ("role", w.Flags.TargetRole), ("pending", w.Flags.TargetPending), ("kept", w.Flags.SeizedKept)),
        SetRoomPlayerModifier w => Run(s,
            "update public.room_players set modifier = @value where room_id = @room and player_id = @player",
            ct, ("room", w.RoomId), ("player", w.PlayerId), ("value", w.Value)),
        SetRoundTraceAndSummary w => RunJson(s,
            "update public.rounds set resolution_trace = @trace, resolution_summary = @summary where id = @round",
            ct, [("trace", w.TraceJson), ("summary", w.SummaryJson)], ("round", w.RoundId)),
        SetRoundResolution w => Run(s, """
            update public.rounds
               set status = 'resolved', brewer_id = @brewer, cups_made = @cups, brewer_modifier_gain = @gain, resolved_at = @at
             where id = @round
            """, ct, ("round", w.RoundId), ("brewer", w.BrewerId), ("cups", w.CupsMade), ("gain", w.BrewerModifierGain), ("at", w.ResolvedAt)),
        IncrementRoomPlayerModifier w => Run(s,
            "update public.room_players set modifier = modifier + @delta where room_id = @room and player_id = @player",
            ct, ("room", w.RoomId), ("player", w.PlayerId), ("delta", w.Delta)),
        // Moves only while the victim still holds the card, and stamps the cast only if it moved.
        MoveHeistCard w => Run(s, """
            with moved as (
              update public.spell_deck_instances
                 set location = @location, held_by_player = @thief
               where id = @instance and location = 'held' and held_by_player = @victim
              returning id
            )
            update public.spell_casts
               set cast_inputs = cast_inputs || '{"heist_moved": true}'::jsonb
             where id = @cast and exists (select 1 from moved)
            """, ct, ("cast", w.CastId), ("instance", w.InstanceId), ("location", w.Location), ("thief", w.ThiefPlayerId), ("victim", w.VictimPlayerId)),
        // A new title row hanging off the override cast, so a Round Replay scrap removes it.
        TransferEarlTitle w => Run(s, """
            insert into public.spell_active_effects (
              id, room_id, target_player_id, caster_id, source_cast_id, card_id, effect_kind, effect_params, rounds_remaining
            )
            select @new_id, (select room_id from public.rounds where id = @round), @to, @to, @cast, old.card_id, 'brewer_immunity',
                   jsonb_build_object('mode', 'earl', 'persist', true, 'transferred_from_effect_id', old.id), null
              from public.spell_active_effects old
             where old.id = @old_id
               and not exists (
                 select 1 from public.spell_active_effects dup
                  where dup.source_cast_id = @cast and dup.effect_kind = 'brewer_immunity'
               )
            """, ct, ("new_id", w.ToEffectId), ("round", w.RoundId), ("to", w.ToPlayerId), ("cast", w.CastId), ("old_id", w.FromEffectId)),
        EndEarlTitles w => EndTitles(s, w, ct),
        SetBrewerSource w => Run(s,
            "update public.rounds set brewer_source = @source, brewer_source_cast_id = @cast where id = @round",
            ct, ("round", w.RoundId), ("source", w.Source), ("cast", w.CastId)),
        RecordPendingReplay w => Run(s, """
            insert into public.pending_round_replay (round_id, room_id, caster_id)
            values (@round, @room, @caster)
            on conflict (round_id) do nothing
            """, ct, ("round", w.RoundId), ("room", w.RoomId), ("caster", w.CasterId)),
        AdvanceTieLayer w => AdvanceTie(s, w, ct),
        ReplaceRoll w => Run(s,
            "update public.rolls set value = @value, discarded_value = @discarded where round_id = @round and layer = 0 and player_id = @player",
            ct, ("round", w.RoundId), ("player", w.PlayerId), ("value", w.Value), ("discarded", w.DiscardedValue)),
        RetargetActiveEffect w => Run(s,
            "update public.spell_active_effects set target_player_id = @target where id = @id",
            ct, ("id", w.EffectId), ("target", w.TargetPlayerId)),
        SetRollValue w => Run(s,
            "update public.rolls set value = @value where round_id = @round and layer = @layer and player_id = @player",
            ct, ("round", w.RoundId), ("layer", w.Layer), ("player", w.PlayerId), ("value", w.Value)),
        SetCastRollTransform w => RunJson(s,
            "update public.spell_casts set cast_inputs = coalesce(cast_inputs, '{}'::jsonb) || jsonb_build_object('roll_transform', @transform) where id = @cast",
            ct, [("transform", w.RollTransformJson)], ("cast", w.CastId)),
        // Round lifecycle (#550): the statements the SQL functions ran.
        InsertRoundParticipant w => Run(s,
            "insert into public.round_participants (round_id, player_id) values (@round, @player) on conflict (round_id, player_id) do nothing",
            ct, ("round", w.RoundId), ("player", w.PlayerId)),
        DeleteRoundParticipant w => Run(s,
            "delete from public.round_participants where round_id = @round and player_id = @player",
            ct, ("round", w.RoundId), ("player", w.PlayerId)),
        CloseRound w => Run(s, "update public.rounds set status = 'closed', closed_at = now() where id = @round", ct, ("round", w.RoundId)),
        CancelRound w => Run(s, "update public.rounds set status = 'cancelled' where id = @round and status in ('open', 'closed')", ct, ("round", w.RoundId)),
        ExcludeParticipant { Layer: 0 } w => Run(s,
            "update public.round_participants set excluded_at = now() where round_id = @round and player_id = @player and excluded_at is null",
            ct, ("round", w.RoundId), ("player", w.PlayerId)),
        ExcludeParticipant w => Run(s, """
            update public.round_layer_participants set excluded_at = now()
             where round_id = @round and layer = @layer and player_id = @player and excluded_at is null
            """, ct, ("round", w.RoundId), ("layer", w.Layer), ("player", w.PlayerId)),
        MarkReplayKept w => Run(s, """
            update public.spell_casts
               set cast_inputs = coalesce(cast_inputs, '{}'::jsonb) || '{"scrapped": false}'::jsonb
             where round_id = @round and effect_kind = 'round_replay'
            """, ct, ("round", w.RoundId)),
        ClearPendingReplay w => Run(s, "delete from public.pending_round_replay where round_id = @round", ct, ("round", w.RoundId)),
        // Roll submission (#551).
        InsertRoll w => Run(s, """
            insert into public.rolls (round_id, player_id, layer, value, input_mode, modifier_snapshot, discarded_value, entered_by_admin)
            values (@round, @player, @layer, @value, @mode, @modifier, @discarded, @admin)
            """, ct, ("round", w.RoundId), ("player", w.PlayerId), ("layer", w.Layer), ("value", w.Value), ("mode", w.InputMode),
            ("modifier", w.ModifierSnapshot), ("discarded", w.DiscardedValue), ("admin", w.EnteredByAdmin)),
        EnsureRoomPlayer w => Run(s,
            "insert into public.room_players (room_id, player_id) values (@room, @player) on conflict (room_id, player_id) do nothing",
            ct, ("room", w.RoomId), ("player", w.PlayerId)),
        // Draw Redirects & Card Landing.
        InsertPendingSpellDraw w => Run(s, """
            insert into public.pending_spell_draws (round_id, player_id, trigger)
            values (@round, @player, @trigger)
            on conflict (round_id, player_id) do nothing
            """, ct, ("round", w.RoundId), ("player", w.PlayerId), ("trigger", w.Trigger)),
        DeletePendingSpellDraw w => Run(s,
            "delete from public.pending_spell_draws where round_id = @round and player_id = @player",
            ct, ("round", w.RoundId), ("player", w.PlayerId)),
        LandCardInstance w => Run(s,
            "update public.spell_deck_instances set location = @location, held_by_player = @player where id = @id",
            ct, ("location", w.Location), ("player", w.HeldByPlayer), ("id", w.InstanceId)),
        InsertTestCardInstance w => Run(s, """
            insert into public.spell_deck_instances (id, card_id, location, held_by_player, is_test_copy)
            values (@id, @card, @location, @player, true)
            """, ct, ("id", w.InstanceId), ("card", w.CardId), ("location", w.Location), ("player", w.HeldByPlayer)),
        RecordSpellDraw w => Run(s, """
            insert into public.spell_draws (id, player_id, card_instance_id, trigger)
            values (@id, @player, @instance, @trigger)
            """, ct, ("id", w.DrawId), ("player", w.PlayerId), ("instance", w.CardInstanceId), ("trigger", w.Trigger)),
        ConsumeDrawRedirectMark { ConsumedByDraw: { } drawId } w => Run(s, """
            update public.spell_casts
               set cast_inputs = coalesce(cast_inputs, '{}'::jsonb)
                                 || jsonb_build_object('consumed_by_draw', @draw, 'draw_redirect_outcome', @outcome::text)
             where id = @cast
            """, ct, ("draw", drawId), ("outcome", w.Outcome), ("cast", w.SourceCastId)),
        ConsumeDrawRedirectMark w => Run(s, """
            update public.spell_casts
               set cast_inputs = coalesce(cast_inputs, '{}'::jsonb)
                                 || jsonb_build_object(
                                      'consumed_by_round', @round,
                                      'consumed_at_layer', @layer,
                                      'consumed_in_generation', @generation,
                                      'draw_redirect_outcome', @outcome::text
                                    )
             where id = @cast
            """, ct, ("round", w.ConsumedByRound), ("layer", w.ConsumedAtLayer), ("generation", w.ConsumedInGeneration),
            ("outcome", w.Outcome), ("cast", w.SourceCastId)),
        // Casting (#555).
        ReturnCardToDeck w => Run(s,
            // A test copy (#644) never goes back to the deck: it is parked at test_spent.
            "update public.spell_deck_instances set location = case when is_test_copy then 'test_spent' else 'in_deck' end, held_by_player = null where id = @instance",
            ct, ("instance", w.InstanceId)),
        InsertActiveEffect w => RunJson(s, """
            insert into public.spell_active_effects (
              room_id, target_player_id, caster_id, source_cast_id, card_id, effect_kind, effect_params, rounds_remaining,
              is_undispellable
            )
            values (@room, @target, @caster, @cast, @card, @kind, @params, @remaining, @undispellable)
            """, ct, [("params", w.EffectParamsJson)], ("room", w.RoomId), ("target", w.TargetPlayerId), ("caster", w.CasterId),
            ("cast", w.SourceCastId), ("card", w.CardId), ("kind", w.EffectKind), ("remaining", w.RoundsRemaining),
            ("undispellable", w.IsUndispellable)),
        MergeCastInputs w => RunJson(s, """
            update public.spell_casts
               set cast_inputs = coalesce(cast_inputs, '{}'::jsonb) || @patch
             where round_id = @round and card_instance_id = @instance and caster_id = @caster
            """, ct, [("patch", w.PatchJson)], ("round", w.RoundId), ("instance", w.CardInstanceId), ("caster", w.CasterId)),
        SetCastTarget w => Run(s,
            "update public.spell_casts set target_player_id = @target, target_pending = false where id = @cast",
            ct, ("cast", w.CastId), ("target", w.TargetPlayerId)),
        // Spell dice, Revolt Pick, Courage Token (#556).
        SetCastDiceRoll w => Run(s,
            "update public.spell_casts set cast_inputs = coalesce(cast_inputs, '{}'::jsonb) || jsonb_build_object('dice_roll', @roll) where id = @cast",
            ct, ("cast", w.CastId), ("roll", w.DiceRoll)),
        PickRevoltTarget w => PickRevolt(s, w, ct),
        // Reaction Window lifecycle (#558).
        InsertReactionPasses w => InsertPasses(s, w, ct),
        InsertSkipVote w => Run(s, """
            insert into public.spell_reaction_skip_votes (window_id, poll_round, player_id)
            values (@window, @poll, @player)
            on conflict (window_id, poll_round, player_id) do nothing
            """, ct, ("window", w.WindowId), ("poll", w.PollRound), ("player", w.PlayerId)),
        OpenReactionWindow w => Run(s,
            "insert into public.spell_reaction_windows (id, round_id, layer) values (@id, @round, @layer)",
            ct, ("id", w.WindowId), ("round", w.RoundId), ("layer", w.Layer)),
        AttachCastsToWindow w => AttachCasts(s, w, ct),
        CloseReactionWindow w => Run(s,
            "update public.spell_reaction_windows set status = 'closed', closed_at = now() where id = @window",
            ct, ("window", w.WindowId)),
        BumpReactionPoll w => Run(s,
            "update public.spell_reaction_windows set poll_round = poll_round + 1, poll_round_started_at = now() where id = @window",
            ct, ("window", w.WindowId)),
        // Reaction casts and the card swap (#559).
        MarkCastNegated w => Run(s, "update public.spell_casts set negated = true where id = @cast", ct, ("cast", w.CastId)),
        SetCastRedirectedTo w => Run(s,
            "update public.spell_casts set redirected_to_cast_id = @redirect where id = @cast",
            ct, ("cast", w.CastId), ("redirect", w.RedirectCastId)),
        HoldPendingCard w => Run(s,
            "update public.spell_deck_instances set location = 'held' where id = @instance", ct, ("instance", w.InstanceId)),
        // Stall recovery (#561).
        AbandonHeldCasts w => AbandonCasts(s, w, ct),
        // Brewmageddon's compelled casts (#672): the statements _fix_compelled_set and _forfeit_compelled_card ran.
        SetCompelledSet w => RunJson(s, """
            update public.spell_casts
               set cast_inputs = coalesce(cast_inputs, '{}'::jsonb) || @patch
             where round_id = @round and effect_kind = 'compel_cast' and not negated
            """, ct, [("patch", w.CompelledJson)], ("round", w.RoundId)),
        ForfeitCompelledCard w => Run(s, """
            with back as (
              update public.spell_deck_instances
                 set location = case when is_test_copy then 'test_spent' else 'in_deck' end, held_by_player = null
               where id = @instance and held_by_player = @player and location = 'held'
            )
            insert into public.spell_casts (
              id, round_id, caster_id, card_instance_id, target_player_id, effect_kind, effect_params, cast_inputs
            )
            values (
              @id, @round, @player, @instance, @player, 'forfeit', '{}'::jsonb,
              jsonb_build_object('compelled_by', @by, 'casting_time', @casting::text, 'reason', @reason::text)
            )
            """, ct, ("id", w.CastId), ("round", w.RoundId), ("player", w.PlayerId), ("instance", w.InstanceId), ("by", w.CompelledBy),
            ("casting", w.CastingTime), ("reason", w.Reason)),
        // Round Replay scrap (#672): the statements _rr_scrap_round ran, in its order.
        AppendScrappedGeneration w => Run(s, """
            update public.rounds r
               set scrapped_generations = r.scrapped_generations || jsonb_build_array(jsonb_build_object(
                     'generation', r.replay_generation,
                     'brewer_id', r.brewer_id,
                     'cups_made', r.cups_made,
                     'brewer_modifier_gain', r.brewer_modifier_gain,
                     'resolved_at', r.resolved_at,
                     'resolution_trace', coalesce(r.resolution_trace, '[]'::jsonb),
                     'players', r.resolution_summary,
                     'rolls', coalesce((
                       select jsonb_agg(jsonb_build_object(
                                'player_id', x.player_id, 'layer', x.layer, 'value', x.value,
                                'modifier_snapshot', x.modifier_snapshot,
                                'discarded_value', x.discarded_value,
                                'entered_by_admin', x.entered_by_admin)
                              order by x.layer, x.player_id)
                         from public.rolls x
                        where x.round_id = r.id
                     ), '[]'::jsonb),
                     'layer_participants', coalesce((
                       select jsonb_agg(jsonb_build_object('layer', rlp.layer, 'player_id', rlp.player_id)
                              order by rlp.layer, rlp.player_id)
                         from public.round_layer_participants rlp
                        where rlp.round_id = r.id
                     ), '[]'::jsonb)))
             where r.id = @round
            """, ct, ("round", w.RoundId)),
        MarkReplayScrapped w => Run(s, """
            update public.spell_casts
               set cast_inputs = coalesce(cast_inputs, '{}'::jsonb) || '{"scrapped": true}'::jsonb
             where round_id = @round and effect_kind = 'round_replay'
            """, ct, ("round", w.RoundId)),
        ReturnHeistedCard w => Run(s, """
            update public.spell_deck_instances
               set location = @slot, held_by_player = @victim
             where id = @instance and held_by_player = @thief and location in ('held', 'pending_swap')
            """, ct, ("instance", w.InstanceId), ("slot", w.Slot), ("victim", w.VictimPlayerId), ("thief", w.ThiefPlayerId)),
        UnendEffects w => Run(s,
            "update public.spell_active_effects set ended_in_round_id = null where ended_in_round_id = @round", ct, ("round", w.RoundId)),
        DeleteScrappedCasts w => Run(s,
            "delete from public.spell_casts where round_id = @round and effect_kind <> 'round_replay'", ct, ("round", w.RoundId)),
        DetachReplayCastWindow w => Run(s,
            "update public.spell_casts set reaction_window_id = null where round_id = @round and effect_kind = 'round_replay'",
            ct, ("round", w.RoundId)),
        DeleteScrappedRolls w => Run(s,
            "delete from public.rolls where round_id = @round and not (layer = 0 and player_id = any (@frozen))",
            ct, ("round", w.RoundId), ("frozen", w.FrozenRollers.ToArray())),
        DeleteRoundLayerParticipants w => Run(s,
            "delete from public.round_layer_participants where round_id = @round", ct, ("round", w.RoundId)),
        DeleteReactionWindows w => Run(s,
            "delete from public.spell_reaction_windows where round_id = @round", ct, ("round", w.RoundId)),
        DeleteBrewRatings w => Run(s, "delete from public.brew_ratings where round_id = @round", ct, ("round", w.RoundId)),
        ResetRoundForReplay w => Run(s, """
            update public.rounds
               set status = 'closed',
                   current_layer = 0,
                   brewer_id = null,
                   cups_made = null,
                   brewer_modifier_gain = 0,
                   brewer_source = null,
                   brewer_source_cast_id = null,
                   resolved_at = null,
                   resolution_trace = null,
                   resolution_summary = null,
                   replay_generation = replay_generation + 1,
                   replay_frozen_rollers = @frozen,
                   closed_at = now()
             where id = @round
            """, ct, ("round", w.RoundId), ("frozen", w.FrozenRollers.ToArray())),
        _ => throw new NotSupportedException($"no statement for write {write.GetType().Name}"),
    };

    public static async Task InsertCast(StoreSession session, SpellCastRow row, CancellationToken ct)
    {
        const string sql = """
            insert into public.spell_casts
              (id, round_id, caster_id, card_instance_id, target_player_id, target_pending, effect_kind,
               effect_params, parent_cast_id, cast_at, reaction_window_id, negated, target_role, cast_inputs,
               redirected_to_cast_id, seized_by_cast_id, copied_cast_id, generation, source_cast_id)
            values (@id, @round_id, @caster_id, @card_instance_id, @target_player_id, @target_pending, @effect_kind,
                    @effect_params, @parent_cast_id, @cast_at, @reaction_window_id, @negated, @target_role, @cast_inputs,
                    @redirected_to_cast_id, @seized_by_cast_id, @copied_cast_id, @generation, @source_cast_id)
            """;
        // seq stays identity-assigned: rows go in Commit order, so the resolver's seq order holds.
        await using var cmd = new NpgsqlCommand(sql, session.Connection, session.Transaction);
        cmd.Parameters.AddWithValue("id", row.Id);
        cmd.Parameters.AddWithValue("round_id", row.RoundId);
        cmd.Parameters.AddWithValue("caster_id", row.CasterId);
        cmd.Parameters.AddWithValue("card_instance_id", row.CardInstanceId);
        cmd.Parameters.AddWithValue("target_player_id", (object?)row.TargetPlayerId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("target_pending", row.TargetPending);
        cmd.Parameters.AddWithValue("effect_kind", (object?)row.EffectKind ?? DBNull.Value);
        cmd.Parameters.Add(new NpgsqlParameter("effect_params", NpgsqlDbType.Jsonb)
            { Value = row.EffectParams is { } ep ? ep.GetRawText() : DBNull.Value });
        cmd.Parameters.AddWithValue("parent_cast_id", (object?)row.ParentCastId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("cast_at", row.CastAt);
        cmd.Parameters.AddWithValue("reaction_window_id", (object?)row.ReactionWindowId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("negated", row.Negated);
        cmd.Parameters.AddWithValue("target_role", (object?)row.TargetRole ?? DBNull.Value);
        cmd.Parameters.Add(new NpgsqlParameter("cast_inputs", NpgsqlDbType.Jsonb)
            { Value = row.CastInputs is { } ci ? ci.GetRawText() : DBNull.Value });
        cmd.Parameters.AddWithValue("redirected_to_cast_id", (object?)row.RedirectedToCastId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("seized_by_cast_id", (object?)row.SeizedByCastId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("copied_cast_id", (object?)row.CopiedCastId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("generation", row.Generation);
        cmd.Parameters.AddWithValue("source_cast_id", (object?)row.SourceCastId ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task AttachCasts(StoreSession s, AttachCastsToWindow w, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "update public.spell_casts set reaction_window_id = @window where id = any(@ids)", s.Connection, s.Transaction);
        cmd.Parameters.AddWithValue("window", w.WindowId);
        cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = w.CastIds.ToArray() });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task EndTitles(StoreSession s, EndEarlTitles w, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "update public.spell_active_effects set ended_in_round_id = @round where id = any(@ids)", s.Connection, s.Transaction);
        cmd.Parameters.AddWithValue("round", w.RoundId);
        cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = w.EffectIds.ToArray() });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task PickRevolt(StoreSession s, PickRevoltTarget w, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            update public.spell_casts
               set target_player_id = @target,
                   cast_inputs = coalesce(cast_inputs, '{}'::jsonb) || jsonb_build_object('revolt_picked_by', @picked_by)
             where id = any(@ids)
            """, s.Connection, s.Transaction);
        cmd.Parameters.AddWithValue("target", w.TargetPlayerId);
        cmd.Parameters.AddWithValue("picked_by", w.PickedBy);
        cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = w.CastIds.ToArray() });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task AbandonCasts(StoreSession s, AbandonHeldCasts w, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            update public.spell_casts
               set negated = true,
                   target_pending = case when @clear then false else target_pending end,
                   cast_inputs = coalesce(cast_inputs, '{}'::jsonb) || jsonb_build_object(@flag::text, true)
             where id = any(@ids)
            """, s.Connection, s.Transaction);
        cmd.Parameters.AddWithValue("clear", w.ClearTargetPending);
        cmd.Parameters.AddWithValue("flag", w.Flag);
        cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = w.CastIds.ToArray() });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task InsertPasses(StoreSession s, InsertReactionPasses w, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            insert into public.spell_reaction_passes (window_id, poll_round, player_id, reason)
            select @window, @poll, unnest(@players), @reason
            on conflict (window_id, poll_round, player_id) do nothing
            """, s.Connection, s.Transaction);
        cmd.Parameters.AddWithValue("window", w.WindowId);
        cmd.Parameters.AddWithValue("poll", w.PollRound);
        cmd.Parameters.Add(new NpgsqlParameter("players", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = w.PlayerIds.ToArray() });
        cmd.Parameters.AddWithValue("reason", w.Reason);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task AdvanceTie(StoreSession s, AdvanceTieLayer w, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            with next as (
              update public.rounds set current_layer = current_layer + 1 where id = @round returning current_layer
            )
            insert into public.round_layer_participants (round_id, layer, player_id)
            select @round, next.current_layer, tied.player_id
              from next cross join unnest(@tied::text[]) as tied(player_id)
            on conflict do nothing
            """, s.Connection, s.Transaction);
        cmd.Parameters.AddWithValue("round", w.RoundId);
        cmd.Parameters.AddWithValue("tied", w.TiedPlayerIds.ToArray());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static Task Run(StoreSession s, string sql, CancellationToken ct, params (string Name, object? Value)[] args) =>
        RunJson(s, sql, ct, [], args);

    private static async Task RunJson(
        StoreSession s, string sql, CancellationToken ct, (string Name, string Json)[] json, params (string Name, object? Value)[] args)
    {
        await using var cmd = new NpgsqlCommand(sql, s.Connection, s.Transaction);
        foreach (var (name, value) in json)
            cmd.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Jsonb) { Value = value });
        foreach (var (name, value) in args)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
