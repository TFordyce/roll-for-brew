using System.Text.Json;
using System.Text.Json.Nodes;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Commands;

public sealed record ReactionCastRequest(string? TargetPlayerId = null, Guid? TargetCastId = null, int? SpendAmount = null);

/// <summary>
/// Slice 6b (spec #533, #559): what cast_reaction_spell_card and resolve_card_swap decide, as
/// writes and events. The actor, their held card and the window the endpoint locked are resolved
/// before the call, so each method is pure given its inputs and dice. The cast's own RNG helpers
/// (<c>_rr_build_copy_inputs</c>, <c>_rr_record_backfire</c>) had no other SQL caller, so they are
/// C# here. <c>_rr_finish_compelled_cast</c> stays the bridge slice 5a made it. Eligibility after
/// a cast or a swap goes through <see cref="ReactionWindows.IsReactionSource"/>, the one predicate.
/// </summary>
public static class ReactionCasting
{
    private static readonly IReadOnlyList<RoomEvent> Changed = [new RoomEvent("room-changed", [])];

    /// <summary>cast_reaction_spell_card: arm the caller's held Reaction card into the round's open
    /// window. The result is the cast's first row id (null for a card that emitted none).</summary>
    public static Decision<Guid?> Cast(
        RoundSnapshot? s, Guid roundId, string player, HeldCard? held,
        ReactionCastRequest req, IDieRoller dice, Func<Guid>? newId = null)
    {
        const string fn = "cast_reaction_spell_card";
        var window = s is null ? null : ReactionWindows.NewestOpen(s, roundId);
        if (window is null || s is null)
            throw Refusals.NoOpenReactionWindow.Exception($"{fn}: no open reaction window for this round");
        var round = s.Rounds.First(r => r.Id == roundId);
        bool IsParticipant(string id) => s.RoundParticipants.Any(p => p.RoundId == roundId && p.PlayerId == id);

        if (!IsParticipant(player))
            throw Refusals.NotRoundParticipant.Exception($"{fn}: caller is not a participant in this round");
        if (held is null)
            throw Refusals.NoHeldCard.Exception($"{fn}: caller is not holding a card");
        var card = s.SpellCards.First(c => c.Id == held.CardId);
        if (card.CastingTime != "R")
            throw Refusals.NotAReactionCard.Exception($"{fn}: only Reaction cards can be cast into a reaction window");

        if (!Compelled.OutstandingCompulsions(s, roundId).Any(o => o.Player == player)
            && CardPlayability.BlockedBy(s, roundId, card, player) is { } blocked)
            throw blocked.Exception();

        var finalTarget = req.TargetPlayerId;
        string? targetTier = null;
        Guid? targetGroup = null;
        switch (card.Target)
        {
            case "CARD":
                if (req.TargetCastId is null) throw Target($"{fn}: this card requires a target cast");
                // #439: a Courage Token spend isn't a card, so it reads as not found.
                var tc = s.SpellCasts.FirstOrDefault(c => c.Id == req.TargetCastId && c.RoundId == roundId && CastEffectHelpers.IsTargetableCast(c));
                var tcCard = tc is null ? null : CardOf(s, tc.CardInstanceId);
                if (tc is null || tcCard is null)
                    throw Refusals.TargetCastNotFound.Exception($"{fn}: target cast not found in this round");
                targetTier = tcCard.Tier;
                targetGroup = tc.CardInstanceId;
                finalTarget = null;
                break;
            case "SELF":
                finalTarget = player;
                break;
            case "OPPONENT" or "PLAYER":
                if (finalTarget is null) throw Target($"{fn}: this card requires a target player");
                if (card.Target == "OPPONENT" && finalTarget == player) throw Target($"{fn}: this card cannot target yourself");
                if (!IsParticipant(finalTarget)) throw Target($"{fn}: target is not a participant in this round");
                break;
            case "TABLE":
                finalTarget = null;
                break;
            default:
                throw Refusals.TargetNotCastableAsReaction.Exception($"{fn}: {card.Target} -targeted cards cannot be cast as a reaction yet");
        }

        if (finalTarget is not null)
            foreach (var e in s.SpellCardEffects.Where(e => e.CardId == card.Id && e.TargetRole == "TARGET"))
                if (CardPlayability.RefusesTarget(s, roundId, player, card.Target, e.EffectKind, e.EffectParams, finalTarget) is { } refused)
                    throw refused.Exception();

        var writes = new List<Write> { new ReturnCardToDeck(held.InstanceId) };
        var writer = new CastWriter(writes, roundId, player, held.InstanceId, s.DbNow, window.Id, newId);

        Guid? castId = card.Name switch
        {
            // #318: one roll_pair_transform (swap) over caster + target, applied at finalize.
            CardCapabilities.BrewtalSwap => writer.Emit(
                EffectKind.RollPairTransform,
                targetPlayerId: finalTarget,
                effectParams: DomainJson.ToElement(new PairTransformParams(CardCapabilities.PairTransformOp(card.Name)!)),
                castInputs: DomainJson.ToElement(new PairTransformInputs([player, finalTarget!])),
                targetRole: "TARGET"),
            CardCapabilities.SaucerersApprentice or CardCapabilities.BrewMerang =>
                Invoke(s, roundId, player, card.Name, req.TargetCastId, dice, writer),
            CardCapabilities.TeaTallySpent =>
                TeaTallySpent(s, roundId, player, req.SpendAmount, writer),
            _ => EffectRows(s, roundId, player, card.Id, finalTarget, req.TargetCastId, targetTier, targetGroup, dice, writer, writes),
        };

        // _rr_reopen_or_close_reaction_poll, judged with the card spent and the cast in place.
        var state = SnapshotPatcher.Begin(s).Apply(writes);
        var pollWrites = ReactionWindows.ReopenOrClosePoll(state.Current, roundId, window.Id);
        writes.AddRange(pollWrites);
        state.Apply(pollWrites);
        writes.AddRange(Compelled.FinishCompelledCast(state, roundId, player, held.InstanceId, dice));
        return new Decision<Guid?>(writes, Changed, castId);
    }

    /// <summary>#316: Saucerer's Apprentice (copy) and Brew-merang (seize) emit one invoking row
    /// with no effect kind; resolve_round Phase 0 derives the real effect.</summary>
    private static Guid Invoke(
        RoundSnapshot s, Guid roundId, string player, string name, Guid? targetCastId, IDieRoller dice, CastWriter writer)
    {
        const string fn = "cast_reaction_spell_card";
        var src = s.SpellCasts.FirstOrDefault(c => c.Id == targetCastId && c.RoundId == roundId);
        var srcCard = src is null ? null : CardOf(s, src.CardInstanceId);
        if (src is null || srcCard is null)
            throw Refusals.TargetCastNotFound.Exception($"{fn}: target cast not found in this round");
        if (CardCapabilities.IsInvocationCard(srcCard.Name))
            throw Refusals.InvalidInvocation.Exception($"{fn}: an invocation card cannot invoke another invocation card");
        if (CardCapabilities.IsBrewMerang(name) && src.CasterId == player)
            throw Refusals.InvalidInvocation.Exception($"{fn}: Brew-merang can only seize another player's cast");

        var inputs = CardCapabilities.IsBrewMerang(name)
            ? DomainJson.ToElement(new SeizeCastInputs(src.Id))
            : DomainJson.ToElement(new CopyInvocationInputs(src.Id, CastEffectHelpers.BuildCopyInputs(s, roundId, src.CardInstanceId, player, dice)));
        return writer.Emit(
            effectKind: null,
            effectParams: DomainJson.EmptyObject,
            castInputs: inputs,
            targetRole: "CARD",
            parentCastId: src.Id);
    }

    /// <summary>_rr_build_copy_inputs: every fresh copy RNG for Saucerer's Apprentice, drawn now and
    /// keyed by the copied row's id, so resolve_round stays pure.</summary>
    internal static JsonObject CopyInputs(RoundSnapshot s, Guid roundId, Guid sourceGroup, string apprentice, IDieRoller dice) =>
        DomainJson.ToJsonObject(CastEffectHelpers.BuildCopyInputs(s, roundId, sourceGroup, apprentice, dice));

    /// <summary>#342: Tea-tally Spent spends some of the caster's stored modifier for good and adds
    /// the same amount to this round's roll only.</summary>
    private static Guid TeaTallySpent(RoundSnapshot s, Guid roundId, string player, int? amount, CastWriter writer)
    {
        const string fn = "cast_reaction_spell_card";
        if (amount is null)
            throw Refusals.SpendAmountRequired.Exception($"{fn}: Tea-tally Spent requires a spend amount");
        var mod = RoundModifiers.ForTheDay(s, roundId, player);
        if (mod <= 0)
            throw Refusals.NoModifierToSpend.Exception($"{fn}: caster has no modifier to spend");
        var spend = Math.Min(Math.Max(amount.Value, 0), mod);

        var spendInputs = DomainJson.ToElement(new SpendModifierInputs(spend));
        var first = writer.Emit(
            EffectKind.PersistentModifierSpend,
            targetPlayerId: player,
            effectParams: DomainJson.ToElement(new DeltaModifierParams(-spend)),
            castInputs: spendInputs,
            targetRole: "CASTER");
        writer.Emit(
            EffectKind.FlatModifier,
            targetPlayerId: player,
            effectParams: DomainJson.ToElement(new DeltaModifierParams(spend)),
            castInputs: spendInputs,
            targetRole: "CASTER",
            sourceCastId: first);
        return first;
    }

    /// <summary>The generic path: one cast row per spell_card_effects row, in ordinal order, with a
    /// table-wide modifier fanned out over the participants now, a contested negate's d20, and a
    /// redirect's provisional pointer.</summary>
    private static Guid? EffectRows(
        RoundSnapshot s, Guid roundId, string player, Guid cardId, string? finalTarget, Guid? targetCastId,
        string? targetTier, Guid? targetGroup, IDieRoller dice, CastWriter writer, List<Write> writes)
    {
        Guid? castId = null;
        IReadOnlyList<string>? participants = null;
        foreach (var e in s.SpellCardEffects.Where(x => x.CardId == cardId).OrderBy(x => x.Ordinal))
        {
            var ep = (JsonElement?)e.EffectParams;
            if (CastEffectHelpers.IsTableRole(e.TargetRole) && EffectKinds.IsTableFanOut(e.EffectKind))
            {
                // SQL's loop had no order by; participants go in ordinal id order here.
                participants ??= CastEffectHelpers.OrderedParticipants(s, roundId);
                foreach (var (targetPlayer, inputs) in CastEffectHelpers.FanOutTargets(
                    participants, e.TargetRole, player, e.EffectKind, e.EffectParams, dice, "cast_reaction_spell_card"))
                {
                    var id = writer.Emit(
                        e.EffectKind,
                        targetPlayerId: targetPlayer,
                        effectParams: e.EffectParams,
                        castInputs: inputs,
                        targetRole: e.TargetRole,
                        parentCastId: targetCastId);
                    castId ??= id;
                }
                continue;
            }

            var rowTarget = CastEffectHelpers.IsTableRole(e.TargetRole) ? null
                : e.TargetRole == "CASTER" ? player : finalTarget;

            var kind = EffectKinds.TryParse(e.EffectKind);
            JsonElement? castInputs = null;
            var dc = 0;
            var roll = 0;
            if (kind == EffectKind.ContestedNegate)
            {
                // effect_params.dc overrides the tier default (Saving Steep 10; Tannin Tantrum omits it).
                dc = ep.Int("dc") ?? RoundQueries.TierDefaultDc(targetTier ?? "");
                roll = dice.Roll(20);
                var backfire = roll == 1 && targetGroup is { } victim && ep.Flag("backfire")
                    ? CastEffectHelpers.BuildBackfire(s, victim, dice)
                    : null;
                castInputs = DomainJson.ToElement(new ContestedNegateInputs(roll, dc, backfire));
            }
            else if (kind == EffectKind.Redirect)
            {
                castInputs = DomainJson.EmptyObject;
            }

            var rowId = writer.Emit(
                e.EffectKind,
                targetPlayerId: rowTarget,
                effectParams: e.EffectParams,
                castInputs: castInputs,
                targetRole: e.TargetRole,
                parentCastId: targetCastId);
            castId ??= rowId;

            if (kind == EffectKind.ContestedNegate && targetCastId is { } negatedId && roll >= dc)
                // A provisional cache for live readers; resolve_round Phase 1 recomputes negation.
                writes.Add(new MarkCastNegated(negatedId));
            else if (kind == EffectKind.Redirect && targetGroup is not null && targetCastId is { } redirectedId)
                // A provisional pointer only; Phase 1 derives the effective target.
                writes.Add(new SetCastRedirectedTo(redirectedId, rowId));
        }
        return castId;
    }

    /// <summary>_rr_record_backfire (#308): on a natural 1, every server-RNG draw resolve_round needs
    /// to re-apply the victim group's rows onto the reactor.</summary>
    internal static JsonObject Backfire(RoundSnapshot s, Guid victimGroup, IDieRoller dice) =>
        DomainJson.ToJsonObject(CastEffectHelpers.BuildBackfire(s, victimGroup, dice));

    /// <summary>resolve_card_swap: the caller settles their keep-or-swap decision. With a room, a
    /// swap that leaves nobody with a Reaction Source closes the live round's open window. The
    /// result is the round whose window this closed, or null.</summary>
    public static Decision<Guid?> ResolveCardSwap(
        RoundSnapshot? s, Guid? roundId, bool keepNew, Guid? heldInstanceId, Guid? pendingInstanceId)
    {
        if (pendingInstanceId is not { } pending)
            throw Refusals.NoPendingSwapDecision.Exception("resolve_card_swap: caller has no pending keep-or-swap decision");

        var writes = new List<Write>();
        if (keepNew)
        {
            if (heldInstanceId is { } held) writes.Add(new ReturnCardToDeck(held));
            writes.Add(new HoldPendingCard(pending));
        }
        else
        {
            writes.Add(new ReturnCardToDeck(pending));
        }

        Guid? closed = null;
        if (s is not null && roundId is { } round && ReactionWindows.NewestOpen(s, round) is { } window)
        {
            var after = SnapshotPatcher.Apply(s, writes);
            if (ReactionWindows.EligibleCount(after, round) == 0)
            {
                writes.Add(new CloseReactionWindow(window.Id));
                closed = round;
            }
        }
        return new Decision<Guid?>(writes, Changed, closed);
    }

    private static SpellCardRow? CardOf(RoundSnapshot s, Guid instanceId) =>
        s.DeckInstances.FirstOrDefault(d => d.Id == instanceId) is { } inst ? s.SpellCards.FirstOrDefault(c => c.Id == inst.CardId) : null;

    private static RefusalException Target(string message) => Refusals.InvalidCastTarget.Exception(message);
}
