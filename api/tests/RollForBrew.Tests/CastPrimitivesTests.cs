using RollForBrew.Domain;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Protocols;
using RollForBrew.Domain.Resolver;

namespace RollForBrew.Tests;

public class CastPrimitivesTests
{
    private static readonly Guid RoundId = Guid.Parse("10000000-0000-4000-8000-000000000001");
    private static readonly Guid InstanceId = Guid.Parse("20000000-0000-4000-8000-000000000002");
    private static readonly Guid WindowId = Guid.Parse("30000000-0000-4000-8000-000000000003");
    private static readonly Guid ParentId = Guid.Parse("40000000-0000-4000-8000-000000000004");
    private static readonly Guid SourceId = Guid.Parse("50000000-0000-4000-8000-000000000005");
    private static readonly DateTimeOffset CastAt = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void CastWriter_Emit_populates_canonical_defaults_and_appends_InsertSpellCast()
    {
        var ids = new Queue<Guid>([Guid.Parse("aaaa0000-0000-4000-8000-000000000001"), Guid.Parse("aaaa0000-0000-4000-8000-000000000002")]);
        var writes = new List<Write>();
        var writer = new CastWriter(writes, RoundId, "p-a", InstanceId, CastAt, WindowId, ids.Dequeue);

        var firstId = writer.Emit(
            EffectKind.RollPairTransform,
            targetPlayerId: "p-b",
            effectParams: DomainJson.ToElement(new PairTransformParams("swap")),
            castInputs: DomainJson.ToElement(new PairTransformInputs(["p-a", "p-b"])),
            targetRole: "TARGET");

        var secondId = writer.Emit(
            effectKind: null,
            effectParams: DomainJson.EmptyObject,
            castInputs: DomainJson.ToElement(new SeizeCastInputs(ParentId)),
            targetRole: "CARD",
            parentCastId: ParentId,
            sourceCastId: SourceId,
            negated: true);

        Assert.Equal(2, writes.Count);
        var first = Assert.IsType<InsertSpellCast>(writes[0]).Row;
        Assert.Equal(firstId, first.Id);
        Assert.Equal(RoundId, first.RoundId);
        Assert.Equal("p-a", first.CasterId);
        Assert.Equal(InstanceId, first.CardInstanceId);
        Assert.Equal("p-b", first.TargetPlayerId);
        Assert.False(first.TargetPending);
        Assert.Equal("roll_pair_transform", first.EffectKind);
        Assert.Equal("""{"op":"swap"}""", first.EffectParams!.Value.GetRawText());
        Assert.Equal("""{"pair":["p-a","p-b"]}""", first.CastInputs!.Value.GetRawText());
        Assert.Equal("TARGET", first.TargetRole);
        Assert.Equal(CastAt, first.CastAt);
        Assert.Equal(WindowId, first.ReactionWindowId);
        Assert.False(first.Negated);
        Assert.Equal(0, first.Seq);
        Assert.Equal(0, first.Generation);
        Assert.Null(first.ParentCastId);
        Assert.Null(first.RedirectedToCastId);
        Assert.Null(first.SeizedByCastId);
        Assert.Null(first.CopiedCastId);
        Assert.Null(first.SourceCastId);

        var second = Assert.IsType<InsertSpellCast>(writes[1]).Row;
        Assert.Equal(secondId, second.Id);
        Assert.Null(second.EffectKind);
        Assert.Equal(ParentId, second.ParentCastId);
        Assert.Equal(SourceId, second.SourceCastId);
        Assert.True(second.Negated);
    }

    [Fact]
    public void CastWriter_CreateInsert_supports_one_off_inserts_without_writer_instance()
    {
        var fixedId = Guid.Parse("bbbb0000-0000-4000-8000-000000000001");
        var write = CastWriter.CreateInsert(
            RoundId, "p-a", InstanceId, CastAt, EffectKind.Dispel,
            targetPlayerId: "p-b",
            effectParams: DomainJson.ToElement(new DispelEffectParams(SourceId)),
            targetPending: false,
            id: fixedId);

        Assert.Equal(fixedId, write.Row.Id);
        Assert.Equal("dispel", write.Row.EffectKind);
        Assert.Equal("p-b", write.Row.TargetPlayerId);
        Assert.Null(write.Row.ReactionWindowId);
        Assert.Null(write.Row.CastInputs);
    }

    [Fact]
    public void CardCapabilities_exposes_authoritative_sets_and_predicates()
    {
        Assert.Equal(3, CardCapabilities.InvocationCards.Count);
        Assert.True(CardCapabilities.IsInvocationCard("Saucerer's Apprentice"));
        Assert.True(CardCapabilities.IsInvocationCard("Brew-merang"));
        Assert.True(CardCapabilities.IsInvocationCard("Genie in the Teapot"));
        Assert.False(CardCapabilities.IsInvocationCard("Cold Tea"));
        Assert.False(CardCapabilities.IsInvocationCard(null));

        Assert.Equal(8, CardCapabilities.GenieNotInvokable.Count);
        foreach (var blocked in new[]
                 {
                     "Bes-Tea", "Tea Leaf", "Spillage", "Chai-nge of Heart",
                     "Bitter Leech", "Tea Heist", "Wild Brew Surge", "Kettle Crash",
                 })
            Assert.True(CardCapabilities.IsGenieNotInvokable(blocked));
        Assert.False(CardCapabilities.IsGenieNotInvokable("Cold Tea"));
        Assert.False(CardCapabilities.IsGenieNotInvokable("Genie in the Teapot"));

        Assert.True(CardCapabilities.IsGenie("Genie in the Teapot"));
        Assert.True(CardCapabilities.RequiresTwoOtherParticipants("Stir the Pot"));
        Assert.False(CardCapabilities.RequiresTwoOtherParticipants("Tea for Two"));
        Assert.True(CardCapabilities.RequiresTargetHoldingCard("Tea Heist"));
        Assert.Equal("swap", CardCapabilities.PairTransformOp("Stir the Pot"));
        Assert.Equal("swap", CardCapabilities.PairTransformOp("Brew-tal Swap"));
        Assert.Equal("min", CardCapabilities.PairTransformOp("Steaming Mug Bond"));
        Assert.Equal("max", CardCapabilities.PairTransformOp("Tea for Two"));
        Assert.Null(CardCapabilities.PairTransformOp("Cold Tea"));
        Assert.True(CardCapabilities.IsModifierSnapshotCard("Bes-Tea"));
        Assert.True(CardCapabilities.IsModifierSnapshotCard("Tea Leaf"));
        Assert.True(CardCapabilities.IsModifierSnapshotCard("Spillage"));
        Assert.False(CardCapabilities.IsModifierSnapshotCard("Chai-nge of Heart"));
    }
}
