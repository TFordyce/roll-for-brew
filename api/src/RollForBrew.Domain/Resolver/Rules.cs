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

    public static string Polarity(decimal before, decimal after) =>
        after > before ? "positive" : after < before ? "negative" : "neutral";

    public static WardHit? WardHit(EvalContext ctx, string target, string domain, string polarity, long? beforeSeq) =>
        ctx.WardEffects.Count == 0 ? null
        : WardRules.FindHit(ctx.S, ctx.WardEffects, ctx.AllCasts.ToDictionary(kv => kv.Key, kv => kv.Value.ToRow()),
            ctx.RoundId, target, domain, polarity, beforeSeq);

    /// <summary>Who of <paramref name="tied"/> a card's pick falls on: the lowest once they've rolled off. Null when the
    /// roll-off hasn't been held yet, which holds the round for it, except in a preview.</summary>
    public static string? RollOff(EvalContext ctx, WorkingCast cast, OverridePick pick, IReadOnlyList<string> tied, bool lowestDecides = true)
    {
        var held = TeaMakerRolloffs.Of(ctx.S, ctx.RoundId, cast.CardInstanceId, cast.CasterId);
        var left = CardRolloffs.Narrow(ctx.S, ctx.RoundId, tied, held.Where(r => r.Pick == pick).Select(r => r.Layer), lowestDecides);
        if (left.Count <= 1) return left.FirstOrDefault();
        if (ctx.IsPreview) return null;

        var lastLayer = ctx.S.RoundLayerParticipants.Where(p => p.RoundId == ctx.RoundId).Select(p => p.Layer).DefaultIfEmpty(0).Max();
        ctx.Outcome = "rolloff";
        ctx.TiedPlayers = [.. left];
        ctx.PendingRolloff = new PendingTeaMakerRolloff(cast.CardInstanceId, cast.CasterId, [.. held, new TeaMakerRolloffLayer(pick, lastLayer + 1)]);
        return null;
    }

    /// <summary>The roll-offs that settled a card's pick, as its Trace step reports them.</summary>
    public static (string, object?)[] RolloffExtras(EvalContext ctx, WorkingCast cast, OverridePick pick)
    {
        var held = TeaMakerRolloffs.Of(ctx.S, ctx.RoundId, cast.CardInstanceId, cast.CasterId).Where(r => r.Pick == pick)
            .Select(r => new TeaMakerRolloffTrace(r.Pick, r.Layer, RolloffRolls(ctx, r.Layer))).ToList();
        return held.Count == 0 ? [] : [(TeaMakerRolloffs.InputsKey, DomainJson.ToElement(held))];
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
