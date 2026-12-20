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
    private delegate Guid? CardCastHandler(
        Caster ctx, string cardName, Guid cardId, string? target, bool pending,
        IReadOnlyList<string> chosen, int? declaredNumber, IDieRoller dice);

    private static readonly IReadOnlyDictionary<string, CardCastHandler> CardHandlers =
        new Dictionary<string, CardCastHandler>(StringComparer.Ordinal)
        {
            ["Stir the Pot"] = (c, name, _, target, _, chosen, _, _) => c.PairTransform(name, chosen, target),
            ["Steaming Mug Bond"] = (c, name, _, target, _, chosen, _, _) => c.PairTransform(name, chosen, target),
            ["Tea for Two"] = (c, name, _, target, _, chosen, _, _) => c.PairTransform(name, chosen, target),
            ["Bes-Tea"] = (c, name, _, target, _, _, _, _) => c.ModifierSnapshot(name, target),
            ["Tea Leaf"] = (c, name, _, target, _, _, _, _) => c.ModifierSnapshot(name, target),
            ["Spillage"] = (c, name, _, target, _, _, _, _) => c.ModifierSnapshot(name, target),
            ["Chai-nge of Heart"] = (c, _, _, target, _, _, _, _) => c.ChaingeOfHeart(target),
            ["Bitter Leech"] = (c, _, cardId, target, _, _, _, _) => c.BitterLeech(target, cardId),
            ["Tea Heist"] = (c, _, _, target, _, _, _, _) => c.TeaHeist(target),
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
        var c = new Caster(s!, round, player, newId ?? Guid.NewGuid);

        var compelled = round.Status == "closed" && Compelled.OwesCompelledAction(s!, roundId, player);
        if (round.Status != "open" && !compelled)
            throw Refusals.RoundNotOpenForCasting.Exception("cast_spell_card: round is not open for pre-roll casting");
        if (!c.IsParticipant(player))
            throw Refusals.NotRoundParticipant.Exception("cast_spell_card: caller is not a participant in this round");
        if (held is null)
            throw Refusals.NoHeldCard.Exception("cast_spell_card: caller is not holding a card");

        var card = c.Card(held.CardId);
        if (card.CastingTime != "A")
            throw Refusals.NotAnActionCard.Exception("cast_spell_card: only Action cards can be cast pre-roll");
        c.Instance = held.InstanceId;

        var cardId = card.Id;
        var stamp = card.Target;
        var isGenie = card.Name == "Genie in the Teapot";
        if (isGenie)
        {
            var named = GenieTarget(s!, req, s!.InDeck.ToHashSet());
            cardId = named.Id;
            stamp = named.Target;
        }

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
                    if (!c.IsParticipant(target)) throw Target("cast_spell_card: target is not a participant in this round");
                }
                break;
            case "CHOSEN_PLAYERS":
                if (chosen is null) throw Target("cast_spell_card: this card requires at least one chosen player");
                if (chosen.Distinct().Count() != chosen.Count) throw Target("cast_spell_card: chosen players must be distinct");
                if (chosen.Any(p => !c.IsParticipant(p))) throw Target("cast_spell_card: chosen player is not a participant in this round");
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
            if (stamp == "WILD" && !c.IsParticipant(req.TargetPlayerId!))
                throw Target("cast_spell_card: target is not a participant in this round");
        }

        c.Writes.Add(new ReturnCardToDeck(held.InstanceId));

        Guid? castId = CardHandlers.TryGetValue(card.Name, out var handler)
            ? handler(c, card.Name, cardId, target, pending, chosen, req.DeclaredNumber, dice)
            : stamp == "WILD"
                ? c.WildBrewSurge(dice, req.TargetPlayerId)
                : c.EffectRows(cardId, target, pending, chosen, req.DeclaredNumber, dice);

        if (isGenie)
            c.Writes.Add(new MergeCastInputs(roundId, held.InstanceId, player,
                new JsonObject { ["invoked_card"] = req.InvokedCardName }.ToJsonString()));
        c.FinishCompelled(dice);
        return new Decision<Guid?>(c.Writes, Changed, castId);
    }

    /// <summary>set_spell_cast_target: the caster names a deferred target once the round closes.</summary>
    public static Decision<bool> SetTarget(RoundSnapshot? s, Guid roundId, Guid castId, string player, string targetPlayerId)
    {
        var cast = s?.SpellCasts.FirstOrDefault(x => x.Id == castId && x.RoundId == roundId)
            ?? throw Refusals.CastNotFound.Exception("set_spell_cast_target: cast not found");
        if (cast.CasterId != player)
            throw Refusals.NotCastCaster.Exception("set_spell_cast_target: only the caster can set this cast's target");
        if (!cast.TargetPending || cast.TargetRole is "TABLE" or "ALL_OTHER_PLAYERS")
            throw Refusals.CastNotAwaitingTarget.Exception("set_spell_cast_target: this cast is not awaiting a target");
        var round = s!.Rounds.First(r => r.Id == roundId);
        if (round.Status != "closed")
            throw Refusals.RoundNotOpenForCasting.Exception("set_spell_cast_target: round is not yet closed for targeting");

        var cardId = s.DeckInstances.First(i => i.Id == cast.CardInstanceId).CardId;
        var stamp = s.SpellCards.First(sc => sc.Id == cardId).Target;
        if (stamp == "OPPONENT" && targetPlayerId == player)
            throw Target("set_spell_cast_target: this card cannot target yourself");
        if (!s.RoundParticipants.Any(p => p.RoundId == roundId && p.PlayerId == targetPlayerId))
            throw Target("set_spell_cast_target: target is not a participant in this round");

        var writes = new List<Write> { new SetCastTarget(castId, targetPlayerId) };
        var afterTarget = SnapshotPatcher.Apply(s, writes);
        if (s.Windows.FirstOrDefault(w => w.RoundId == roundId && w.Layer == 0 && w.Status == "open") is { } window)
        {
            var attachIds = afterTarget.SpellCasts
                .Where(c => c.RoundId == roundId && c.EffectKind == "forced_reroll"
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
        var rows = s.SpellCardEffects.Where(e => e.CardId == held.CardId).ToList();
        var effectRow = rows.Count == 1 ? rows[0] : null;
        // SQL compared a null kind with <> and so let it through, to fail on its tier below.
        if (effectRow is not null && effectRow.EffectKind != "dispel")
            throw Refusals.HeldCardCannotDispel.Exception("end_active_effect: held card cannot end active effects");
        if (card.CastingTime != "A")
            throw Refusals.NotAnActionCard.Exception("end_active_effect: only Action cards can be cast pre-roll");

        JsonElement? ep = effectRow?.EffectParams;
        var tiers = ep.Get("tiers").Items().Where(t => t.ValueKind == JsonValueKind.String).Select(t => t.GetString()!).ToHashSet();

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
            new InsertSpellCast(new SpellCastRow(
                Guid.NewGuid(), roundId, player, held.InstanceId, effect.TargetPlayerId, false, EffectKind.Dispel.ToWire(),
                DomainJson.ToElement(new JsonObject { ["ended_effect_id"] = effectId.ToString() }), null, s.DbNow, null, false, 0,
                null, null, null, null, null, 0, null)),
        };
        writes.AddRange(Compelled.FinishCompelledCast(s, writes, roundId, player, held.InstanceId, dice ?? new RandomDieRoller()));
        return new Decision<bool>(writes, Changed, true);
    }

    /// <summary>Genie in the Teapot names any other non-Epic Action card whose instance is in the
    /// deck; its effect resolves as if played, and the named instance stays where it is.</summary>
    private static SpellCardRow GenieTarget(RoundSnapshot s, CastRequest req, IReadOnlySet<Guid> inDeckCardIds)
    {
        var name = req.InvokedCardName
            ?? throw Choice("cast_spell_card: Genie in the Teapot must name a card");
        var named = s.SpellCards.FirstOrDefault(sc => sc.Name == name)
            ?? throw Choice($"cast_spell_card: no card named {name}");
        if (RoundQueries.GenieRefusalReason(s, named, inDeckCardIds) is { } refusal)
            throw Choice(refusal);
        if (named.Target is "OPPONENT" or "PLAYER" && req.TargetPlayerId is null)
            throw Choice($"cast_spell_card: Genie must choose the target for {name} now");
        return named;
    }

    private static RefusalException Target(string message) => Refusals.InvalidCastTarget.Exception(message);
    private static RefusalException Choice(string message) => Refusals.CastChoiceRequired.Exception(message);

    /// <summary>The cast being built: who, which instance, and the writes so far.</summary>
    private sealed class Caster(RoundSnapshot s, RoundRow round, string player, Func<Guid> newId)
    {
        public List<Write> Writes { get; } = [];
        public Guid Instance { get; set; }
        private Guid RoomId => round.RoomId;

        public bool IsParticipant(string id) => s.RoundParticipants.Any(p => p.RoundId == round.Id && p.PlayerId == id);

        public SpellCardRow Card(Guid id) => s.SpellCards.First(sc => sc.Id == id);

        private int? StoredModifier(string id) => s.RoomPlayers.FirstOrDefault(rp => rp.RoomId == RoomId && rp.PlayerId == id)?.Modifier;

        public Guid Insert(
            string? target, string kind, JsonNode? effectParams, JsonNode? castInputs = null, string? role = null,
            bool pending = false, bool negated = false, Guid? source = null)
        {
            var id = newId();
            Writes.Add(new InsertSpellCast(new SpellCastRow(
                id, round.Id, player, Instance, target, pending, kind, DomainJson.ToElement(effectParams), null, s.DbNow, null, negated, 0,
                role, DomainJson.ToElement(castInputs), null, null, null, 0, source)));
            return id;
        }

        private Guid Insert(string? target, string kind, JsonElement effectParams, JsonNode? castInputs, string? role, bool pending)
        {
            var id = newId();
            Writes.Add(new InsertSpellCast(new SpellCastRow(
                id, round.Id, player, Instance, target, pending, kind, effectParams.Clone(), null, s.DbNow, null, false, 0,
                role, DomainJson.ToElement(castInputs), null, null, null, 0, null)));
            return id;
        }

        private void Persist(string target, Guid cardId, string kind, JsonElement? effectParams, Guid castId)
        {
            if (ActiveEffectPersistence.Record(s, Writes, RoomId, player, target, cardId, kind, effectParams, castId) is { } effect)
                Writes.Add(effect);
        }

        public void FinishCompelled(IDieRoller dice) =>
            Writes.AddRange(Compelled.FinishCompelledCast(s, Writes, round.Id, player, Instance, dice));

        /// <summary>#318: Stir the Pot swaps two other players' d20s; Steaming Mug Bond (min) and
        /// Tea for Two (max) link the caster with an explicit target.</summary>
        public Guid PairTransform(string name, IReadOnlyList<string>? chosen, string? target)
        {
            if (name == "Stir the Pot")
            {
                if (chosen?.Count != 2) throw Target("cast_spell_card: Stir the Pot requires exactly two chosen players");
                if (chosen[0] == chosen[1]) throw Target("cast_spell_card: chosen players must be distinct");
                if (chosen.Contains(player)) throw Target("cast_spell_card: Stir the Pot cannot choose yourself");
                if (chosen.Any(p => !IsParticipant(p))) throw Target("cast_spell_card: chosen player is not a participant in this round");
                return Insert(null, "roll_pair_transform", new JsonObject { ["op"] = "swap" },
                    new JsonObject { ["pair"] = new JsonArray(chosen[0], chosen[1]) }, "TABLE");
            }
            if (target is null) throw Target($"cast_spell_card: {name} requires an explicit target");
            if (target == player) throw Target("cast_spell_card: this card cannot target yourself");
            return Insert(target, "roll_pair_transform", new JsonObject { ["op"] = name == "Steaming Mug Bond" ? "min" : "max" },
                new JsonObject { ["pair"] = new JsonArray(player, target) }, "TARGET");
        }

        /// <summary>#343: round-scoped modifier snapshots, with #344's ward blocks. A blocked cast
        /// still spends the card; its rows go in negated with the block marker.</summary>
        public Guid ModifierSnapshot(string name, string? target)
        {
            if (target is null) throw Target("cast_spell_card: this card requires a target chosen at cast time");
            var tm = StoredModifier(target) ?? 0;
            JsonObject Marker(WardHit w, int before, int after) => WardBlockMarker(w.CastId, w.CardName, target, before, after);

            if (name == "Bes-Tea")
            {
                var ward = WardRules.FindBlockCopy(s, round.Id, target);
                var inputs = new JsonObject { ["source_modifier"] = tm };
                if (ward is { } w) Merge(inputs, Marker(w, StoredModifier(player) ?? 0, tm));
                return Insert(player, "set_modifier", new JsonObject { ["value"] = tm }, inputs, "CASTER", negated: ward is not null);
            }

            var steal = name == "Tea Leaf" ? tm : (int)Math.Floor(tm / 2.0);
            var gate = steal > 0 ? Gate(target) : null;
            var targetInputs = new JsonObject { ["stolen_amount"] = steal };
            if (gate is { } g) Merge(targetInputs, Marker(g, tm, name == "Tea Leaf" ? 0 : tm - steal));
            var blocked = gate is not null;

            var first = name == "Tea Leaf"
                ? Insert(target, "set_modifier", new JsonObject { ["value"] = 0 }, targetInputs, "TARGET", negated: blocked)
                : Insert(target, "flat_modifier", new JsonObject { ["delta"] = -steal }, targetInputs, "TARGET", negated: blocked);
            Insert(player, "flat_modifier", new JsonObject { ["delta"] = steal }, new JsonObject { ["stolen_amount"] = steal },
                "CASTER", negated: blocked);
            return first;
        }

        /// <summary>#342: the caster's and target's modifiers swap for the rest of the day, unless
        /// the losing side holds a negative modifier ward (#344).</summary>
        public Guid ChaingeOfHeart(string? target)
        {
            if (target is null) throw Target("cast_spell_card: Chai-nge of Heart requires an explicit target");
            var cm = StoredModifier(player) ?? 0;
            var tm = StoredModifier(target) ?? 0;
            (string Loser, int Before, int After)? loss = tm < cm ? (player, cm, tm) : cm < tm ? (target, tm, cm) : null;
            var gate = loss is { } l ? Gate(l.Loser) : null;

            var inputs = new JsonObject { ["caster_modifier"] = cm, ["target_modifier"] = tm };
            var firstInputs = (JsonObject)inputs.DeepClone();
            if (gate is { } g && loss is { } lo) Merge(firstInputs, WardBlockMarker(g.CastId, g.CardName, lo.Loser, lo.Before, lo.After));
            var blocked = gate is not null;

            var first = Insert(player, "persistent_modifier_transfer", new JsonObject { ["delta"] = tm - cm }, firstInputs, negated: blocked);
            Insert(target, "persistent_modifier_transfer", new JsonObject { ["delta"] = cm - tm }, inputs, negated: blocked, source: first);
            return first;
        }

        /// <summary>#342: one anchor cast plus an active effect; the resolver projects the drain each live round.</summary>
        public Guid BitterLeech(string? target, Guid cardId)
        {
            if (target is null) throw Target("cast_spell_card: Bitter Leech requires an explicit target");
            var ep = new JsonObject { ["per_round_delta"] = 1, ["direction"] = "caster_gains" };
            var id = Insert(target, EffectKind.PersistentModifierTransfer.ToWire(), ep, new JsonObject());
            Persist(target, cardId, EffectKind.PersistentModifierTransfer.ToWire(), DomainJson.ToElement(ep), id);
            return id;
        }

        /// <summary>#438: pins the victim's held card; it moves only when the round finalizes.</summary>
        public Guid TeaHeist(string? target)
        {
            if (target is null) throw Target("cast_spell_card: Tea Heist requires an explicit target");
            var stolen = s.DeckInstances.FirstOrDefault(i => i.HeldByPlayer == target && i.Location == "held")
                ?? throw Refusals.HeistTargetEmptyHand.Exception("cast_spell_card: that player is not holding a card to steal");
            return Insert(target, "card_heist", new JsonObject(), new JsonObject { ["stolen_instance_id"] = stolen.Id.ToString() }, "TARGET");
        }

        /// <summary>WILD: one of six branches by a d6 at cast time.</summary>
        public Guid WildBrewSurge(IDieRoller dice, string? requestedTarget)
        {
            var branch = dice.Roll(6);
            var result = new JsonObject();
            switch (branch)
            {
                case 1:
                    Writes.Add(new ResetRoomModifiers(RoomId));
                    break;
                case 2:
                    Insert(player, "persistent_modifier_transfer", new JsonObject { ["delta"] = 3 }, new JsonObject());
                    result = new JsonObject { ["delta"] = 3 };
                    break;
                case 3:
                    var others = s.RoomPlayers.Where(rp => rp.RoomId == RoomId && rp.PlayerId != player)
                        .Select(rp => rp.PlayerId).Order(StringComparer.Ordinal).ToList();
                    if (others.Count > 0)
                    {
                        var other = others[dice.Roll(others.Count) - 1];
                        SwapPair(player, other);
                        result = new JsonObject { ["swapped_with"] = other };
                    }
                    break;
                case 4:
                    Insert(null, "forced_reroll", new JsonObject(), role: "TABLE", pending: true);
                    break;
                case 5:
                    var ranked = s.RoundParticipants.Where(p => p.RoundId == round.Id)
                        .Select(p => (p.PlayerId, Mod: StoredModifier(p.PlayerId)))
                        .Where(p => p.Mod is not null)
                        .ToList();
                    if (ranked.Count > 0)
                    {
                        var high = ranked.OrderByDescending(p => p.Mod).ThenBy(p => p.PlayerId, StringComparer.Ordinal).First().PlayerId;
                        var low = ranked.OrderBy(p => p.Mod).ThenBy(p => p.PlayerId, StringComparer.Ordinal).First().PlayerId;
                        if (high != low)
                        {
                            SwapPair(high, low);
                            result = new JsonObject { ["swapped"] = new JsonArray(high, low) };
                        }
                    }
                    break;
                default:
                    // Branch 6: the caster chooses the tea maker, now or once the round closes.
                    var chosen = Insert(requestedTarget, "tea_maker_override", new JsonObject { ["mode"] = "chosen" }, role: "WILD",
                        pending: requestedTarget is null);
                    Insert(null, "wild_dispatch", new JsonObject { ["branch"] = 6 }, new JsonObject { ["branch"] = branch });
                    return chosen;
            }
            return Insert(null, "wild_dispatch", result, new JsonObject { ["branch"] = branch });
        }

        /// <summary>_rr_emit_modifier_swap_pair (#311): a sibling persistent_modifier_transfer pair
        /// with a cast-time snapshot of both stored modifiers.</summary>
        private void SwapPair(string p1, string p2)
        {
            var m1 = StoredModifier(p1);
            var m2 = StoredModifier(p2);
            var snapshot = new JsonObject { ["p1_modifier"] = m1, ["p2_modifier"] = m2 };
            var first = Insert(p1, "persistent_modifier_transfer", new JsonObject { ["delta"] = m2 - m1 }, snapshot.DeepClone());
            Insert(p2, "persistent_modifier_transfer", new JsonObject { ["delta"] = m1 - m2 }, snapshot, source: first);
        }

        /// <summary>The generic path: one cast row per spell_card_effects row, in ordinal order.</summary>
        public Guid? EffectRows(Guid cardId, string? target, bool pending, IReadOnlyList<string>? chosen, int? declared, IDieRoller dice)
        {
            Guid? castId = null;
            void First(Guid id) => castId ??= id;

            foreach (var e in s.SpellCardEffects.Where(x => x.CardId == cardId && x.TargetRole != "WILD").OrderBy(x => x.Ordinal))
            {
                if (e.EffectKind == "declared_number_tea_maker")
                {
                    if (declared is not (>= 1 and <= 20))
                        throw Refusals.InvalidDeclaredNumber.Exception("cast_spell_card: this card requires a declared number between 1 and 20");
                    var ep = new JsonObject { ["number"] = declared };
                    var id = Insert(null, e.EffectKind, ep, role: e.TargetRole);
                    // The sentinel lives for its own cast round only (#310).
                    Writes.Add(new InsertActiveEffect(RoomId, player, player, id, cardId, e.EffectKind, ep.ToJsonString(), 1));
                    First(id);
                    continue;
                }

                switch (e.TargetRole)
                {
                    case "TABLE" or "ALL_OTHER_PLAYERS" when EffectKinds.IsTableFanOut(e.EffectKind):
                        // Fanned out to the final roster when the round closes.
                        First(Insert(null, e.EffectKind, e.EffectParams, null, e.TargetRole, pending: true));
                        continue;
                    case "TABLE" or "ALL_OTHER_PLAYERS":
                        // Kettle Crash (#285) is persistent, so it resets live at cast time.
                        if (e.EffectKind == "reset_persistent_modifier") Writes.Add(new ResetRoomModifiers(RoomId));
                        First(Insert(null, e.EffectKind, e.EffectParams, null, e.TargetRole, pending: false));
                        continue;
                    case "CHOSEN_PLAYERS":
                        var picks = chosen ?? [];
                        var max = ((JsonElement?)e.EffectParams).Int("max_targets") ?? picks.Count;
                        if (picks.Count > max)
                            throw Target($"cast_spell_card: this card can only target up to {max} players");
                        foreach (var p in picks)
                        {
                            // #312: a chosen-player die rolls now; its total keeps the cast out of the Pending Spell Dice.
                            JsonObject? inputs = e.EffectKind == "dice_modifier"
                                ? new JsonObject { ["dice_roll"] = DiceSpec.Parse(((JsonElement?)e.EffectParams).Text("dice"), "cast_spell_card").Roll(dice) }
                                : null;
                            var id = Insert(p, e.EffectKind, e.EffectParams, inputs, e.TargetRole, pending: false);
                            First(id);
                            Persist(p, cardId, e.EffectKind, e.EffectParams, id);
                        }
                        continue;
                }

                var rowTarget = e.TargetRole == "CASTER" ? player : target;
                var rowPending = e.TargetRole != "CASTER" && pending;
                var rowId = Insert(rowTarget, e.EffectKind, e.EffectParams, null, e.TargetRole, rowPending);
                First(rowId);
                if (rowTarget is not null) Persist(rowTarget, cardId, e.EffectKind, e.EffectParams, rowId);
            }
            return castId;
        }

        private WardHit? Gate(string target) =>
            WardRules.FindHit(s, round.Id, target, "modifier", "negative", beforeSeq: null);
    }

    /// <summary>_rr_ward_block_marker (#344): the cast_inputs stamp on a ward-blocked transfer or
    /// snapshot cast, which the resolver's Pre-pass renders as one <c>warded</c> step.</summary>
    public static JsonObject WardBlockMarker(Guid wardCastId, string wardCardName, string wardTarget, int before, int after) =>
        DomainJson.ToJsonObject(new WardBlockMarker(wardCastId, wardCardName, wardTarget, before, after));

    private static void Merge(JsonObject into, JsonObject from)
    {
        foreach (var (k, v) in from) into[k] = v?.DeepClone();
    }
}
