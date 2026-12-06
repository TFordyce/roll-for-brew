using System.Text.Json;
using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Resolver;

public abstract record Write;

public sealed record InsertSpellCast(SpellCastRow Row) : Write;
public sealed record UpdateCastFlags(CastFlags Flags) : Write;
public sealed record SetRoomPlayerModifier(Guid RoomId, string PlayerId, int Value) : Write;
public sealed record SetRoundTraceAndSummary(Guid RoundId, string TraceJson, string SummaryJson) : Write;
public sealed record SetRoundResolution(Guid RoundId, string? BrewerId, int CupsMade, int BrewerModifierGain, DateTimeOffset ResolvedAt) : Write;
public sealed record IncrementRoomPlayerModifier(Guid RoomId, string PlayerId, int Delta) : Write;
public sealed record MoveHeistCard(Guid CastId, Guid InstanceId, string Location, string ThiefPlayerId, string VictimPlayerId) : Write;
public sealed record TransferEarlTitle(Guid RoundId, Guid FromEffectId, Guid ToEffectId, string FromPlayerId, string ToPlayerId, Guid CastId) : Write;
public sealed record SetBrewerSource(Guid RoundId, string Source, Guid? CastId) : Write;
public sealed record RecordPendingReplay(Guid RoundId, Guid RoomId, string CasterId) : Write;
public sealed record AdvanceTieLayer(Guid RoundId, IReadOnlyList<string> TiedPlayerIds) : Write;
public sealed record EndEarlTitles(Guid RoundId, IReadOnlyList<Guid> EffectIds) : Write;
public sealed record SetRollValue(Guid RoundId, int Layer, string PlayerId, int Value) : Write;
public sealed record SetCastRollTransform(Guid CastId, string RollTransformJson) : Write;

/// <summary>A still-SQL write, run in order with the rest (ADR 0012: bridges are data). A null
/// argument goes as an untyped SQL null; a <see cref="System.Text.Json.JsonElement"/> as jsonb.</summary>
public sealed record Bridge(string Function, params object?[] Args) : Write;

// Round lifecycle (#550). One statement each in WritePersister.
public sealed record InsertRoundParticipant(Guid RoundId, string PlayerId) : Write;
public sealed record DeleteRoundParticipant(Guid RoundId, string PlayerId) : Write;
public sealed record CloseRound(Guid RoundId) : Write;
public sealed record CancelRound(Guid RoundId) : Write;
public sealed record ExcludeParticipant(Guid RoundId, string PlayerId, int Layer) : Write;
/// <summary>The caster kept the round: stamps <c>scrapped = false</c> on the replay cast so a re-resolve never re-asks.</summary>
public sealed record MarkReplayKept(Guid RoundId) : Write;
public sealed record ClearPendingReplay(Guid RoundId) : Write;

// Roll submission (#551). One statement each in WritePersister.
public sealed record InsertRoll(
    Guid RoundId, string PlayerId, int Layer, int Value, string InputMode, int ModifierSnapshot,
    int? DiscardedValue = null, bool EnteredByAdmin = false) : Write;
public sealed record EnsureRoomPlayer(Guid RoomId, string PlayerId) : Write;
/// <summary>A nat 1 / nat 20 draw for a Proxy Roll: goes to the crit-redirect recipient, and nothing is recorded when a redirect fizzles.</summary>
public sealed record RecordCritDraw(Guid RoundId, string PlayerId, string Trigger) : Write;

// Casting (#555). One statement each in WritePersister.
/// <summary>A cast or dispel spends the card: its instance goes back to the deck.</summary>
public sealed record ReturnCardToDeck(Guid InstanceId) : Write;
/// <summary>Wild Brew Surge's branch 1 and Kettle Crash: every room player's stored modifier goes to 0.</summary>
public sealed record ResetRoomModifiers(Guid RoomId) : Write;
/// <summary>An active-effect row: the declared-number sentinel, or what <see cref="Commands.ActiveEffectPersistence"/>
/// records for a persistent effect (record_active_effect_if_persistent, ported at #672).</summary>
public sealed record InsertActiveEffect(
    Guid RoomId, string TargetPlayerId, string CasterId, Guid SourceCastId, Guid CardId,
    string EffectKind, string EffectParamsJson, int? RoundsRemaining, bool IsUndispellable = false) : Write;
/// <summary>Merges <paramref name="PatchJson"/> into <c>cast_inputs</c> on every row of one cast.</summary>
public sealed record MergeCastInputs(Guid RoundId, Guid CardInstanceId, string CasterId, string PatchJson) : Write;
/// <summary>A deferred target is named: the cast stops waiting on it.</summary>
public sealed record SetCastTarget(Guid CastId, string TargetPlayerId) : Write;

// Spell dice, Revolt Pick, Courage Token (#556). One statement each in WritePersister.
/// <summary>A Pending Spell Die is rolled or entered: its raw, unsigned total lands in <c>cast_inputs.dice_roll</c>.</summary>
public sealed record SetCastDiceRoll(Guid CastId, int DiceRoll) : Write;
/// <summary>The Tea Party Revolt pick fills every outstanding Revolt cast and stamps who picked.</summary>
public sealed record PickRevoltTarget(IReadOnlyList<Guid> CastIds, string TargetPlayerId, string PickedBy) : Write;

// Reaction Window lifecycle (#558). One statement each in WritePersister.
/// <summary>Pass rows for one poll round, with why: the player's own pass, or an auto-pass (vote, timeout).</summary>
public sealed record InsertReactionPasses(Guid WindowId, int PollRound, IReadOnlyList<string> PlayerIds, string Reason) : Write;
/// <summary>A Skip vote in one poll round.</summary>
public sealed record InsertSkipVote(Guid WindowId, int PollRound, string PlayerId) : Write;
/// <summary>close_reaction_window: the window closes now.</summary>
public sealed record CloseReactionWindow(Guid WindowId) : Write;
/// <summary>open_reaction_window's insert (#664): a new open window for the Layer. At Layer 0 it also attaches the
/// round's targeted, unattached, unnegated pre-roll <c>forced_reroll</c> and <c>roll_pair_transform</c> casts, so the
/// window's resolution applies them. Whether it closes at once is decided on the reloaded snapshot.</summary>
public sealed record OpenReactionWindow(Guid RoundId, int Layer) : Write;
/// <summary>attach_pre_roll_forced_reroll_casts (#664): a deferred forced reroll named while the Layer-0 window is open
/// joins that window.</summary>
public sealed record AttachPreRollForcedRerolls(Guid RoundId, Guid WindowId) : Write;
/// <summary>A chaining bump: a new poll round, with its clock restarted.</summary>
public sealed record BumpReactionPoll(Guid WindowId) : Write;

// Reaction casts and the card swap (#559). One statement each in WritePersister.
/// <summary>A counter's provisional negation of its target cast; resolve_round Phase 1 recomputes it.</summary>
public sealed record MarkCastNegated(Guid CastId) : Write;
/// <summary>A redirect's provisional pointer on the cast it redirects.</summary>
public sealed record SetCastRedirectedTo(Guid CastId, Guid RedirectCastId) : Write;
/// <summary>Keep-or-swap, keeping the new card: the pending instance becomes the held one.</summary>
public sealed record HoldPendingCard(Guid InstanceId) : Write;

// Stall recovery (#561). One statement in WritePersister.
/// <summary>resolve_stalled_pending_forced_reroll_casts / resolve_stalled_revolt_picks: each held
/// cast is negated and stamped <c>cast_inputs.{Flag} = true</c>; a deferred target also stops
/// pending (<paramref name="ClearTargetPending"/>).</summary>
public sealed record AbandonHeldCasts(IReadOnlyList<Guid> CastIds, string Flag, bool ClearTargetPending) : Write;

// Brewmageddon's compelled casts (#672). One statement each in WritePersister.
/// <summary>_fix_compelled_set's update: every unnegated Brewmageddon cast of the round records who owes which card.</summary>
public sealed record SetCompelledSet(Guid RoundId, string CompelledJson) : Write;
/// <summary>_forfeit_compelled_card: the owed card goes back to the deck while the player still holds it, and a
/// <c>forfeit</c> row answers the compulsion.</summary>
public sealed record ForfeitCompelledCard(Guid RoundId, string PlayerId, Guid InstanceId, string? CastingTime, Guid CompelledBy, string Reason) : Write;

// Round Replay scrap (_rr_scrap_round, #672). One statement each in WritePersister, in the order SQL ran them.
/// <summary>Appends the generation's Recap payload (rolls, Layer participants, Trace, Summary) to <c>scrapped_generations</c>.</summary>
public sealed record AppendScrappedGeneration(Guid RoundId) : Write;
/// <summary>_rr_mark_replay_cast_scrapped: stamps <c>scrapped = true</c> on the round's Time for Brew cast.</summary>
public sealed record MarkReplayScrapped(Guid RoundId) : Write;
/// <summary>A Tea Heist the scrapped attempt carried out goes back to the victim's free slot, or to the deck, while the thief still holds it.</summary>
public sealed record ReturnHeistedCard(Guid InstanceId, string ThiefPlayerId, string Slot, string? VictimPlayerId) : Write;
/// <summary>Every effect the scrapped attempt ended is live again.</summary>
public sealed record UnendEffects(Guid RoundId) : Write;
/// <summary>Every Cast Log row of the round but the Time for Brew cast goes (and their active effects cascade).</summary>
public sealed record DeleteScrappedCasts(Guid RoundId) : Write;
/// <summary>The kept Time for Brew cast stops pointing at the window about to go.</summary>
public sealed record DetachReplayCastWindow(Guid RoundId) : Write;
/// <summary>Every roll goes but the Layer-0 rolls of <paramref name="FrozenRollers"/>.</summary>
public sealed record DeleteScrappedRolls(Guid RoundId, IReadOnlyList<string> FrozenRollers) : Write;
public sealed record DeleteRoundLayerParticipants(Guid RoundId) : Write;
public sealed record DeleteReactionWindows(Guid RoundId) : Write;
public sealed record DeleteBrewRatings(Guid RoundId) : Write;
/// <summary>Back to a freshly closed round of the next generation, awaiting Layer-0 rolls.</summary>
public sealed record ResetRoundForReplay(Guid RoundId, IReadOnlyList<string> FrozenRollers) : Write;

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

        var flags = resolution.Derived.CastFlags.ToDictionary(f => f.CastId);
        var effects = s.ActiveEffects.ToList();
        if (resolution.EarlTransfer is { } transfer
            && !effects.Any(e => e.SourceCastId == transfer.CastId && e.EffectKind == "brewer_immunity")
            && effects.FirstOrDefault(e => e.Id == transfer.ActiveEffectId) is { } old)
        {
            effects.Add(old with
            {
                Id = Ids.Deterministic($"rfb-earl-title:{transfer.CastId}:{transfer.ToPlayerId}"),
                TargetPlayerId = transfer.ToPlayerId,
                CasterId = transfer.ToPlayerId,
                SourceCastId = transfer.CastId,
                EffectParams = JsonSerializer.SerializeToElement(new { mode = "earl", persist = true }),
                RoundsRemaining = null,
                CreatedAt = s.DbNow,
                IsUndispellable = false,
                EndedInRoundId = null,
            });
        }

        var after = s with
        {
            ActiveEffects = effects,
            SpellCasts = [.. s.SpellCasts.Select(c => flags.TryGetValue(c.Id, out var f) ? c with { Negated = f.Negated } : c)],
        };

        static bool IsEarl(ActiveEffectRow e) => e.EffectKind == "brewer_immunity" && ActiveEffects.Param(e.EffectParams, "mode") == "earl";
        if (ActiveEffects.AsOf(after, round.RoomId, round.Id).FirstOrDefault(IsEarl) is not { } earl) return [];

        var ended = effects
            .Where(e => e.RoomId == round.RoomId && IsEarl(e) && e.EndedInRoundId is null && e.Id != earl.Id)
            .Where(e => e.CreatedAt < earl.CreatedAt || (e.CreatedAt == earl.CreatedAt && Jb.UuidOrder.Compare(e.Id, earl.Id) < 0))
            .Select(e => e.Id).ToList();
        return ended.Count > 0 ? [new EndEarlTitles(round.Id, ended)] : [];
    }
}
