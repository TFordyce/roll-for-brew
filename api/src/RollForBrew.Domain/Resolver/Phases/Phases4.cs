using System.Text.Json;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Resolver.Phases;

internal sealed class Phase4aModifiers : EvalPhase
{
    public override string Id => "4a";

    private sealed record Eff(
        long? Ord, DateTimeOffset Ts, string? Target, string Kind, JsonElement? Params, JsonElement? Inputs,
        Guid? CastId, Guid? AeId, string CardName, string Caster);

    public override void Run(EvalContext ctx)
    {
        var rows = new List<Eff>();
        foreach (var c in ctx.Casts.Where(c => !c.TargetPending && !c.Negated && EffectKinds.IsModifier(c.EffectKind)))
            if (ctx.CardOfCast(c) is { DurationRounds: null } card)
                rows.Add(new Eff(c.Seq, c.CastAt, c.TargetPlayerId, c.EffectKind!, c.EffectParams, c.CastInputs, c.Id, null, card.Name, c.CasterId));
        foreach (var e in ctx.LiveEffects.Where(e => EffectKinds.IsModifier(e.EffectKind)))
            if (ctx.Card(e.CardId) is { } card)
                rows.Add(new Eff(null, e.CreatedAt, e.TargetPlayerId, e.EffectKind, e.EffectParams, null, null, e.Id, card.Name, e.CasterId));

        foreach (var row in rows.OrderBy(r => r.Ord is null ? 0 : 1).ThenBy(r => r.Ord ?? 0).ThenBy(r => r.Ts))
        {
            var target = row.CastId is { } cid && ctx.RedirectMap.TryGetValue(cid, out var redirected) ? redirected : row.Target;
            if (!ctx.HasRoller(target)) continue;

            var el = new ModEffect(row.Ord ?? 0, row.Kind, row.CastId, row.AeId, row.CardName, row.Caster, target!,
                Flat: row.Kind switch
                {
                    "flat_modifier" => row.Params.Dec("delta") ?? 0,
                    "dice_modifier" => row.Inputs.Has("dice_roll") ? (row.Inputs.Dec("dice_roll") ?? 0) * (row.Params.Dec("sign") ?? 1) : 0,
                    _ => null,
                },
                Mult: row.Kind == "modifier_multiplier" ? row.Params.Dec("multiplier") ?? 1 : null,
                Set: row.Kind == "set_modifier" ? row.Params.Dec("value") ?? 0 : null,
                Backfire: false, CourageToken: row.Inputs.Has("courage_token_cast_id"));

            if (WardBlocks(ctx, el, target!, row.Ord)) continue;
            ctx.Effects[target!].Add(el);
        }

        if (ctx.HasCounters)
        {
            foreach (var bf in ctx.ClrRows.Where(r => r.CounterBackfired).OrderBy(r => r.CounterSeq))
            {
                var counter = ctx.AllCasts[bf.CounterCastId];
                if (ctx.CardOfCast(counter) is not { } ccard) continue;
                var diceRolls = counter.CastInputs.Read<BackfirePayload>("backfire")?.DiceRolls;
                var parents = ctx.AllCasts.Values
                    .Where(p => p.CardInstanceId == bf.VictimGroup && EffectKinds.IsModifier(p.EffectKind) && !p.IsCourageSpend)
                    .OrderBy(p => p.Seq);
                foreach (var pr in parents)
                {
                    if (!ctx.HasRoller(bf.CounterCaster)) continue;
                    var diceVal = diceRolls is not null && diceRolls.TryGetValue(pr.Id.ToString(), out var dv) ? (decimal)dv : 0m;
                    var el = new ModEffect(bf.CounterSeq, pr.EffectKind!, counter.Id, null, ccard.Name, counter.CasterId, bf.CounterCaster,
                        Flat: pr.EffectKind switch
                        {
                            "flat_modifier" => pr.EffectParams.Dec("delta") ?? 0,
                            "dice_modifier" => diceVal * (pr.EffectParams.Dec("sign") ?? 1),
                            _ => null,
                        },
                        Mult: pr.EffectKind == "modifier_multiplier" ? pr.EffectParams.Dec("multiplier") ?? 1 : null,
                        Set: pr.EffectKind == "set_modifier" ? pr.EffectParams.Dec("value") ?? 0 : null,
                        Backfire: true, CourageToken: false);
                    if (WardBlocks(ctx, el, bf.CounterCaster, bf.CounterSeq)) continue;
                    ctx.Effects[bf.CounterCaster].Add(el);
                }
            }
        }

        foreach (var roller in ctx.Rollers)
        {
            var pid = roller.PlayerId;
            var list = ctx.Effects[pid];
            var after = roller.SnapshotModifier;
            for (var k = 0; k < list.Count; k++)
            {
                var el = list[k];
                var before = after;
                after = Rules.Compose(roller.SnapshotModifier, list.Take(k + 1));
                var extras = el.Backfire ? new (string, object?)[] { ("backfire", true) }
                    : el.CourageToken ? [("courage_token", true)]
                    : [];
                ctx.Emit(el.Kind, new SourceCast(el.CastId, el.ActiveEffectId, el.CardName, el.CasterPlayerId), pid,
                    TraceValue.Modifier(before), TraceValue.Modifier(after), extras);
            }
            roller.ComposedModifier = after;
        }
    }

    private static bool WardBlocks(EvalContext ctx, ModEffect el, string target, long? ord)
    {
        if (ctx.WardEffects.Count == 0) return false;
        var roller = ctx.FindRoller(target)!;
        var hit = Rules.WardHit(ctx, target, "modifier", Rules.ElPolarity(el, roller.SnapshotModifier), ord);
        if (hit is null) return false;

        var wbBefore = roller.SnapshotModifier;
        var wbAfter = Rules.Compose(wbBefore, [el]);
        var extras = new List<(string, object?)>
        {
            ("blocked_cast_id", el.CastId), ("ward_cast_id", hit.CastId), ("ward_card_name", hit.CardName),
            ("target", target), ("would_be_before", wbBefore), ("would_be_after", wbAfter), ("outcome", "blocked"),
        };
        if (el.Backfire) extras.Add(("backfire", true));
        ctx.Emit("warded", new SourceCast(el.CastId, el.ActiveEffectId, el.CardName, el.CasterPlayerId), target,
            TraceValue.Modifier(wbBefore), TraceValue.Modifier(wbAfter), [.. extras]);
        return true;
    }
}

internal sealed class Phase4cLowestGainsHighest : EvalPhase
{
    public override string Id => "4c";
    public override void Run(EvalContext ctx)
    {
        if (ctx.Rollers.Count == 0) return;
        var cast = ctx.Casts
            .Where(c => c.EffectKind == EffectKind.LowestGainsHighestModifier.ToWire() && !c.Negated && c.ReactionWindowId is not null
                && ctx.CardOfCast(c) is not null)
            .OrderBy(c => c.Seq)
            .FirstOrDefault();
        if (cast is null) return;
        var card = ctx.CardOfCast(cast)!;

        var lowestRoll = ctx.Rollers.Min(r => r.Roll);
        var order = ctx.Rollers
            .OrderByDescending(r => r.Roll)
            .ThenBy(r => r.PlayerId, StringComparer.Ordinal)
            .ToList();
        var plainHigh = order[0];
        var high = order.FirstOrDefault(r => !ctx.SkipMap.ContainsKey(r.PlayerId)) ?? plainHigh;
        var highComposed = high.ComposedModifier;

        if (plainHigh != high && ctx.SkipMap.ContainsKey(plainHigh.PlayerId))
            Rules.EmitTargetingSkip(ctx, plainHigh.PlayerId);

        var natural = ctx.Rollers
            .Where(r => r.Roll == lowestRoll)
            .OrderBy(r => r.PlayerId, StringComparer.Ordinal)
            .Select(r => r.PlayerId)
            .ToList();

        List<string> beneficiaries;
        if (ctx.SkipMap.Count == 0 || !natural.Any(ctx.SkipMap.ContainsKey))
        {
            beneficiaries = natural;
        }
        else
        {
            beneficiaries = ctx.Rollers
                .Where(r => !ctx.SkipMap.ContainsKey(r.PlayerId))
                .OrderBy(r => r.Roll)
                .ThenBy(r => r.PlayerId, StringComparer.Ordinal)
                .Select(r => r.PlayerId)
                .Take(natural.Count)
                .ToList();
            if (beneficiaries.Count == 0) beneficiaries = natural;
        }

        foreach (var pid in natural)
            if (ctx.SkipMap.ContainsKey(pid) && !beneficiaries.Contains(pid))
                Rules.EmitTargetingSkip(ctx, pid);

        foreach (var pid in beneficiaries)
        {
            var roller = ctx.FindRoller(pid)!;
            var src = new SourceCast(cast.Id, null, card.Name, cast.CasterId);
            var hit = Rules.WardHit(ctx, pid, "modifier", "positive", cast.Seq);
            if (hit is not null)
            {
                ctx.Emit("warded", src, pid, TraceValue.Modifier(roller.ComposedModifier), TraceValue.Modifier(roller.ComposedModifier),
                    ("blocked_cast_id", cast.Id), ("ward_cast_id", hit.CastId), ("ward_card_name", hit.CardName),
                    ("target", pid), ("would_be_before", roller.ComposedModifier), ("would_be_after", highComposed), ("outcome", "blocked"));
                continue;
            }

            var before = roller.ComposedModifier;
            roller.ComposedModifier = highComposed;
            ctx.Emit("lowest_gains_highest_modifier", src, pid, TraceValue.Modifier(before), TraceValue.Modifier(highComposed));
        }
    }
}

internal sealed class Phase4bPreBitterLeech : EvalPhase
{
    public override string Id => "4b-pre";

    public override void Run(EvalContext ctx)
    {
        foreach (var e in ctx.LiveEffects
                     .Where(e => e.EffectKind == EffectKind.PersistentModifierTransfer.ToWire() && ((JsonElement?)e.EffectParams).Has("per_round_delta"))
                     .OrderBy(e => e.CreatedAt).ThenBy(e => e.Id, DomainJson.UuidOrder))
        {
            if (!ctx.AllCasts.TryGetValue(e.SourceCastId, out var src)) continue;
            if (ctx.AllCasts.Values.Any(t => t.RoundId == ctx.RoundId && t.SourceCastId == e.SourceCastId
                    && t.CastInputs.Flag("bitter_leech_tick") && t.Generation == ctx.Gen))
                continue;

            var delta = ((JsonElement?)e.EffectParams).Dec("per_round_delta") ?? 1;
            var victim = e.TargetPlayerId;
            ctx.AddCast(seq => Tick(ctx, seq, src, e, victim, -delta));
            if (ctx.S.RoundParticipants.Any(p => p.RoundId == ctx.RoundId && p.PlayerId == e.CasterId))
                ctx.AddCast(seq => Tick(ctx, seq, src, e, e.CasterId, delta));
        }

        foreach (var g in ctx.AllCasts.Values
                     .Where(t => t.RoundId == ctx.RoundId && t.CastInputs.Flag("bitter_leech_tick")
                         && (((JsonElement?)t.EffectParams).Dec("delta") ?? 0) < 0 && t.Generation == ctx.Gen)
                     .GroupBy(t => (t.SourceCastId!.Value, t.TargetPlayerId!))
                     .OrderBy(g => g.Key.Item1, DomainJson.UuidOrder).ThenBy(g => g.Key.Item2, StringComparer.Ordinal))
        {
            var victim = g.Key.Item2;
            if (!ctx.HasRoller(victim)) continue;
            var ward = Rules.WardHit(ctx, victim, "modifier", "negative", null);
            if (ward is null) continue;

            foreach (var t in ctx.AllCasts.Values.Where(t => t.RoundId == ctx.RoundId && t.SourceCastId == g.Key.Item1
                         && t.CastInputs.Flag("bitter_leech_tick") && t.Generation == ctx.Gen))
                t.Negated = true;

            var before = RoundQueries.BaseModifier(ctx.S, ctx.RoomId, victim) + RoundQueries.SpellModifierDelta(ctx.S, ctx.RoomId, victim, ctx.RoundId);
            ctx.Emit("warded", new SourceCast(null, null, "Bitter Leech", null), victim,
                TraceValue.Modifier(before), TraceValue.Modifier(before),
                ("blocked_cast_id", null), ("ward_cast_id", ward.CastId), ("ward_card_name", ward.CardName),
                ("target", victim), ("would_be_before", before), ("would_be_after", before - 1), ("outcome", "blocked"));
        }
    }

    private static WorkingCast Tick(EvalContext ctx, long seq, WorkingCast src, ActiveEffectRow e, string target, decimal delta) => new()
    {
        // Round-scoped like rfb-dice-tick: an unscoped salt collides across the
        // rounds a persistent effect lives through.
        Id = Ids.Deterministic($"rfb-bitter-leech-tick:{ctx.RoundId}:{e.SourceCastId}:{target}:{ctx.Gen}"),
        RoundId = ctx.RoundId, CasterId = e.CasterId, CardInstanceId = src.CardInstanceId, TargetPlayerId = target,
        EffectKind = EffectKind.PersistentModifierTransfer.ToWire(),
        EffectParams = JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["delta"] = delta }),
        CastAt = ctx.S.DbNow, Seq = seq,
        CastInputs = JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["bitter_leech_tick"] = true }),
        SourceCastId = e.SourceCastId, Generation = ctx.Gen, Synthesized = true,
    };
}

internal sealed class Phase4bPersistentModifiers : EvalPhase
{
    public override string Id => "4b";
    public override void Run(EvalContext ctx)
    {
        var targets = ctx.Casts
            .Where(c => EffectKinds.IsPersistentTransfer(c.EffectKind) && c.TargetPlayerId is not null)
            .Select(c => c.TargetPlayerId!)
            .Distinct()
            .OrderBy(t => t, StringComparer.Ordinal);

        foreach (var pid in targets)
        {
            var running = RoundQueries.BaseModifier(ctx.S, ctx.RoomId, pid) + RoundQueries.SpellModifierDelta(ctx.S, ctx.RoomId, pid, ctx.RoundId);
            foreach (var c in ctx.Casts.Where(c => c.TargetPlayerId == pid && EffectKinds.IsPersistentTransfer(c.EffectKind)
                         && !c.Negated && ((JsonElement?)c.EffectParams).Has("delta") && c.Generation == ctx.Gen))
            {
                if (ctx.CardOfCast(c) is not { } card) continue;
                var delta = ((JsonElement?)c.EffectParams).Dec("delta") ?? 0;
                var before = running;
                running += delta;
                ctx.Emit(c.EffectKind!, new SourceCast(c.Id, null, card.Name, c.CasterId), pid,
                    TraceValue.Modifier(before), TraceValue.Modifier(running),
                    ("delta", delta), ("rest_of_day", true));
            }
            ctx.RoomPlayerModifierWrites[pid] = (int)Math.Round(running, MidpointRounding.AwayFromZero);
        }
    }
}
