using System.Text.Json;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Resolver.Phases;

internal sealed record ImmuneEntry(Guid AeId, string CasterId, string CardName, bool OverrideProof, string? Mode);

internal sealed class Phase5TeaMaker : EvalPhase
{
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
                var matches = ctx.S.Rolls
                    .Where(r => r.RoundId == ctx.RoundId && r.Layer == 0 && r.Value == number)
                    .OrderBy(r => r.PlayerId, StringComparer.Ordinal).ToList();
                var hit = matches.FirstOrDefault(r => Candidate(r.PlayerId));
                if (hit is not null)
                {
                    brewer = hit.PlayerId;
                    brewerSource = "declared_number";
                    ctx.Emit("declared_number_tea_maker", new SourceCast(null, e.Id, card.Name, e.CasterId), brewer,
                        TraceValue.Status("pending"), TraceValue.Status("brewer"));
                    break;
                }
                foreach (var m in matches.Where(r => !Candidate(r.PlayerId)))
                    EmitImmunitySkip(ctx, immune, m.PlayerId, "declared_number", card.Name);
            }
        }

        var passedOver = new List<PassedOverRoller>();
        if (brewer is null)
        {
            var winner = default(WorkingCast);
            var winnerCard = default(SpellCardRow);
            var winnerGain = default(int?);
            var winnerCreatesDebt = false;
            var winnerLive = false;
            var target = default(string);

            foreach (var c in ctx.Casts
                         .Where(c => c.EffectKind == EffectKind.TeaMakerOverride.ToWire()
                             && (!c.Negated || (c.CastInputs.Has("revolt_pick_abandoned") && !ctx.HasCounters)))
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
                passedOver = [];
                target = null;

                if (mode == "prev_round_highest")
                {
                    var drip = RoundQueries.LastDripTarget(ctx.S, ctx.RoundId, ctx.IsPreview, ctx.ClrRows);
                    target = drip.TargetPlayerId;
                    passedOver = [.. drip.PassedOver];
                    if (target is null)
                    {
                        inertAfter = "no effect";
                        var extra = new Dictionary<string, object?> { ["outcome"] = "no-op", ["override_reason"] = drip.Reason };
                        if (passedOver.Count > 0) extra["passed_over"] = DomainJson.ToElement(passedOver);
                        inertExtra = JsonSerializer.SerializeToElement(extra);
                    }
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
                    var targetRoll = ctx.FindRoller(chosen)?.Roll;
                    var casterRoll = ctx.FindRoller(c.CasterId)?.Roll;
                    target = chosen;
                    if (!(targetRoll < casterRoll))
                    {
                        inertAfter = "condition not met";
                        inertExtra = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
                        {
                            ["outcome"] = "no-op", ["override_reason"] = "condition_not_met",
                            ["override_condition"] = condition, ["target_roll"] = targetRoll, ["caster_roll"] = casterRoll,
                        });
                    }
                }
                else if (mode is "highest_roll" or "highest_modifier")
                {
                    var tiedForPick = mode == "highest_roll" ? HighestRollers(ctx) : HighestModifiers(ctx);
                    // An immune player can't be picked, except the Earl, who passes the title on and brews.
                    bool Pickable(string pid) => Candidate(pid) || (immune[pid].Mode == "earl" && c.CasterId != pid);
                    var pickable = tiedForPick.Where(Pickable).ToList();
                    var contenders = TeaMakerRolloffs.Contenders(ctx.S, ctx.RoundId, pickable);
                    if (contenders.Count > 1)
                    {
                        HoldRolloff(ctx, c, mode == "highest_roll" ? OverridePick.Roll : OverridePick.Modifier, contenders);
                        return;
                    }
                    target = contenders.FirstOrDefault() ?? tiedForPick.FirstOrDefault();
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
                            ? [("picked_by", pickedBy)]
                            : passedOver.Count > 0
                                ? [("passed_over", DomainJson.ToElement(passedOver))]
                                : RolloffExtras(ctx));
                }
            }
        }

        if (brewer is null)
        {
            tied = PickLowest(ctx.Rollers);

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
                    tied = PickLowest(pool);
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
                var lineup = ctx.Rollers.Where(r => r.PlayerId == brewer || Candidate(r.PlayerId)).ToList();
                var minLineup = ctx.HasRoller(brewer) ? 3 : 2;
                List<string>? opponents = null;
                if (lineup.Count >= minLineup)
                {
                    var ordered = lineup.OrderBy(r => r.Roll).ThenBy(r => r.ComposedModifier).ToList();
                    if (ordered.Count >= 2)
                    {
                        var second = ordered[1];
                        var found = ordered.Where(r => r.PlayerId != brewer
                                && r.Roll == second.Roll && r.ComposedModifier == second.ComposedModifier)
                            .Select(r => r.PlayerId).OrderBy(p => p, StringComparer.Ordinal).ToList();
                        opponents = found.Count > 0 ? found : null;
                    }
                }

                ctx.Emit("named_tea_maker_rolloff", new SourceCast(rolloffCast.Id, null, rolloffCard.Name, rolloffCast.CasterId), brewer,
                    TraceValue.Status("brewer"), TraceValue.Status(opponents is not null ? "rolloff" : "no effect"),
                    opponents is not null
                        ? [("rolloff_opponent_ids", JsonSerializer.SerializeToElement(opponents))]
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

    /// <summary>The highest total (d20 plus modifier), except that a natural 20 beats any other roll and a
    /// natural 1 loses to any other roll, whatever their modifiers.</summary>
    private static List<string> HighestRollers(EvalContext ctx)
    {
        static (int Natural, decimal Total) Rank(RollerState r) => r switch
        {
            { Roll: 20 } => (1, 0),
            { Roll: 1, DiceReduced: false } => (-1, 0),
            _ => (0, r.Roll + r.ComposedModifier),
        };
        var top = ctx.Rollers.Select(Rank).DefaultIfEmpty().Max();
        return [.. ctx.Rollers.Where(r => Rank(r) == top).Select(r => r.PlayerId).Order(StringComparer.Ordinal)];
    }

    private static List<string> HighestModifiers(EvalContext ctx)
    {
        var raw = ctx.S.Rolls.Where(r => r.RoundId == ctx.RoundId && r.Layer == 0)
            .OrderByDescending(r => r.ModifierSnapshot).ThenBy(r => r.PlayerId, StringComparer.Ordinal).ToList();
        var pool = raw.Where(r => !ctx.SkipMap.ContainsKey(r.PlayerId)).ToList();
        if (pool.Count == 0) pool = raw;
        else if (ctx.SkipMap.ContainsKey(raw[0].PlayerId)) Rules.EmitTargetingSkip(ctx, raw[0].PlayerId);
        return [.. pool.Where(r => r.ModifierSnapshot == pool[0].ModifierSnapshot).Select(r => r.PlayerId)];
    }

    private static void HoldRolloff(EvalContext ctx, WorkingCast cast, OverridePick pick, IReadOnlyList<string> contenders)
    {
        var lastLayer = ctx.S.RoundLayerParticipants.Where(p => p.RoundId == ctx.RoundId).Select(p => p.Layer).DefaultIfEmpty(0).Max();
        ctx.Outcome = "rolloff";
        ctx.TiedPlayers = [.. contenders];
        ctx.PendingRolloff = new PendingTeaMakerRolloff(cast.CardInstanceId, cast.CasterId,
            [.. TeaMakerRolloffs.Of(ctx.S, ctx.RoundId), new TeaMakerRolloffLayer(pick, lastLayer + 1)]);
    }

    private static (string, object?)[] RolloffExtras(EvalContext ctx)
    {
        var held = TeaMakerRolloffs.Of(ctx.S, ctx.RoundId)
            .Select(r => new TeaMakerRolloffTrace(r.Pick, r.Layer, Rules.RolloffRolls(ctx, r.Layer))).ToList();
        return held.Count == 0 ? [] : [(TeaMakerRolloffs.InputsKey, DomainJson.ToElement(held))];
    }

    private static List<string> PickLowest(IReadOnlyList<RollerState> rollers) =>
        RoundQueries.PickLowest(
            rollers.Select(r => new RollEntry(r.PlayerId, r.Roll, r.ComposedModifier, r.DiceReduced)).ToList());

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
