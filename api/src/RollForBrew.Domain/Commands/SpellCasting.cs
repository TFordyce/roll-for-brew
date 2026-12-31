using System.Text.Json;
using System.Text.Json.Nodes;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Liveness;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Commands;

/// <summary>The caller's one <c>held</c> card, read before the call: the snapshot holds only
/// participants' cards, and a dispel takes no participant check.</summary>
public sealed record HeldCard(Guid InstanceId, Guid CardId);

/// <summary>The effect a dispel names, read before the call, because it may sit outside the
/// snapshot (another room's effect).</summary>
public sealed record DispelTarget(Guid EffectId, string TargetPlayerId, string Tier, Guid RoomId, bool IsUndispellable);

public sealed record CastRequest(
    string? TargetPlayerId = null, IReadOnlyList<string>? ChosenPlayerIds = null,
    int? DeclaredNumber = null, string? InvokedCardName = null);

/// <summary>
/// Casting (spec #533, slice 5a): what cast_spell_card, set_spell_cast_target and
/// end_active_effect decide, as writes and events. The actor, their held card, the cards in the
/// deck and a dispel's target effect are resolved before the call, so each method is pure given
/// its inputs and dice. A persistent effect is recorded by <see cref="ActiveEffectPersistence.Record"/>
/// (record_active_effect_if_persistent, ported at #672).
/// </summary>
public static class SpellCasting
{
    /// <summary>Wild Brew Surge's 6: the caster chooses who makes tea.</summary>
    private static readonly JsonElement WildChoice = DomainJson.ToElement(new TeaMakerOverrideParams("chosen"));

    private delegate Guid? CardCastHandler(
        CastContext ctx, string cardName, Guid cardId, string? target, IReadOnlyList<string>? chosen);

    private static readonly IReadOnlyDictionary<string, CardCastHandler> CardHandlers =
        new Dictionary<string, CardCastHandler>(StringComparer.Ordinal)
        {
            [CardCapabilities.StirThePot] = (c, name, _, target, chosen) => CastPairTransform(c, name, chosen, target),
            [CardCapabilities.SteamingMugBond] = (c, name, _, target, chosen) => CastPairTransform(c, name, chosen, target),
            [CardCapabilities.TeaForTwo] = (c, name, _, target, chosen) => CastPairTransform(c, name, chosen, target),
            [CardCapabilities.BesTea] = (c, name, _, target, _) => CastModifierSnapshot(c, name, target),
            [CardCapabilities.TeaLeaf] = (c, name, _, target, _) => CastModifierSnapshot(c, name, target),
            [CardCapabilities.Spillage] = (c, name, _, target, _) => CastModifierSnapshot(c, name, target),
            [CardCapabilities.ChaingeOfHeart] = (c, _, _, target, _) => CastChaingeOfHeart(c, target),
            [CardCapabilities.BitterLeech] = (c, _, cardId, target, _) => CastBitterLeech(c, target, cardId),
            [CardCapabilities.TeaHeist] = (c, _, _, target, _) => CastTeaHeist(c, target),
        };

    private static readonly IReadOnlyList<RoomEvent> Changed = [new RoomEvent("room-changed", [])];

    /// <summary>cast_spell_card: arm the caller's held Action card. The result is the first cast
    /// row's id (null for a card that emitted none).</summary>
    public static Decision<Guid?> Cast(
        RoundSnapshot? s, Guid roundId, string player, HeldCard? held, CastRequest req,
        IDieRoller dice, Func<Guid>? newId = null)
    {
        var round = s?.Rounds.FirstOrDefault(r => r.Id == roundId)
            ?? throw Refusals.RoundNotFound.Exception("cast_spell_card: round not found");

        var compelled = round.Status == "closed" && Compelled.OwesCompelledAction(s!, roundId, player);
        if (round.Status != "open" && !compelled)
            throw Refusals.RoundNotOpenForCasting.Exception("cast_spell_card: round is not open for pre-roll casting");
        if (!IsParticipant(s!, roundId, player))
            throw Refusals.NotRoundParticipant.Exception("cast_spell_card: caller is not a participant in this round");
        if (held is null)
            throw Refusals.NoHeldCard.Exception("cast_spell_card: caller is not holding a card");

        var card = s!.SpellCards.First(sc => sc.Id == held.CardId);
        if (card.CastingTime != "A")
            throw Refusals.NotAnActionCard.Exception("cast_spell_card: only Action cards can be cast pre-roll");

        var cardId = card.Id;
        var stamp = card.Target;
        var isGenie = CardCapabilities.IsGenie(card.Name);
        if (isGenie)
        {
            var named = GenieTarget(s, roundId, player, req, s.InDeck.ToHashSet());
            cardId = named.Id;
            stamp = named.Target;
        }
        else if (!compelled && CardPlayability.BlockedBy(s, roundId, card, player) is { } blocked)
            throw blocked.Exception();

        var (target, pending, chosen) = ResolveCastTarget(s, roundId, player, stamp, req, compelled);
        if (target is not null)
            foreach (var e in s.SpellCardEffects.Where(e => e.CardId == cardId && e.TargetRole == "TARGET"))
                CheckTarget(s, roundId, player, stamp, e.EffectKind, e.EffectParams, target);
        // Checked before the die, so a refusal can't give away what it landed on.
        if (stamp == "WILD" && req.TargetPlayerId is { } wildTarget)
            CheckTarget(s, roundId, player, stamp, EffectKind.TeaMakerOverride.ToWire(), WildChoice, wildTarget);

        var writes = new List<Write> { new ReturnCardToDeck(held.InstanceId) };
        var writer = new CastWriter(writes, roundId, player, held.InstanceId, s.DbNow, newId: newId);
        var ctx = new CastContext(s, round, player, writes, writer);

        Guid? castId = CardHandlers.TryGetValue(card.Name, out var handler)
            ? handler(ctx, card.Name, cardId, target, chosen)
            : stamp == "WILD"
                ? CastWildBrewSurge(ctx, dice, req.TargetPlayerId)
                : CastEffectRows(ctx, cardId, target, pending, chosen, req.DeclaredNumber, dice);

        if (isGenie)
            writes.Add(new MergeCastInputs(roundId, held.InstanceId, player,
                DomainJson.ToJson(new InvokedCardInputs(req.InvokedCardName!))));
        writes.AddRange(Compelled.FinishCompelledCast(s, writes, roundId, player, held.InstanceId, dice));
        return new Decision<Guid?>(writes, Changed, castId);
    }

    /// <summary>set_spell_cast_target: the caster names a deferred target once the round closes.</summary>
    public static Decision<bool> SetTarget(RoundSnapshot? s, Guid roundId, Guid castId, string player, string targetPlayerId)
    {
        var cast = s?.SpellCasts.FirstOrDefault(x => x.Id == castId && x.RoundId == roundId)
            ?? throw Refusals.CastNotFound.Exception("set_spell_cast_target: cast not found");
        if (cast.CasterId != player)
            throw Refusals.NotCastCaster.Exception("set_spell_cast_target: only the caster can set this cast's target");
        if (!CastEffectHelpers.IsAwaitingExplicitTarget(cast))
            throw Refusals.CastNotAwaitingTarget.Exception("set_spell_cast_target: this cast is not awaiting a target");
        var round = s!.Rounds.First(r => r.Id == roundId);
        if (round.Status != "closed")
            throw Refusals.RoundNotOpenForCasting.Exception("set_spell_cast_target: round is not yet closed for targeting");

        var cardId = s.DeckInstances.First(i => i.Id == cast.CardInstanceId).CardId;
        var stamp = s.SpellCards.First(sc => sc.Id == cardId).Target;
        if (stamp == "OPPONENT" && targetPlayerId == player)
            throw Target("set_spell_cast_target: this card cannot target yourself");
        if (!IsParticipant(s, roundId, targetPlayerId))
            throw Target("set_spell_cast_target: target is not a participant in this round");

        CheckTarget(s, roundId, player, stamp, cast.EffectKind, cast.EffectParams, targetPlayerId);

        var writes = new List<Write> { new SetCastTarget(castId, targetPlayerId) };
        var afterTarget = SnapshotPatcher.Apply(s, writes);
        if (s.Windows.FirstOrDefault(w => w.RoundId == roundId && w.Layer == 0 && w.Status == "open") is { } window)
        {
            var attachIds = afterTarget.SpellCasts
                .Where(c => c.RoundId == roundId && c.EffectKind == EffectKind.ForcedReroll.ToWire()
                    && c.ReactionWindowId is null && !c.TargetPending && !c.Negated)
                .Select(c => c.Id)
                .ToList();
            if (attachIds.Count > 0)
                writes.Add(new AttachCastsToWindow(window.Id, attachIds));
        }
        if (ActiveEffectPersistence.Record(afterTarget, round.RoomId, cast.CasterId, targetPlayerId, cardId, cast.EffectKind, cast.EffectParams, castId)
            is { } effect)
            writes.Add(effect);
        return new Decision<bool>(writes, Changed, true);
    }

    /// <summary>end_active_effect: a held Detox (dispel) ends one live active effect of a tier it covers.</summary>
    public static Decision<bool> EndEffect(
        RoundSnapshot? s, Guid roundId, string player, HeldCard? held, Guid effectId, DispelTarget? effect, IDieRoller? dice = null)
    {
        var round = s?.Rounds.FirstOrDefault(r => r.Id == roundId)
            ?? throw Refusals.RoundNotFound.Exception("end_active_effect: round not found");
        if (round.Status != "open"
            && !(round.Status == "closed" && Compelled.OwesCompelledAction(s!, roundId, player)))
            throw Refusals.RoundNotOpenForCasting.Exception("end_active_effect: round is not open for pre-roll casting");
        if (held is null)
            throw Refusals.NoHeldCard.Exception("end_active_effect: caller is not holding a card");

        // get_held_card_effect: a card with exactly one effect row reports it; any other has none.
        var card = s!.SpellCards.First(sc => sc.Id == held.CardId);
        var effectRow = CastEffectHelpers.SoleEffect(s, held.CardId);
        // SQL compared a null kind with <> and so let it through, to fail on its tier below.
        if (effectRow is not null && effectRow.EffectKind != EffectKind.Dispel.ToWire())
            throw Refusals.HeldCardCannotDispel.Exception("end_active_effect: held card cannot end active effects");
        if (card.CastingTime != "A")
            throw Refusals.NotAnActionCard.Exception("end_active_effect: only Action cards can be cast pre-roll");

        var tiers = CastEffectHelpers.DispelTiers(effectRow?.EffectParams);

        if (effect is null)
            throw Refusals.ActiveEffectNotFound.Exception("end_active_effect: active effect not found");
        if (effect.IsUndispellable)
            throw Refusals.EffectUndispellable.Exception("end_active_effect: this effect cannot be dispelled");
        if (effect.RoomId != round.RoomId && ActiveEffects.AsOf(s, round.RoomId, roundId).All(e => e.Id != effectId))
            throw Refusals.ActiveEffectNotInRoom.Exception("end_active_effect: active effect is not in this room");
        if (!tiers.Contains(effect.Tier))
            throw Refusals.HeldCardCannotDispel.Exception($"end_active_effect: held card cannot end a {effect.Tier} effect");

        var writes = new List<Write>
        {
            new ReturnCardToDeck(held.InstanceId),
            CastWriter.CreateInsert(
                roundId, player, held.InstanceId, s.DbNow, EffectKind.Dispel,
                targetPlayerId: effect.TargetPlayerId,
                effectParams: DomainJson.ToElement(new DispelEffectParams(effectId))),
        };
        writes.AddRange(Compelled.FinishCompelledCast(s, writes, roundId, player, held.InstanceId, dice ?? new RandomDieRoller()));
        return new Decision<bool>(writes, Changed, true);
    }

    /// <summary>_rr_ward_block_marker (#344): the cast_inputs stamp on a ward-blocked transfer or
    /// snapshot cast, which the resolver's Pre-pass renders as one <c>warded</c> step.</summary>
    public static JsonObject WardBlockMarker(Guid wardCastId, string wardCardName, string wardTarget, int before, int after) =>
        DomainJson.ToJsonObject(new WardBlockMarker(wardCastId, wardCardName, wardTarget, before, after));

    /// <summary>Genie in the Teapot names any other non-Epic Action card whose instance is in the
    /// deck; its effect resolves as if played, and the named instance stays where it is.</summary>
    private static SpellCardRow GenieTarget(RoundSnapshot s, Guid roundId, string player, CastRequest req, IReadOnlySet<Guid> inDeckCardIds)
    {
        var name = req.InvokedCardName
            ?? throw Choice("cast_spell_card: Genie in the Teapot must name a card");
        var named = s.SpellCards.FirstOrDefault(sc => sc.Name == name)
            ?? throw Choice($"cast_spell_card: no card named {name}");
        if (RoundQueries.GenieRefusalReason(s, named, inDeckCardIds) is { } refusal)
            throw Choice(refusal);
        if (CardPlayability.BlockedBy(s, roundId, named, player) is { } blocked)
            throw blocked.Exception();
        if (named.Target is "OPPONENT" or "PLAYER" && req.TargetPlayerId is null)
            throw Choice($"cast_spell_card: Genie must choose the target for {name} now");
        return named;
    }

    private static void CheckTarget(
        RoundSnapshot s, Guid roundId, string player, string stamp, string? effectKind, JsonElement? effectParams, string target)
    {
        if (CardPlayability.RefusesTarget(s, roundId, player, stamp, effectKind, effectParams, target) is { } refused)
            throw refused.Exception();
    }

    private static (string? Target, bool Pending, IReadOnlyList<string>? Chosen) ResolveCastTarget(
        RoundSnapshot s, Guid roundId, string player, string stamp, CastRequest req, bool compelled)
    {
        var target = req.TargetPlayerId;
        var pending = false;
        var chosen = req.ChosenPlayerIds is { Count: > 0 } ch ? ch : null;
        switch (stamp)
        {
            case "SELF":
                if (target is not null && target != player)
                    throw Target("cast_spell_card: this card can only target yourself");
                target = player;
                break;
            case "OPPONENT" or "PLAYER":
                if (target is null) pending = true;
                else
                {
                    if (stamp == "OPPONENT" && target == player) throw Target("cast_spell_card: this card cannot target yourself");
                    if (!IsParticipant(s, roundId, target)) throw Target("cast_spell_card: target is not a participant in this round");
                }
                break;
            case "CHOSEN_PLAYERS":
                if (chosen is null) throw Target("cast_spell_card: this card requires at least one chosen player");
                if (chosen.Distinct().Count() != chosen.Count) throw Target("cast_spell_card: chosen players must be distinct");
                if (chosen.Any(p => !IsParticipant(s, roundId, p))) throw Target("cast_spell_card: chosen player is not a participant in this round");
                break;
            case "TABLE" or "WILD":
                target = null;
                break;
            default:
                throw Refusals.TargetNotCastablePreRoll.Exception($"cast_spell_card: {stamp} -targeted cards cannot be cast pre-roll yet");
        }

        // Brewmageddon's Compelled Cast step: every participant is known, so the target is named now.
        if (compelled)
        {
            if (pending || (stamp == "WILD" && req.TargetPlayerId is null))
                throw Refusals.CompelledCastRequired.Exception("cast_spell_card: a compelled cast must name its target now");
            if (stamp == "WILD" && !IsParticipant(s, roundId, req.TargetPlayerId!))
                throw Target("cast_spell_card: target is not a participant in this round");
        }

        return (target, pending, chosen);
    }

    /// <summary>#318: Stir the Pot swaps two other players' d20s; Steaming Mug Bond (min) and
    /// Tea for Two (max) link the caster with an explicit target.</summary>
    private static Guid CastPairTransform(CastContext ctx, string name, IReadOnlyList<string>? chosen, string? target)
    {
        var op = CardCapabilities.PairTransformOp(name)!;
        if (CardCapabilities.IsStirThePot(name))
        {
            if (chosen?.Count != 2) throw Target("cast_spell_card: Stir the Pot requires exactly two chosen players");
            if (chosen[0] == chosen[1]) throw Target("cast_spell_card: chosen players must be distinct");
            if (chosen.Contains(ctx.Player)) throw Target("cast_spell_card: Stir the Pot cannot choose yourself");
            if (chosen.Any(p => !ctx.IsParticipant(p))) throw Target("cast_spell_card: chosen player is not a participant in this round");
            return ctx.Writer.Emit(
                EffectKind.RollPairTransform,
                effectParams: DomainJson.ToElement(new PairTransformParams(op)),
                castInputs: DomainJson.ToElement(new PairTransformInputs([chosen[0], chosen[1]])),
                targetRole: "TABLE");
        }
        if (target is null) throw Target($"cast_spell_card: {name} requires an explicit target");
        if (target == ctx.Player) throw Target("cast_spell_card: this card cannot target yourself");
        return ctx.Writer.Emit(
            EffectKind.RollPairTransform,
            targetPlayerId: target,
            effectParams: DomainJson.ToElement(new PairTransformParams(op)),
            castInputs: DomainJson.ToElement(new PairTransformInputs([ctx.Player, target])),
            targetRole: "TARGET");
    }

    /// <summary>#343: round-scoped modifier snapshots, with #344's ward blocks. A blocked cast
    /// still spends the card; its rows go in negated with the block marker.</summary>
    private static Guid CastModifierSnapshot(CastContext ctx, string name, string? target)
    {
        if (target is null) throw Target("cast_spell_card: this card requires a target chosen at cast time");
        var now = RoundModifiers.Now(ctx.Snapshot, ctx.Round.Id);
        var tm = (int)now.GetValueOrDefault(target);

        if (name == CardCapabilities.BesTea)
        {
            var ward = WardRules.FindBlockCopy(ctx.Snapshot, ctx.Round.Id, target);
            var marker = ward is { } w
                ? new WardBlockMarker(w.CastId, w.CardName, target, (int)now.GetValueOrDefault(ctx.Player), tm)
                : null;
            return ctx.Writer.Emit(
                EffectKind.SetModifier,
                targetPlayerId: ctx.Player,
                effectParams: DomainJson.ToElement(new SetModifierParams(tm)),
                castInputs: DomainJson.ToElement(new SourceModifierInputs(tm).WithWardBlock(marker)),
                targetRole: "CASTER",
                negated: ward is not null);
        }

        var isTeaLeaf = name == CardCapabilities.TeaLeaf;
        var steal = isTeaLeaf ? tm : (int)Math.Floor(tm / 2.0);
        var gate = ctx.FindModifierWard(target, 0, -steal);
        var blockMarker = gate is { } g
            ? new WardBlockMarker(g.CastId, g.CardName, target, tm, isTeaLeaf ? 0 : tm - steal)
            : null;
        var blocked = gate is not null;
        var targetInputs = DomainJson.ToElement(new StolenModifierInputs(steal).WithWardBlock(blockMarker));
        var casterInputs = DomainJson.ToElement(new StolenModifierInputs(steal));

        var first = isTeaLeaf
            ? ctx.Writer.Emit(
                EffectKind.SetModifier,
                targetPlayerId: target,
                effectParams: DomainJson.ToElement(new SetModifierParams(0)),
                castInputs: targetInputs,
                targetRole: "TARGET",
                negated: blocked)
            : ctx.Writer.Emit(
                EffectKind.FlatModifier,
                targetPlayerId: target,
                effectParams: DomainJson.ToElement(new DeltaModifierParams(-steal)),
                castInputs: targetInputs,
                targetRole: "TARGET",
                negated: blocked);

        ctx.Writer.Emit(
            EffectKind.FlatModifier,
            targetPlayerId: ctx.Player,
            effectParams: DomainJson.ToElement(new DeltaModifierParams(steal)),
            castInputs: casterInputs,
            targetRole: "CASTER",
            negated: blocked);
        return first;
    }

    /// <summary>#342: the caster's and target's modifiers swap for the rest of the day, unless
    /// either side is protected from the change it would make to them (#344, #725).</summary>
    private static Guid CastChaingeOfHeart(CastContext ctx, string? target)
    {
        if (target is null) throw Target("cast_spell_card: Chai-nge of Heart requires an explicit target");
        var cm = ctx.DayModifier(ctx.Player);
        var tm = ctx.DayModifier(target);
        var marker = ctx.SwapBlock(ctx.Player, target);

        var baseInputs = new ModifierSwapInputs(cm, tm);
        var blocked = marker is not null;

        var first = ctx.Writer.Emit(
            EffectKind.PersistentModifierTransfer,
            targetPlayerId: ctx.Player,
            effectParams: DomainJson.ToElement(new DeltaModifierParams(tm - cm)),
            castInputs: DomainJson.ToElement(baseInputs.WithWardBlock(marker)),
            negated: blocked);
        ctx.Writer.Emit(
            EffectKind.PersistentModifierTransfer,
            targetPlayerId: target,
            effectParams: DomainJson.ToElement(new DeltaModifierParams(cm - tm)),
            castInputs: DomainJson.ToElement(baseInputs),
            negated: blocked,
            sourceCastId: first);
        return first;
    }

    /// <summary>#342: one anchor cast plus an active effect; the resolver projects the drain each live round.</summary>
    private static Guid CastBitterLeech(CastContext ctx, string? target, Guid cardId)
    {
        if (target is null) throw Target("cast_spell_card: Bitter Leech requires an explicit target");
        var ep = DomainJson.ToElement(new PerRoundTransferParams(1, "caster_gains"));
        var id = ctx.Writer.Emit(
            EffectKind.PersistentModifierTransfer,
            targetPlayerId: target,
            effectParams: ep,
            castInputs: DomainJson.EmptyObject);
        ctx.Persist(target, cardId, EffectKind.PersistentModifierTransfer.ToWire(), ep, id);
        return id;
    }

    /// <summary>#438: pins the victim's held card; it moves only when the round finalizes.</summary>
    private static Guid CastTeaHeist(CastContext ctx, string? target)
    {
        if (target is null) throw Target("cast_spell_card: Tea Heist requires an explicit target");
        var stolen = ctx.Snapshot.DeckInstances.FirstOrDefault(i => i.HeldByPlayer == target && i.Location == "held")
            ?? throw Refusals.HeistTargetEmptyHand.Exception("cast_spell_card: that player is not holding a card to steal");
        return ctx.Writer.Emit(
            EffectKind.CardHeist,
            targetPlayerId: target,
            effectParams: DomainJson.EmptyObject,
            castInputs: DomainJson.ToElement(new CardHeistInputs(stolen.Id)),
            targetRole: "TARGET");
    }

    /// <summary>WILD: one of six branches by a d6 at cast time.</summary>
    private static Guid CastWildBrewSurge(CastContext ctx, IDieRoller dice, string? requestedTarget)
    {
        var branch = dice.Roll(6);
        WildDispatchParams result = new();
        switch (branch)
        {
            case 1:
                ctx.Writer.Emit(EffectKind.ResetPersistentModifier, effectParams: DomainJson.EmptyObject, targetRole: "TABLE");
                break;
            case 2:
                var block = ctx.Block(ctx.Player, 3);
                ctx.Writer.Emit(
                    EffectKind.PersistentModifierTransfer,
                    targetPlayerId: ctx.Player,
                    effectParams: DomainJson.ToElement(new DeltaModifierParams(3)),
                    castInputs: block is null ? DomainJson.EmptyObject : DomainJson.ToElement(block),
                    negated: block is not null);
                result = new WildDispatchParams(Delta: 3);
                break;
            case 3:
                var others = ctx.Snapshot.RoomPlayers
                    .Where(rp => rp.RoomId == ctx.RoomId && rp.PlayerId != ctx.Player)
                    .Select(rp => rp.PlayerId)
                    .Order(StringComparer.Ordinal)
                    .ToList();
                if (others.Count > 0)
                {
                    var other = others[dice.Roll(others.Count) - 1];
                    EmitWildSwapPair(ctx, ctx.Player, other);
                    result = new WildDispatchParams(SwappedWith: other);
                }
                break;
            case 4:
                ctx.Writer.Emit(
                    EffectKind.ForcedReroll,
                    effectParams: DomainJson.EmptyObject,
                    targetRole: "TABLE",
                    targetPending: true);
                break;
            case 5:
                var now = RoundModifiers.Now(ctx.Snapshot, ctx.Round.Id);
                var ranked = ctx.Snapshot.RoundParticipants
                    .Where(p => p.RoundId == ctx.Round.Id && now.ContainsKey(p.PlayerId))
                    .Select(p => (p.PlayerId, Mod: now[p.PlayerId]))
                    .ToList();
                List<string> At(decimal mod) => [.. ranked.Where(p => p.Mod == mod).Select(p => p.PlayerId).Order(StringComparer.Ordinal)];
                var highest = At(ranked.Max(p => p.Mod));
                var lowest = At(ranked.Min(p => p.Mod));
                if (highest.Count == ranked.Count) break; // Everyone is level.
                if (highest.Count == 1 && lowest.Count == 1)
                {
                    EmitWildSwapPair(ctx, highest[0], lowest[0]);
                    result = new WildDispatchParams(Swapped: [highest[0], lowest[0]]);
                }
                else
                {
                    // Tied players roll off once everyone has rolled, and the swap is made then (#725).
                    result = new WildDispatchParams(Highest: highest, Lowest: lowest);
                }
                break;
            default:
                // Branch 6: the caster chooses the tea maker, now or once the round closes.
                var chosen = ctx.Writer.Emit(
                    EffectKind.TeaMakerOverride,
                    targetPlayerId: requestedTarget,
                    effectParams: WildChoice,
                    targetRole: "WILD",
                    targetPending: requestedTarget is null);
                ctx.Writer.Emit(
                    EffectKind.WildDispatch,
                    effectParams: DomainJson.ToElement(new WildDispatchParams(Branch: 6)),
                    castInputs: DomainJson.ToElement(new WildDispatchInputs(branch)));
                return chosen;
        }
        return ctx.Writer.Emit(
            EffectKind.WildDispatch,
            effectParams: DomainJson.ToElement(result),
            castInputs: DomainJson.ToElement(new WildDispatchInputs(branch)));
    }

    /// <summary>_rr_emit_modifier_swap_pair (#311): a sibling persistent_modifier_transfer pair
    /// with a cast-time snapshot of both stored modifiers.</summary>
    private static void EmitWildSwapPair(CastContext ctx, string p1, string p2)
    {
        var m1 = ctx.DayModifier(p1);
        var m2 = ctx.DayModifier(p2);
        var marker = ctx.SwapBlock(p1, p2);
        var snapshot = DomainJson.ToElement(new WildSwapPairInputs(m1, m2));
        var first = ctx.Writer.Emit(
            EffectKind.PersistentModifierTransfer,
            targetPlayerId: p1,
            effectParams: DomainJson.ToElement(new DeltaModifierParams(m2 - m1)),
            castInputs: marker is null ? snapshot : DomainJson.ToElement(marker),
            negated: marker is not null);
        ctx.Writer.Emit(
            EffectKind.PersistentModifierTransfer,
            targetPlayerId: p2,
            effectParams: DomainJson.ToElement(new DeltaModifierParams(m1 - m2)),
            castInputs: snapshot,
            negated: marker is not null,
            sourceCastId: first);
    }

    /// <summary>The generic path: one cast row per spell_card_effects row, in ordinal order.</summary>
    private static Guid? CastEffectRows(
        CastContext ctx, Guid cardId, string? target, bool pending, IReadOnlyList<string>? chosen, int? declared, IDieRoller dice)
    {
        Guid? castId = null;
        void First(Guid id) => castId ??= id;

        foreach (var e in ctx.Snapshot.SpellCardEffects.Where(x => x.CardId == cardId && x.TargetRole != "WILD").OrderBy(x => x.Ordinal))
        {
            if (e.EffectKind == EffectKind.DeclaredNumberTeaMaker.ToWire())
            {
                First(CastDeclaredNumberEffect(ctx, cardId, e, declared));
                continue;
            }

            if (CastEffectHelpers.IsTableRole(e.TargetRole))
            {
                var fanOutPending = EffectKinds.IsTableFanOut(e.EffectKind);
                First(ctx.Writer.Emit(e.EffectKind, effectParams: e.EffectParams, targetRole: e.TargetRole, targetPending: fanOutPending));
                continue;
            }

            if (e.TargetRole == "CHOSEN_PLAYERS")
            {
                if (CastChosenPlayerEffects(ctx, cardId, e, chosen, dice) is { } firstPick)
                    First(firstPick);
                continue;
            }

            var rowTarget = e.TargetRole == "CASTER" ? ctx.Player : target;
            var rowPending = e.TargetRole != "CASTER" && pending;
            var rowId = ctx.Writer.Emit(
                e.EffectKind,
                targetPlayerId: rowTarget,
                effectParams: e.EffectParams,
                targetRole: e.TargetRole,
                targetPending: rowPending);
            First(rowId);
            if (rowTarget is not null) ctx.Persist(rowTarget, cardId, e.EffectKind, e.EffectParams, rowId);
        }
        return castId;
    }

    private static Guid CastDeclaredNumberEffect(CastContext ctx, Guid cardId, SpellCardEffectRow effect, int? declared)
    {
        if (declared is not (>= 1 and <= 20))
            throw Refusals.InvalidDeclaredNumber.Exception("cast_spell_card: this card requires a declared number between 1 and 20");
        var ep = DomainJson.ToElement(new DeclaredNumberParams(declared.Value));
        var id = ctx.Writer.Emit(effect.EffectKind, effectParams: ep, targetRole: effect.TargetRole);
        // The sentinel lives for its own cast round only (#310).
        ctx.Writes.Add(new InsertActiveEffect(ctx.RoomId, ctx.Player, ctx.Player, id, cardId, effect.EffectKind, ep.GetRawText(), 1));
        return id;
    }

    private static Guid? CastChosenPlayerEffects(
        CastContext ctx, Guid cardId, SpellCardEffectRow effect, IReadOnlyList<string>? chosen, IDieRoller dice)
    {
        var picks = chosen ?? [];
        var max = ((JsonElement?)effect.EffectParams).Int("max_targets") ?? picks.Count;
        if (picks.Count > max)
            throw Target($"cast_spell_card: this card can only target up to {max} players");
        Guid? first = null;
        foreach (var p in picks)
        {
            // #312: a chosen-player die rolls now; its total keeps the cast out of the Pending Spell Dice.
            var inputs = CastEffectHelpers.PreRollDiceModifier(effect.EffectKind, effect.EffectParams, dice, "cast_spell_card");
            var id = ctx.Writer.Emit(
                effect.EffectKind,
                targetPlayerId: p,
                effectParams: effect.EffectParams,
                castInputs: inputs,
                targetRole: effect.TargetRole);
            first ??= id;
            ctx.Persist(p, cardId, effect.EffectKind, effect.EffectParams, id);
        }
        return first;
    }

    private static bool IsParticipant(RoundSnapshot s, Guid roundId, string playerId) =>
        s.RoundParticipants.Any(p => p.RoundId == roundId && p.PlayerId == playerId);

    private static RefusalException Target(string message) => Refusals.InvalidCastTarget.Exception(message);
    private static RefusalException Choice(string message) => Refusals.CastChoiceRequired.Exception(message);

    /// <summary>Scoped context for a single cast decision: snapshot, round, actor, and cast writer.</summary>
    private sealed class CastContext(
        RoundSnapshot snapshot, RoundRow round, string player, List<Write> writes, CastWriter writer)
    {
        public RoundSnapshot Snapshot { get; } = snapshot;
        public RoundRow Round { get; } = round;
        public string Player { get; } = player;
        public List<Write> Writes { get; } = writes;
        public CastWriter Writer { get; } = writer;
        public Guid RoomId => Round.RoomId;

        public bool IsParticipant(string id) => SpellCasting.IsParticipant(Snapshot, Round.Id, id);

        public int DayModifier(string id) => RoundModifiers.ForTheDay(Snapshot, Round.Id, id);

        public void Persist(string target, Guid cardId, string kind, JsonElement? effectParams, Guid castId)
        {
            if (ActiveEffectPersistence.Record(Snapshot, Writes, RoomId, Player, target, cardId, kind, effectParams, castId) is { } effect)
                Writes.Add(effect);
        }

        public WardHit? FindModifierWard(string target, decimal before, decimal after) =>
            WardRules.FindHit(Snapshot, Round.Id, target, "modifier", Rules.Polarity(before, after), beforeSeq: null);

        /// <summary>Why <paramref name="target"/>'s modifier can't move by <paramref name="delta"/>, or null if it can.</summary>
        public WardBlockMarker? Block(string target, int delta)
        {
            var before = DayModifier(target);
            return FindModifierWard(target, before, before + delta) is { } ward
                ? new WardBlockMarker(ward.CastId, ward.CardName, target, before, before + delta)
                : null;
        }

        /// <summary>Protection on either side stops a swap. The side it would cost is reported first.</summary>
        public WardBlockMarker? SwapBlock(string a, string b)
        {
            var gain = DayModifier(b) - DayModifier(a);
            return gain < 0 ? Block(a, gain) ?? Block(b, -gain) : Block(b, -gain) ?? Block(a, gain);
        }
    }
}
