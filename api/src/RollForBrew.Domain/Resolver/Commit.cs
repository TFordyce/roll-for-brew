using RollForBrew.Domain.Protocols;

namespace RollForBrew.Domain.Resolver;

public static class Committer
{
    public static IReadOnlyList<Write> Commit(Resolution resolution)
    {
        var d = resolution.Derived;
        // Calami-Tea's d4 is rolled once, not again when the round resolves after a roll-off or a pick.
        var dice = d.SynthesizedCasts.Where(c => c.CastInputs.Flag("dice_tick")).Select(c => (Write)new InsertSpellCast(c));
        if (resolution.PendingPick is { } pick)
            return
            [
                .. dice,
                new MergeCastInputs(d.RoundId, pick.CardInstanceId, pick.CasterId, DomainJson.ToJson(new RevoltPickInputs(pick.PickerId, d.DbNow))),
            ];
        if (resolution.PendingRolloff is { } rolloff)
            return
            [
                .. dice,
                new MergeCastInputs(d.RoundId, rolloff.CardInstanceId, rolloff.CasterId,
                    DomainJson.ToJson(new TeaMakerRolloffInputs(rolloff.Layers))),
                new AdvanceTieLayer(d.RoundId, resolution.TiedPlayerIds!),
            ];

        var writes = new List<Write>();

        foreach (var row in d.SynthesizedCasts.OrderBy(c => c.Seq))
            writes.Add(new InsertSpellCast(row));
        foreach (var flags in d.CastFlags)
            writes.Add(new UpdateCastFlags(flags));
        foreach (var (player, value) in d.RoomPlayerModifiers.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            writes.Add(new SetRoomPlayerModifier(d.RoomId, player, value));

        if (resolution.Layer == 0)
            writes.Add(new SetRoundTraceAndSummary(
                d.RoundId,
                TraceJson.Pretty(TraceJson.ToNode(resolution.Trace)),
                TraceJson.Pretty(TraceJson.ToNode(resolution.Players ?? []))));

        if (resolution.EarlTransfer is { } earl && resolution.Outcome != "tie")
            writes.Add(new TransferEarlTitle(d.RoundId, earl.ActiveEffectId,
                Ids.Deterministic($"rfb-earl-title:{earl.CastId}:{earl.ToPlayerId}"),
                earl.FromPlayerId, earl.ToPlayerId, earl.CastId));

        if (resolution.Outcome == "brewer")
        {
            var gain = resolution.ModifierGain ?? resolution.CupsMade;
            writes.Add(new SetRoundResolution(d.RoundId, resolution.BrewerId, resolution.CupsMade, gain, d.DbNow));
            if (gain != 0 && resolution.BrewerId is not null)
                writes.Add(new IncrementRoomPlayerModifier(d.RoomId, resolution.BrewerId, gain));
            foreach (var move in d.HeistMoves)
                writes.Add(new MoveHeistCard(move.CastId, move.InstanceId, move.Location, move.ThiefPlayerId, move.VictimPlayerId));
            if (resolution.BrewerRecord is { } record)
                writes.Add(new SetBrewerSource(d.RoundId, record.Source, record.CastId));
            if (d.PendingReplayCaster is { } caster)
                writes.Add(new RecordPendingReplay(d.RoundId, d.RoomId, caster));
        }
        else if (resolution.TiedPlayerIds is { } tied)
        {
            writes.Add(new AdvanceTieLayer(d.RoundId, tied));
        }

        if (d.SupersededEarlEffectIds is { Count: > 0 } superseded)
            writes.Add(new EndEarlTitles(d.RoundId, superseded));

        return writes;
    }
}
