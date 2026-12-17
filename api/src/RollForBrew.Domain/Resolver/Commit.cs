using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Resolver;

public static class Committer
{
    public static IReadOnlyList<Write> Commit(Resolution resolution)
    {
        var d = resolution.Derived;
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

        return writes;
    }

    /// <summary>One Earl (_rr_apply_earl_title): the open title rows older than the Earl this
    /// resolution leaves, so a later dispel of the new Earl can't hand the title back. Read
    /// as of the casts' final flags and any transfer, since either can change who that is.</summary>
    public static IReadOnlyList<Write> EndOlderEarlTitles(RoundSnapshot s, RoundRow round, Resolution resolution)
    {
        // A plain tie commits no title; a roll-off and a Tea Maker do (_rr_apply_earl_title).
        if (resolution.Outcome == "tie") return [];

        var previewWrites = new List<Write>(resolution.Derived.CastFlags.Select(f => (Write)new UpdateCastFlags(f)));
        if (resolution.EarlTransfer is { } transfer)
            previewWrites.Add(new TransferEarlTitle(round.Id, transfer.ActiveEffectId,
                Ids.Deterministic($"rfb-earl-title:{transfer.CastId}:{transfer.ToPlayerId}"),
                transfer.FromPlayerId, transfer.ToPlayerId, transfer.CastId));

        var after = SnapshotPatcher.Apply(s, previewWrites);
        if (ActiveEffects.AsOf(after, round.RoomId, round.Id).FirstOrDefault(ActiveEffects.IsEarl) is not { } earl) return [];

        var ended = after.ActiveEffects
            .Where(e => e.RoomId == round.RoomId && ActiveEffects.IsEarl(e) && e.EndedInRoundId is null && e.Id != earl.Id)
            .Where(e => ActiveEffects.IsNewer(earl, e))
            .Select(e => e.Id).ToList();
        return ended.Count > 0 ? [new EndEarlTitles(round.Id, ended)] : [];
    }
}
