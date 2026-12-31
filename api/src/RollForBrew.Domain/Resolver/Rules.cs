using RollForBrew.Domain.Protocols;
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

    private sealed class InvEntry : RoundQueries.IFixpointNode
    {
        public required bool IsCounter { get; init; }
        public required WorkingCast Cast { get; init; }
        public required Guid OwnGroup { get; init; }
        public Guid TargetGroup { get; init; }
        public bool Succeeded { get; init; }
        public bool IsNegated { get; set; }
        public string Kind { get; init; } = "";
        public WorkingCast? Src { get; init; }
        public long Seq => Cast.Seq;
    }

    public static List<Invocation> InvocationResolution(EvalContext ctx)
    {
        var set = new List<InvEntry>();
        foreach (var c in ctx.Casts.Where(c => c.EffectKind == EffectKind.ContestedNegate.ToWire()))
        {
            if (c.ParentCastId is not { } pid || !ctx.AllCasts.TryGetValue(pid, out var tgt) || ctx.CardOfCast(tgt) is not { } tcard) continue;
            var ok = c.CastInputs.Int("dc_d20") is { } d20 && d20 >= (c.CastInputs.Int("dc") ?? RoundQueries.TierDefaultDc(tcard.Tier));
            set.Add(new InvEntry { IsCounter = true, Cast = c, OwnGroup = c.CardInstanceId, TargetGroup = tgt.CardInstanceId, Succeeded = ok });
        }
        foreach (var c in ctx.Casts.Where(c => c.EffectKind is null && (c.CastInputs.Has("copied_cast_id") || c.CastInputs.Has("seized_cast_id"))))
        {
            WorkingCast? src = c.ParentCastId is { } p && ctx.AllCasts.TryGetValue(p, out var s) ? s : null;
            set.Add(new InvEntry
            {
                IsCounter = false, Cast = c, OwnGroup = c.CardInstanceId, Src = src,
                Kind = c.CastInputs.Has("seized_cast_id") ? "seize" : "copy",
            });
        }
        set = set.OrderBy(e => e.Cast.Seq).ToList();
        if (set.Count == 0) return [];

        RoundQueries.ResolveCounterFixpoint(set);

        var negatedGroups = set.Where(d => d.IsCounter && d.Succeeded && !d.IsNegated).Select(d => d.TargetGroup).ToHashSet();
        negatedGroups.UnionWith(set.Where(d => !d.IsCounter && d.IsNegated).Select(d => d.OwnGroup));

        var result = new List<Invocation>();
        foreach (var e in set.Where(e => !e.IsCounter))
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

    public static string IncomingPolarity(string kind, decimal? delta, decimal? multiplier, decimal? setValue, decimal? baseValue) =>
        EffectKinds.TryParse(kind) switch
        {
            EffectKind.FlatModifier or EffectKind.DiceModifier or EffectKind.RollSwap => delta > 0 ? "positive" : delta < 0 ? "negative" : "neutral",
            EffectKind.ModifierMultiplier => multiplier > 1 ? "positive" : multiplier < 1 ? "negative" : "neutral",
            EffectKind.SetModifier => setValue > baseValue ? "positive" : setValue < baseValue ? "negative" : "neutral",
            EffectKind.Advantage or EffectKind.LowestGainsHighestModifier => "positive",
            EffectKind.Disadvantage or EffectKind.ForcedReroll => "negative",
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

    /// <summary>A roll-off Layer's rolls, as a Trace step reports them.</summary>
    public static IReadOnlyList<CardRolloffRoll> RolloffRolls(EvalContext ctx, int layer) =>
        [.. ctx.S.Rolls.Where(r => r.RoundId == ctx.RoundId && r.Layer == layer)
            .OrderBy(r => r.PlayerId, StringComparer.Ordinal).Select(r => new CardRolloffRoll(r.PlayerId, r.Value))];

    public static void EmitTargetingSkip(EvalContext ctx, string player)
    {
        var (aeId, caster) = ctx.SkipMap[player];
        ctx.Emit("targeting_skip", new SourceCast(null, aeId, "Cloud of Cream", caster), player,
            TraceValue.Status("targetable"), TraceValue.Status("skipped"));
    }
}
