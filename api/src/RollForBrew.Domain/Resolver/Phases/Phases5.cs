using System.Text.Json;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Resolver.Phases;

internal sealed record ImmuneEntry(Guid AeId, string CasterId, string CardName, bool OverrideProof, string? Mode);

internal sealed class Phase5TeaMaker : EvalPhase
{
    /// <summary>A round of two has no second-lowest roller for Loose Leaf (#431).</summary>
    internal const int LooseLeafNeeds = 3;

    public override string Id => "5";

    public override void Run(EvalContext ctx)
    {
        var debt = RoundQueries.BrewDebtDue(ctx.S, ctx.RoundId, ctx.LiveEffects);
        var immune = ImmunityMap(ctx);
        bool Candidate(string pid) => !immune.ContainsKey(pid);

        string? brewer = null, brewerSource = null;
        var outcome = "brewer";
        int? modifierGain = null;
        List<string>? tied = null;
        EarlTransfer? earlTransfer = null;
        BrewerRecord? brewerRecord = null;
        string? iouDebtor = null, iouCard = null;

        if (debt is not null)
        {
            brewer = debt.DebtorPlayerId;
            brewerSource = "brew_debt";
            brewerRecord = new BrewerRecord("brew_debt", debt.CastId);
            ctx.Emit("brew_debt", new SourceCast(debt.CastId, null, debt.CardName, debt.DebtorPlayerId), brewer,
                TraceValue.Status("owes"), TraceValue.Status("brewer"), ("brew_debt", "paid"));
        }

        if (brewer is null)
        {
            foreach (var e in ctx.LiveEffects.Where(e => e.EffectKind == EffectKind.DeclaredNumberTeaMaker.ToWire())
                         .OrderBy(e => e.CreatedAt).ThenBy(e => e.Id, DomainJson.UuidOrder))
            {
                if (ctx.Card(e.CardId) is not { } card) continue;
                var number = ((JsonElement?)e.EffectParams).Int("number");
                if (number is null) continue;
                var matches = ctx.Rollers.Select(r => r.PlayerId).Where(p => RolledNumber(ctx, p) == number)
                    .Order(StringComparer.Ordinal).ToList();
                var hits = matches.Where(Candidate).ToList();
                if (hits.Count > 0)
                {
                    var declared = ctx.AllCasts[e.SourceCastId];
                    brewer = Rules.RollOff(ctx, declared, OverridePick.Number, hits);
                    if (brewer is null)
                    {
                        ctx.Outcome = "rolloff";
                        return;
                    }
                    brewerSource = "declared_number";
                    ctx.Emit("declared_number_tea_maker", new SourceCast(null, e.Id, card.Name, e.CasterId), brewer,
                        TraceValue.Status("pending"), TraceValue.Status("brewer"), Rules.RolloffExtras(ctx, declared, OverridePick.Number));
                    break;
                }
                foreach (var m in matches)
                    EmitImmunitySkip(ctx, immune, m, "declared_number", card.Name);
            }
        }

        if (brewer is null)
        {
            var winner = default(WorkingCast);
            var winnerCard = default(SpellCardRow);
            var winnerGain = default(int?);
            var winnerCreatesDebt = false;
            var winnerLive = false;
            var target = default(string);
            (string, object?)[] rolloffExtras = [];

            foreach (var c in ctx.Casts
                         .Where(c => c.EffectKind == EffectKind.TeaMakerOverride.ToWire()
                             && (!c.Negated || (c.CastInputs.Has("revolt_pick_abandoned") && !ctx.NegatedGroups.Contains(c.CardInstanceId))))
                         .OrderByDescending(c => c.CastAt).ThenByDescending(c => c.Seq))
            {
                if (ctx.CardOfCast(c) is not { } card) continue;
                var ep = (JsonElement?)c.EffectParams;
                var mode = ep.Text("mode");
                var chosen = ctx.RedirectMap.TryGetValue(c.Id, out var redirected) ? redirected : c.TargetPlayerId;
                var picker = ep.Text("picker");
                var pickAbandoned = c.CastInputs.Has("revolt_pick_abandoned");
                var createsDebt = ep.Flag("creates_brew_debt");
                var gain = ep.Int("modifier_gain")
                    ?? (ep.Int("modifier_gain_multiplier") is { } m ? m * ctx.ParticipantCount : (int?)null)
                    ?? (ep.Flag("no_modifier_gain") ? 0 : (int?)null);

                string? inertAfter = null;
                JsonElement? inertExtra = null;
                target = null;
                rolloffExtras = [];

                if (mode == "prev_round_highest")
                {
                    var drip = RoundQueries.LastDripTarget(ctx.S, ctx.RoundId);
                    target = drip.TargetPlayerId;
                    if (drip.Reason is not null)
                    {
                        inertAfter = "no effect";
                        inertExtra = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
                        {
                            ["outcome"] = "no-op", ["override_reason"] = drip.Reason,
                        });
                    }
                }
                else if (picker == "lowest_roller" && !pickAbandoned && c.TargetPlayerId is null && !ctx.IsPreview
                    && RollRanking.Lowest(Entries(ctx.Rollers)) is { Count: > 0 } lowest)
                {
                    if (Rules.RollOff(ctx, c, OverridePick.Chooser, lowest) is not { } chooser) return;
                    ctx.Outcome = "pick";
                    ctx.PendingPick = new PendingRevoltPick(c.CardInstanceId, c.CasterId, chooser);
                    return;
                }
                else if (picker == "lowest_roller" && (pickAbandoned || c.TargetPlayerId is null))
                {
                    inertAfter = "no effect";
                    inertExtra = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
                    {
                        ["outcome"] = "no-op",
                        ["override_reason"] = pickAbandoned ? "pick_abandoned" : "pick_pending",
                    });
                }
                else if (c.TargetPending)
                {
                    target = null;
                }
                else if (mode == "chosen")
                {
                    target = chosen;
                }
                else if (mode == "conditional_chosen")
                {
                    var condition = ep.Text("condition");
                    if (condition != "target_below_caster")
                        throw new InvalidOperationException($"resolve_round: unsupported conditional_chosen condition {condition}");
                    var targetRoller = ctx.FindRoller(chosen);
                    var casterRoller = ctx.FindRoller(c.CasterId);
                    target = chosen;
                    if (targetRoller is null || casterRoller is null || !RollRanking.IsLower(Entry(targetRoller), Entry(casterRoller)))
                    {
                        inertAfter = "condition not met";
                        inertExtra = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
                        {
                            ["outcome"] = "no-op", ["override_reason"] = "condition_not_met",
                            ["override_condition"] = condition, ["target_roll"] = Counted(targetRoller), ["caster_roll"] = Counted(casterRoller),
                        });
                    }
                }
                else if (mode is "highest_roll" or "highest_modifier")
                {
                    var tiedForPick = mode == "highest_roll" ? RollRanking.Highest(Entries(ctx.Rollers)) : HighestModifiers(ctx, ctx.ModifiersWhenPlayed[c.Id]);
                    // An immune player can't be picked, except the Earl, who passes the title on and brews.
                    bool Pickable(string pid) => Candidate(pid) || (immune[pid].Mode == "earl" && c.CasterId != pid);
                    var pickable = tiedForPick.Where(Pickable).ToList();
                    var pick = mode == "highest_roll" ? OverridePick.Roll : OverridePick.Modifier;
                    target = pickable.Count > 0 ? Rules.RollOff(ctx, c, pick, pickable) : tiedForPick.FirstOrDefault();
                    if (target is null && pickable.Count > 0)
                    {
                        ctx.Outcome = "rolloff";
                        return;
                    }
                    rolloffExtras = Rules.RolloffExtras(ctx, c, pick);
                    if (pickable.Count > 0)
                        foreach (var pid in tiedForPick.Except(pickable))
                            EmitImmunitySkip(ctx, immune, pid, "tea_maker_override", card.Name);
                }
                else
                {
                    throw new InvalidOperationException($"resolve_round: unsupported tea_maker_override mode {mode}");
                }

                if (inertAfter is not null)
                {
                    ctx.Emit("tea_maker_override", new SourceCast(c.Id, null, card.Name, c.CasterId), target,
                        TraceValue.Status("pending"), TraceValue.Status(inertAfter), ExtrasOf(inertExtra!.Value));
                    continue;
                }

                winner = c;
                winnerCard = card;
                winnerGain = gain;
                winnerCreatesDebt = createsDebt;
                winnerLive = !c.TargetPending;
                break;
            }

            if (winnerLive)
            {
                var ep = (JsonElement?)winner!.EffectParams;
                var pickedBy = winner.CastInputs.Text("revolt_picked_by");

                if (target is not null && immune.TryGetValue(target, out var entry) && entry.Mode == "earl"
                    && winner.CasterId != target)
                {
                    earlTransfer = new EarlTransfer(entry.AeId, target, winner.CasterId, winner.Id);
                    ctx.Emit("earl_transfer", new SourceCast(null, entry.AeId, entry.CardName, entry.CasterId), target,
                        TraceValue.Status("earl"), TraceValue.Status("title passed"),
                        ("new_earl_player_id", winner.CasterId), ("forcing_card_name", winnerCard!.Name));
                }

                if (target is not null && earlTransfer is null && !Candidate(target))
                {
                    EmitImmunitySkip(ctx, immune, target, "tea_maker_override", winnerCard!.Name);
                }
                else
                {
                    brewer = target;
                    modifierGain = winnerGain;
                    brewerSource = $"tea_maker_override:{ep.Text("mode")}";
                    if (winnerCreatesDebt && brewer is not null)
                    {
                        brewerRecord = new BrewerRecord("brew_iou", winner.Id);
                        iouDebtor = winner.CasterId;
                        iouCard = winnerCard!.Name;
                    }
                    ctx.Emit("tea_maker_override", new SourceCast(winner.Id, null, winnerCard!.Name, winner.CasterId), brewer,
                        TraceValue.Status("pending"),
                        TraceValue.Status(modifierGain == 0 ? "brewer (no modifier gain)" : "brewer"),
                        pickedBy is not null
                            ? [("picked_by", pickedBy), .. Rules.RolloffExtras(ctx, winner, OverridePick.Chooser)]
                            : rolloffExtras);
                }
            }
        }

        if (brewer is null)
        {
            tied = RollRanking.Lowest(Entries(ctx.Rollers));

            if (immune.Count > 0)
            {
                var pool = ctx.Rollers.Where(r => Candidate(r.PlayerId)).ToList();
                if (pool.Count == 0)
                {
                    tied = ctx.S.RoundParticipants
                        .Where(p => p.RoundId == ctx.RoundId && p.ExcludedAt is null)
                        .Select(p => p.PlayerId).OrderBy(p => p, StringComparer.Ordinal).ToList();
                    ctx.Emit("brewer_immunity", SourceCast.None, null,
                        TraceValue.Status("immune"), TraceValue.Status(tied.Count > 1 ? "tie" : "brewer"),
                        ("immunity_tier", "all_immune"), ("skipped_card_name", null));
                }
                else
                {
                    foreach (var pid in tied.Where(pid => !Candidate(pid)))
                        EmitImmunitySkip(ctx, immune, pid, "lowest_roller", null);
                    tied = RollRanking.Lowest(Entries(pool));
                }
            }

            if (tied.Count > 1)
            {
                outcome = "tie";
                brewerSource = null;
                modifierGain = null;
            }
            else
            {
                // Empty only in a preview: everyone exempt, nobody immune and the override
                // that exempted them countered in a window still open. SQL reads no Tea Maker too.
                brewer = tied.FirstOrDefault();
                brewerSource = "default";
                tied = null;
            }
        }

        if (brewer is not null && debt is null)
        {
            var rolloff = ctx.Casts
                .Where(c => c.EffectKind == EffectKind.NamedTeaMakerRolloff.ToWire() && !c.Negated && c.TargetPlayerId == brewer)
                .OrderBy(c => c.CastAt).ThenBy(c => c.Seq)
                .FirstOrDefault(c => ctx.CardOfCast(c) is not null);
            if (rolloff is { } rolloffCast && ctx.CardOfCast(rolloffCast) is { } rolloffCard)
            {
                // The Earl can be rolled off against, passing the title on if they lose. Anyone else who can't make tea can't be (#727).
                var lineup = Entries(ctx.Rollers.Where(r => r.PlayerId == brewer || Candidate(r.PlayerId) || immune[r.PlayerId].Mode == "earl"));
                List<string>? opponents = ctx.S.RoundParticipants.Count(p => p.RoundId == ctx.RoundId && p.ExcludedAt is null) < LooseLeafNeeds ? null
                    : [.. (lineup is [var only] ? [only.PlayerId] : RollRanking.SecondLowest(lineup)).Where(p => p != brewer)];
                if (opponents is []) opponents = null;
                var earl = opponents?.FirstOrDefault(p => !Candidate(p));

                ctx.Emit("named_tea_maker_rolloff", new SourceCast(rolloffCast.Id, null, rolloffCard.Name, rolloffCast.CasterId), brewer,
                    TraceValue.Status("brewer"), TraceValue.Status(opponents is not null ? "rolloff" : "no effect"),
                    opponents is not null
                        ? [("rolloff_opponent_ids", JsonSerializer.SerializeToElement(opponents)), .. (earl is null ? [] : new (string, object?)[] { ("earl_opponent_id", earl) })]
                        : [("outcome", "no-op"), ("rolloff_reason", "no_second_lowest")]);

                if (opponents is not null)
                {
                    outcome = "rolloff";
                    tied = [brewer, .. opponents];
                    brewer = null;
                    brewerSource = null;
                    modifierGain = null;
                    brewerRecord = null;
                }
            }
        }

        if (brewerRecord?.Source == "brew_iou" && iouDebtor is not null)
        {
            ctx.Emit("brew_debt", new SourceCast(brewerRecord.CastId, null, iouCard, iouDebtor), iouDebtor,
                TraceValue.Status("clear"), TraceValue.Status("owes"), ("brew_debt", "created"));
        }

        ctx.Outcome = brewer is not null ? "brewer" : outcome;
        ctx.BrewerId = brewer;
        ctx.BrewerSource = brewerSource;
        ctx.TiedPlayers = tied;
        ctx.ModifierGain = modifierGain;
        ctx.EarlTransfer = earlTransfer;
        ctx.BrewerRecord = brewerRecord;

        if (ctx.BrewerId is { } w && WardRules.FindEarnedModifierBlock(ctx.S, ctx.WardEffects, w) is { } steep)
        {
            if (ctx.ModifierGain != 0)
                ctx.Emit("warded", new SourceCast(null, null, steep.CardName, null), w,
                    TraceValue.Status("brewer"), TraceValue.Status("brewer (no modifier gain)"),
                    ("blocked_cast_id", null), ("ward_cast_id", steep.CastId), ("ward_card_name", steep.CardName),
                    ("target", w), ("would_be_before", "brewer"), ("would_be_after", "brewer (no modifier gain)"), ("outcome", "blocked"));
            ctx.ModifierGain = 0;
        }
    }

    /// <summary>The number a player's own die last landed on. A reroll counts, but not a die they were given by a flip, a
    /// swap or a link, nor a roll a card fixed for them.</summary>
    private static int? RolledNumber(EvalContext ctx, string player)
    {
        var moves = ctx.Casts.Where(c => !c.Synthesized && !c.CastInputs.Flag("is_copy"))
            .Select(c => (c.Seq, Transform: c.CastInputs.Read<RollTransformPayload>("roll_transform")))
            .SelectMany(m => (m.Transform?.Players ?? []).Where(p => p.PlayerId == player && p.Warded != true)
                .Select(p => (m.Seq, Kind: EffectKinds.TryParse(m.Transform!.Kind), m.Transform.Order, p.Before)))
            .OrderBy(m => m.Order).ThenBy(m => m.Seq).ToList();
        if (moves.Any(m => m.Kind == EffectKind.FixedRoll) && moves.All(m => m.Kind != EffectKind.ForcedReroll)) return null;
        var given = moves.FirstOrDefault(m => m.Kind is EffectKind.RollFlip or EffectKind.RollSwap or EffectKind.RollPairTransform);
        return given.Kind is null ? ctx.S.Rolls.First(r => r.RoundId == ctx.RoundId && r.Layer == 0 && r.PlayerId == player).Value : (int?)given.Before;
    }

    internal static List<string> HighestModifiers(EvalContext ctx, IReadOnlyDictionary<string, decimal> modifiers)
    {
        var raw = ctx.Rollers.OrderByDescending(r => modifiers[r.PlayerId]).ThenBy(r => r.PlayerId, StringComparer.Ordinal).ToList();
        var pool = raw.Where(r => !ctx.SkipMap.ContainsKey(r.PlayerId)).ToList();
        if (pool.Count == 0) pool = raw;
        else if (ctx.SkipMap.ContainsKey(raw[0].PlayerId)) Rules.EmitTargetingSkip(ctx, raw[0].PlayerId);
        return [.. pool.Where(r => modifiers[r.PlayerId] == modifiers[pool[0].PlayerId]).Select(r => r.PlayerId)];
    }

    private static List<RollEntry> Entries(IEnumerable<RollerState> rollers) => [.. rollers.Select(Entry)];

    private static RollEntry Entry(RollerState r) => new(r.PlayerId, r.Roll, r.ComposedModifier, r.DiceReduced);

    /// <summary>The number a roll was compared on: its total, or the die itself for a natural.</summary>
    private static decimal? Counted(RollerState? r) =>
        r is null ? null : r.Roll == 20 || (r.Roll == 1 && !r.DiceReduced) ? r.Roll : r.Roll + r.ComposedModifier;

    private static Dictionary<string, ImmuneEntry> ImmunityMap(EvalContext ctx)
    {
        var map = new Dictionary<string, ImmuneEntry>();
        foreach (var g in ctx.LiveEffects.Where(e => e.EffectKind == EffectKind.BrewerImmunity.ToWire()).GroupBy(e => e.TargetPlayerId))
        {
            ImmuneEntry? pick = null;
            foreach (var e in g.Select(e => (Row: e, Card: ctx.Card(e.CardId)))
                         .Where(x => x.Card is not null)
                         .OrderByDescending(x => ((JsonElement?)x.Row.EffectParams).Flag("override_proof"))
                         .ThenBy(x => ((JsonElement?)x.Row.EffectParams).Text("mode") == "earl")
                         .ThenBy(x => x.Row.CreatedAt).ThenBy(x => x.Row.Id, DomainJson.UuidOrder))
            {
                pick = new ImmuneEntry(e.Row.Id, e.Row.CasterId, e.Card!.Name,
                    ((JsonElement?)e.Row.EffectParams).Flag("override_proof"),
                    ((JsonElement?)e.Row.EffectParams).Text("mode"));
                break;
            }
            if (pick is not null) map[g.Key] = pick;
        }
        return map;
    }

    private static void EmitImmunitySkip(EvalContext ctx, Dictionary<string, ImmuneEntry> immune, string pid, string tier, string? skippedCard)
    {
        var e = immune[pid];
        ctx.Emit("brewer_immunity", new SourceCast(null, e.AeId, e.CardName, e.CasterId), pid,
            TraceValue.Status("brewer"), TraceValue.Status("immune"),
            ("immunity_tier", tier), ("skipped_card_name", skippedCard));
    }

    private static (string, object?)[] ExtrasOf(JsonElement obj) =>
        obj.EnumerateObject().Select(p => (p.Name, (object?)p.Value.Clone())).ToArray();
}
