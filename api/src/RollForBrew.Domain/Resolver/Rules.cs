using RollForBrew.Domain.Queries;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Domain.Resolver;

internal sealed record Invocation(
    Guid CastId, string Kind, long Seq, string Caster, bool Negated, Guid? SourceParentCastId, Guid? SourceGroup,
    string? SourceCaster, bool SourceBroken, Guid? WardCastId, string? WardCardName);

internal static class Rules
{
    public static List<ClrRow> CastLogResolution(EvalContext ctx) =>
        RoundQueries.CastLogResolution(
            ctx.Casts.Select(c => c.ToRow()),
            ctx.AllCasts.ToDictionary(kv => kv.Key, kv => kv.Value.ToRow()),
            ctx.CardOfInstance);

    public static List<RollExemption> RollExemptions(EvalContext ctx, List<ClrRow> clr)
    {
        // A counter can itself be countered until the window closes. Only a preview can run
        // before that; a finalizing round's window has closed, or it never had one.
        var effectiveClr = ctx.IsPreview && !ctx.Layer0WindowClosed ? (IReadOnlyList<ClrRow>)[] : clr;
        return RoundQueries.RollExemptions(ctx.S, ctx.RoundId, ctx.Casts.Select(c => c.ToRow()), ctx.CardOfInstance, effectiveClr);
    }

    private sealed class InvEntry
    {
        public required string RowKind; public required WorkingCast Cast; public required Guid OwnGroup;
        public Guid TargetGroup; public bool Succeeded; public bool IsNegated;
        public string Kind = ""; public WorkingCast? Src;
    }

    public static List<Invocation> InvocationResolution(EvalContext ctx)
    {
        var set = new List<InvEntry>();
        foreach (var c in ctx.Casts.Where(c => c.EffectKind == "contested_negate"))
        {
            if (c.ParentCastId is not { } pid || !ctx.AllCasts.TryGetValue(pid, out var tgt) || ctx.CardOfCast(tgt) is not { } tcard) continue;
            var ok = c.CastInputs.Int("dc_d20") is { } d20 && d20 >= (c.CastInputs.Int("dc") ?? RoundQueries.TierDefaultDc(tcard.Tier));
            set.Add(new InvEntry { RowKind = "counter", Cast = c, OwnGroup = c.CardInstanceId, TargetGroup = tgt.CardInstanceId, Succeeded = ok });
        }
        foreach (var c in ctx.Casts.Where(c => c.EffectKind is null && (c.CastInputs.Has("copied_cast_id") || c.CastInputs.Has("seized_cast_id"))))
        {
            WorkingCast? src = c.ParentCastId is { } p && ctx.AllCasts.TryGetValue(p, out var s) ? s : null;
            set.Add(new InvEntry
            {
                RowKind = "invocation", Cast = c, OwnGroup = c.CardInstanceId, Src = src,
                Kind = c.CastInputs.Has("seized_cast_id") ? "seize" : "copy",
            });
        }
        set = set.OrderBy(e => e.Cast.Seq).ToList();
        if (set.Count == 0) return [];

        for (var pass = 1; pass <= 2 * set.Count + 2; pass++)
        {
            var changed = false;
            foreach (var c in set)
            {
                var neg = set.Any(d => d.RowKind == "counter" && d.TargetGroup == c.OwnGroup
                    && d.Cast.Seq > c.Cast.Seq && d.Succeeded && !d.IsNegated);
                if (neg != c.IsNegated) { c.IsNegated = neg; changed = true; }
            }
            if (!changed) break;
        }

        var negatedGroups = set.Where(d => d.RowKind == "counter" && d.Succeeded && !d.IsNegated).Select(d => d.TargetGroup).ToHashSet();
        negatedGroups.UnionWith(set.Where(d => d.RowKind == "invocation" && d.IsNegated).Select(d => d.OwnGroup));

        var result = new List<Invocation>();
        foreach (var e in set.Where(e => e.RowKind == "invocation"))
        {
            var srcGroup = e.Src?.CardInstanceId;
            var srcCaster = e.Src?.CasterId;
            var ward = srcCaster is not null ? WardRules.FindBlockCopy(ctx.S, ctx.LiveEffects, srcCaster) : null;
            result.Add(new Invocation(
                e.Cast.Id, e.Kind, e.Cast.Seq, e.Cast.CasterId, e.IsNegated, e.Cast.ParentCastId, srcGroup, srcCaster,
                srcGroup is null || negatedGroups.Contains(srcGroup.Value), ward?.CastId, ward?.CardName));
        }
        return result;
    }

    public static string IncomingPolarity(string kind, decimal? delta, decimal? multiplier, decimal? setValue, decimal? baseValue) => kind switch
    {
        "flat_modifier" or "dice_modifier" or "roll_swap" => delta > 0 ? "positive" : delta < 0 ? "negative" : "neutral",
        "modifier_multiplier" => multiplier > 1 ? "positive" : multiplier < 1 ? "negative" : "neutral",
        "set_modifier" => setValue > baseValue ? "positive" : setValue < baseValue ? "negative" : "neutral",
        "advantage" => "positive",
        "disadvantage" or "forced_reroll" => "negative",
        "lowest_gains_highest_modifier" => "positive",
        _ => "neutral",
    };

    public static string ElPolarity(ModEffect el, decimal baseValue) =>
        IncomingPolarity(el.Kind, el.Flat, el.Mult, el.Set, baseValue);

    public static WardHit? WardHit(EvalContext ctx, string target, string domain, string polarity, long? beforeSeq) =>
        ctx.WardEffects.Count == 0 ? null
        : WardRules.FindHit(ctx.S, ctx.WardEffects, ctx.AllCasts.ToDictionary(kv => kv.Key, kv => kv.Value.ToRow()),
            ctx.RoundId, target, domain, polarity, beforeSeq);

    public static decimal Compose(decimal baseValue, IEnumerable<ModEffect> effects)
    {
        decimal? set = null; long setOrd = 0; var haveSet = false;
        decimal mult = 1, flat = 0;
        foreach (var e in effects)
        {
            if (e.Set is { } sv) { if (!haveSet || e.Ord >= setOrd) { set = sv; setOrd = e.Ord; haveSet = true; } }
            else if (e.Mult is { } m) mult *= m;
            else if (e.Flat is { } f) flat += f;
        }
        return set ?? baseValue * mult + flat;
    }

    public static void EmitTargetingSkip(EvalContext ctx, string player)
    {
        var (aeId, caster) = ctx.SkipMap[player];
        ctx.Emit("targeting_skip", new SourceCast(null, aeId, "Cloud of Cream", caster), player,
            TraceValue.Status("targetable"), TraceValue.Status("skipped"));
    }
}
