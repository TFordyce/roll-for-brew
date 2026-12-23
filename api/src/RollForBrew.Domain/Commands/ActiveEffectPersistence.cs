using System.Text.Json;
using System.Text.Json.Nodes;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Commands;

/// <summary>
/// record_active_effect_if_persistent and _fan_out_table_placeholder_casts, ported at #672. Both
/// run inside a command's decision over the snapshot patched with any prior writes
/// (<see cref="SnapshotPatcher"/>).
/// </summary>
public static class ActiveEffectPersistence
{
    /// <summary>record_active_effect_if_persistent: the active-effect row a cast row leaves behind, or null.
    /// A card with no duration leaves none, except a ward (unbounded) and a <c>persist = true</c> effect of
    /// the kinds above. An incoming ward is suppressed by an earlier ward on the same target in this room
    /// whose domain and polarity sets both overlap it (spec section 7).</summary>
    public static InsertActiveEffect? Record(
        RoundSnapshot s, IEnumerable<Write> prior, Guid roomId, string casterId, string targetPlayerId,
        Guid cardId, string? effectKind, JsonElement? effectParams, Guid sourceCastId) =>
        Record(SnapshotPatcher.Apply(s, prior), roomId, casterId, targetPlayerId, cardId, effectKind, effectParams, sourceCastId);

    /// <summary>Overload operating directly on an already-patched snapshot (avoids O(N^2) replay inside loops).</summary>
    public static InsertActiveEffect? Record(
        RoundSnapshot current, Guid roomId, string casterId, string targetPlayerId,
        Guid cardId, string? effectKind, JsonElement? effectParams, Guid sourceCastId)
    {
        var duration = current.SpellCards.FirstOrDefault(c => c.Id == cardId)?.DurationRounds;
        if (duration is null && effectKind != EffectKind.Ward.ToWire()
            && !(EffectKinds.CanPersistWithoutDuration(effectKind) && effectParams.Flag("persist")))
            return null;

        if (effectKind == EffectKind.Ward.ToWire())
        {
            var source = current.SpellCasts.FirstOrDefault(c => c.Id == sourceCastId);
            var newRound = source?.RoundId;

            IEnumerable<ActiveEffectRow> candidates = current.ActiveEffects.Where(e => e.RoomId == roomId);
            // Carried Effects (#475): a duration ward cast in an earlier room still stands on this target.
            if (newRound is { } nr && current.Rounds.Any(r => r.Id == nr))
                candidates = candidates.Concat(ActiveEffects.AsOf(current, roomId, nr));

            var blocked = candidates.Any(e =>
                e.TargetPlayerId == targetPlayerId && e.EffectKind == EffectKind.Ward.ToWire()
                && WardRules.Overlaps(e.EffectParams, effectParams)
                && (current.SpellCasts.FirstOrDefault(c => c.Id == e.SourceCastId) is not { } wc
                    || source is null
                    || wc.RoundId != newRound
                    || wc.Seq < source.Seq));
            if (blocked) return null;
        }

        return new InsertActiveEffect(
            roomId, targetPlayerId, casterId, sourceCastId, cardId, effectKind!,
            effectParams is { } ep ? ep.GetRawText() : "null", duration, effectParams.Flag("undispellable"));
    }

    /// <summary>_fan_out_table_placeholder_casts: each TABLE or ALL_OTHER_PLAYERS placeholder of the round
    /// (of one card instance, when given) becomes one targeted row per round participant (all but the caster
    /// for ALL_OTHER_PLAYERS), each recorded as persistent when it is. A <c>dice_modifier</c> row rolls its
    /// dice now. The placeholder itself stays as it is, as in SQL. SQL took placeholders and participants in
    /// no stated order; this takes them by <c>seq</c> and by ordinal player id.</summary>
    public static IReadOnlyList<Write> FanOut(
        RoundSnapshot s, IEnumerable<Write> prior, Guid roundId, Guid? instance, IDieRoller dice, Func<Guid>? newId = null) =>
        FanOut(SnapshotPatcher.Begin(s).Apply(prior), roundId, instance, dice, newId);

    /// <summary>Incremental overload operating on an existing <see cref="SnapshotPatchState"/>
    /// so each fanned-out row and active effect updates the state without cloning on every iteration.</summary>
    public static IReadOnlyList<Write> FanOut(
        SnapshotPatchState state, Guid roundId, Guid? instance, IDieRoller dice, Func<Guid>? newId = null)
    {
        newId ??= Guid.NewGuid;
        var initial = state.Current;
        var round = initial.Rounds.First(r => r.Id == roundId);
        var participants = initial.RoundParticipants.Where(p => p.RoundId == roundId)
            .Select(p => p.PlayerId).Order(StringComparer.Ordinal).ToList();

        var writes = new List<Write>();
        var placeholders = initial.SpellCasts
            .Where(c => c.RoundId == roundId && c.TargetPending && c.TargetPlayerId is null
                && c.TargetRole is ("TABLE" or "ALL_OTHER_PLAYERS")
                && (instance is null || c.CardInstanceId == instance))
            .OrderBy(c => c.Seq).ToList();
        foreach (var ph in placeholders)
        {
            var cardId = initial.DeckInstances.FirstOrDefault(i => i.Id == ph.CardInstanceId)?.CardId ?? Guid.Empty;
            foreach (var player in participants)
            {
                if (ph.TargetRole == "ALL_OTHER_PLAYERS" && player == ph.CasterId) continue;
                JsonElement? inputs = ph.EffectKind == EffectKind.DiceModifier.ToWire()
                    ? DomainJson.ToElement(new JsonObject { ["dice_roll"] = DiceSpec.Parse(ph.EffectParams.Text("dice"), "_fan_out_table_placeholder_casts").Roll(dice) })
                    : null;
                var castWrite = new InsertSpellCast(new SpellCastRow(
                    newId(), roundId, ph.CasterId, ph.CardInstanceId, player, false, ph.EffectKind, ph.EffectParams,
                    null, initial.DbNow, null, false, 0, ph.TargetRole, inputs, null, null, null, 0, null));
                writes.Add(castWrite);
                state.Apply(castWrite);
                if (Record(state.Current, round.RoomId, ph.CasterId, player, cardId, ph.EffectKind, ph.EffectParams, ph.Id) is { } effect)
                {
                    writes.Add(effect);
                    state.Apply(effect);
                }
            }
        }
        return writes;
    }
}
