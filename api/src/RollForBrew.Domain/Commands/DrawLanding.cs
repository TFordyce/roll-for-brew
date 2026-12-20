using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Commands;

/// <summary>Outcome of evaluating a Marked for Brew (<c>next_crit</c>) redirect.</summary>
public sealed record CritRedirectResult(string Recipient, IReadOnlyList<Write> Writes);

/// <summary>Outcome of landing a claimed deck instance (with optional Stale Biscuit redirect).</summary>
public sealed record LandCardResult(bool NeedsSwapDecision, IReadOnlyList<Write> Writes);

/// <summary>Outcome of planning an admin spell card allocation with its dumb persistence writes.</summary>
public sealed record AllocationDecision(
    Guid InstanceId,
    string RecipientPlayerId,
    string? DrawRedirectOutcome,
    bool IsTestCopy,
    IReadOnlyList<Write> Writes);

/// <summary>
/// Pure Draw Redirect and card landing decisions unifying <c>DrawEndpoints</c>,
/// <c>RollSubmission.Proxy</c>, and <c>AdminEndpoints.Allocate</c> (<see cref="CardAllocation"/>).
/// Emits only dumb typed <see cref="Write"/>s (<see cref="InsertPendingSpellDraw"/>,
/// <see cref="LandCardInstance"/>, <see cref="InsertTestCardInstance"/>, <see cref="RecordSpellDraw"/>,
/// <see cref="ConsumeDrawRedirectMark"/>, <see cref="ReturnCardToDeck"/>).
/// </summary>
public static class DrawLanding
{
    private static readonly IReadOnlyList<RoomEvent> Changed = [new RoomEvent("room-changed", [])];

    public static void RequireTrigger(string? trigger)
    {
        if (trigger is not ("nat1" or "nat20"))
            throw Refusals.InvalidDrawTrigger.Exception($"invalid trigger {trigger}");
    }

    /// <summary>
    /// Evaluates Marked for Brew (<c>next_crit</c>) for <paramref name="player"/>'s crit in
    /// <paramref name="roundId"/>. A retry of a crit already handled returns the same recipient with
    /// no writes. Otherwise the player's oldest live <c>next_crit</c> mark cast in an earlier round
    /// diverts the draw to its beneficiary — or fizzles (spending the mark) if the beneficiary
    /// already has a Pending Spell Draw for this round.
    /// </summary>
    public static CritRedirectResult ResolveCritRedirect(RoundSnapshot s, Guid roundId, string player)
    {
        if (s.Rounds.FirstOrDefault(r => r.Id == roundId) is not { } round)
            return new CritRedirectResult(player, []);

        var roundIdText = roundId.ToString();
        var handled = s.SpellCasts.FirstOrDefault(c =>
            c.EffectKind == "draw_redirect"
            && c.TargetPlayerId == player
            && c.CastInputs.Text("consumed_by_round") == roundIdText
            && c.CastInputs.Int("consumed_at_layer") == round.CurrentLayer
            && c.CastInputs.Int("consumed_in_generation") == round.ReplayGeneration);
        if (handled is not null)
        {
            var prevRecipient = handled.CastInputs.Text("draw_redirect_outcome") == "redirected"
                ? handled.CasterId
                : player;
            return new CritRedirectResult(prevRecipient, []);
        }

        var rounds = s.Rounds.ToDictionary(r => r.Id);
        var casts = s.SpellCasts.ToDictionary(c => c.Id);
        var mark = ActiveEffects.AsOf(s, round.RoomId, roundId)
            .Where(e => e.TargetPlayerId == player
                && e.EffectKind == EffectKind.DrawRedirect.ToWire()
                && e.EffectParams.Text("trigger") == "next_crit"
                && casts.TryGetValue(e.SourceCastId, out var src)
                && rounds.TryGetValue(src.RoundId, out var sr)
                && sr.StartedAt < round.StartedAt)
            .Select(e => new LiveDrawMark(e.CasterId, e.SourceCastId))
            .FirstOrDefault();

        if (mark is null)
            return new CritRedirectResult(player, []);

        var fizzled = s.PendingDraws.Any(d => d.RoundId == roundId && d.PlayerId == mark.BeneficiaryId);
        var outcome = fizzled ? "fizzled" : "redirected";
        var recipient = fizzled ? player : mark.BeneficiaryId;
        var consume = new ConsumeDrawRedirectMark(
            mark.SourceCastId,
            outcome,
            ConsumedByRound: roundId,
            ConsumedAtLayer: round.CurrentLayer,
            ConsumedInGeneration: round.ReplayGeneration);
        return new CritRedirectResult(recipient, [consume]);
    }

    /// <summary>Records a crit's Pending Spell Draw for whoever <see cref="ResolveCritRedirect"/> names.</summary>
    public static Decision<string> RecordCritDraw(RoundSnapshot s, Guid roundId, string player, string trigger)
    {
        RequireTrigger(trigger);
        var crit = ResolveCritRedirect(s, roundId, player);
        IReadOnlyList<Write> writes = [.. crit.Writes, new InsertPendingSpellDraw(roundId, crit.Recipient, trigger)];
        return new Decision<string>(writes, Changed, crit.Recipient);
    }

    /// <summary>
    /// Places a claimed deck instance. A live Stale Biscuit (<c>next_draw</c>) mark on the drawer
    /// sends the card to the beneficiary's free hand slot (never a nat-1 forced swap) and spends
    /// the mark; if the beneficiary's hand is full the redirect fizzles and the drawer keeps it.
    /// Otherwise the drawer holds it, forces a swap on <c>nat1</c> if already holding a card, or
    /// parks it in <c>pending_swap</c> on <c>nat20</c>.
    /// </summary>
    public static LandCardResult LandDrawnCard(
        string player,
        Guid? instanceId,
        string trigger,
        LiveDrawMark? mark,
        string? beneficiaryFreeSlot,
        Guid? drawerHeldInstanceId,
        Func<Guid>? newId = null)
    {
        if (instanceId is not { } instance)
            return new LandCardResult(false, []);

        var drawId = (newId ?? Guid.NewGuid)();
        var writes = new List<Write>();

        if (mark is not null && beneficiaryFreeSlot is { } freeSlot)
        {
            writes.Add(new LandCardInstance(instance, freeSlot, mark.BeneficiaryId));
            writes.Add(new RecordSpellDraw(drawId, mark.BeneficiaryId, instance, trigger));
            writes.Add(new ConsumeDrawRedirectMark(mark.SourceCastId, "redirected", ConsumedByDraw: drawId));
            return new LandCardResult(false, writes);
        }

        var needsSwap = false;
        if (drawerHeldInstanceId is { } oldHeld && trigger == "nat1")
        {
            writes.Add(new ReturnCardToDeck(oldHeld));
            writes.Add(new LandCardInstance(instance, "held", player));
        }
        else
        {
            var slot = drawerHeldInstanceId is not null ? "pending_swap" : "held";
            writes.Add(new LandCardInstance(instance, slot, player));
            needsSwap = drawerHeldInstanceId is not null;
        }
        writes.Add(new RecordSpellDraw(drawId, player, instance, trigger));

        if (mark is not null)
            writes.Add(new ConsumeDrawRedirectMark(mark.SourceCastId, "fizzled", ConsumedByDraw: drawId));

        return new LandCardResult(needsSwap, writes);
    }

    /// <summary>
    /// Runs <see cref="CardAllocation.Decide"/> and translates the resulting plan into the same
    /// dumb <see cref="Write"/>s (<see cref="InsertTestCardInstance"/> / <see cref="LandCardInstance"/>,
    /// <see cref="RecordSpellDraw"/>, and optional <see cref="ConsumeDrawRedirectMark"/>).
    /// </summary>
    public static AllocationDecision PlanAllocation(
        AllocationFacts facts, Guid cardId, string targetId, string? markChoice, Func<Guid>? newId = null)
    {
        var mint = newId ?? Guid.NewGuid;
        var plan = CardAllocation.Decide(facts, targetId, markChoice);
        var landedId = plan.TestCopy ? mint() : plan.InstanceId;
        var drawId = mint();

        var writes = new List<Write>
        {
            plan.TestCopy
                ? new InsertTestCardInstance(landedId, cardId, plan.Slot, plan.Recipient)
                : new LandCardInstance(landedId, plan.Slot, plan.Recipient),
            new RecordSpellDraw(drawId, plan.Recipient, landedId, "admin_allocation"),
        };
        if (plan.SpendMark is { } cast)
            writes.Add(new ConsumeDrawRedirectMark(cast, plan.Outcome!, ConsumedByDraw: drawId));

        return new AllocationDecision(landedId, plan.Recipient, plan.Outcome, plan.TestCopy, writes);
    }
}
