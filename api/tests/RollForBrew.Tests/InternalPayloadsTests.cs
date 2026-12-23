using System.Text.Json;
using RollForBrew.Domain.Protocols;

namespace RollForBrew.Tests;

public class InternalPayloadsTests
{
    [Fact]
    public void BackfirePayload_with_omitted_extra_dice_and_dice_rolls_deserializes_safely()
    {
        // Matches stored jsonb for a roll_flip backfire (tests/snapshots/inputs/1-nat1-backfire-roll-transforms.input.json).
        JsonElement? castInputs = JsonDocument.Parse("""
            {
              "dc": 5,
              "dc_d20": 1,
              "backfire": {
                "transforms": [
                  { "kind": "roll_flip", "order": 3 }
                ]
              }
            }
            """).RootElement;

        var payload = castInputs.Read<BackfirePayload>("backfire");

        Assert.NotNull(payload);
        Assert.Null(payload.DiceRolls);
        var transform = Assert.Single(payload.Transforms!);
        Assert.Equal("roll_flip", transform.Kind);
        Assert.Equal(3, transform.Order);
        Assert.Null(transform.ExtraDice);
    }

    [Fact]
    public void BackfirePayload_with_omitted_transforms_and_RollTransformPayload_with_omitted_players_deserialize_safely()
    {
        JsonElement? backfireOnlyDice = JsonDocument.Parse("""
            {
              "backfire": {
                "dice_rolls": { "00000000-0000-0000-0000-000000000001": 4 }
              }
            }
            """).RootElement;

        var backfire = backfireOnlyDice.Read<BackfirePayload>("backfire");
        Assert.NotNull(backfire);
        Assert.Null(backfire.Transforms);
        Assert.Equal(4, backfire.DiceRolls!["00000000-0000-0000-0000-000000000001"]);

        JsonElement? transformNoPlayers = JsonDocument.Parse("""
            {
              "roll_transform": { "kind": "roll_swap", "order": 4 }
            }
            """).RootElement;

        var rt = transformNoPlayers.Read<RollTransformPayload>("roll_transform");
        Assert.NotNull(rt);
        Assert.Equal("roll_swap", rt.Kind);
        Assert.Equal(4, rt.Order);
        Assert.Null(rt.Players);
    }

    [Fact]
    public void Casting_effect_params_serialize_with_exact_snake_case_wire_keys()
    {
        var effectId = Guid.Parse("11111111-1111-4111-8111-111111111111");

        Assert.Equal("""{"op":"swap"}""", DomainJson.ToJson(new PairTransformParams("swap")));
        Assert.Equal("""{"value":4}""", DomainJson.ToJson(new SetModifierParams(4)));
        Assert.Equal("""{"delta":-3}""", DomainJson.ToJson(new DeltaModifierParams(-3)));
        Assert.Equal("""{"delta":null}""", DomainJson.ToJson(new DeltaModifierParams(null)));
        Assert.Equal("""{"per_round_delta":1,"direction":"caster_gains"}""",
            DomainJson.ToJson(new PerRoundTransferParams(1, "caster_gains")));
        Assert.Equal("""{"number":13}""", DomainJson.ToJson(new DeclaredNumberParams(13)));
        Assert.Equal("""{"mode":"chosen"}""", DomainJson.ToJson(new TeaMakerOverrideParams("chosen")));
        Assert.Equal("{}", DomainJson.ToJson(new WildDispatchParams()));
        Assert.Equal("""{"delta":3}""", DomainJson.ToJson(new WildDispatchParams(Delta: 3)));
        Assert.Equal("""{"swapped_with":"p-b"}""", DomainJson.ToJson(new WildDispatchParams(SwappedWith: "p-b")));
        Assert.Equal("""{"swapped":["p-a","p-b"]}""", DomainJson.ToJson(new WildDispatchParams(Swapped: ["p-a", "p-b"])));
        Assert.Equal("""{"branch":6}""", DomainJson.ToJson(new WildDispatchParams(Branch: 6)));
        Assert.Equal($$"""{"ended_effect_id":"{{effectId}}"}""", DomainJson.ToJson(new DispelEffectParams(effectId)));
        Assert.Equal("""{"dice":"1d6"}""", DomainJson.ToJson(new DiceSpecParams("1d6")));
        Assert.Equal("{}", DomainJson.EmptyObject.GetRawText());
    }

    [Fact]
    public void Casting_cast_inputs_serialize_with_exact_snake_case_wire_keys()
    {
        var g1 = Guid.Parse("22222222-2222-4222-8222-222222222222");
        var g2 = Guid.Parse("33333333-3333-4333-8333-333333333333");
        var wardMarker = new WardBlockMarker(g1, "Bag for Life", "p-b", 4, 2);

        Assert.Equal("""{"pair":["p-a","p-b"]}""", DomainJson.ToJson(new PairTransformInputs(["p-a", "p-b"])));
        Assert.Equal("""{"source_modifier":5}""", DomainJson.ToJson(new SourceModifierInputs(5)));
        Assert.Equal(
            $$"""{"source_modifier":5,"ward_blocked_by":"{{g1}}","ward_card_name":"Bag for Life","ward_target":"p-b","would_be_before":4,"would_be_after":2}""",
            DomainJson.ToJson(new SourceModifierInputs(5).WithWardBlock(wardMarker)));
        Assert.Equal("""{"stolen_amount":2}""", DomainJson.ToJson(new StolenModifierInputs(2)));
        Assert.Equal(
            $$"""{"stolen_amount":2,"ward_blocked_by":"{{g1}}","ward_card_name":"Bag for Life","ward_target":"p-b","would_be_before":4,"would_be_after":2}""",
            DomainJson.ToJson(new StolenModifierInputs(2).WithWardBlock(wardMarker)));
        Assert.Equal("""{"caster_modifier":5,"target_modifier":1}""", DomainJson.ToJson(new ModifierSwapInputs(5, 1)));
        Assert.Equal(
            $$"""{"caster_modifier":5,"target_modifier":1,"ward_blocked_by":"{{g1}}","ward_card_name":"Bag for Life","ward_target":"p-b","would_be_before":4,"would_be_after":2}""",
            DomainJson.ToJson(new ModifierSwapInputs(5, 1).WithWardBlock(wardMarker)));
        Assert.Equal("""{"p1_modifier":5,"p2_modifier":1}""", DomainJson.ToJson(new WildSwapPairInputs(5, 1)));
        Assert.Equal("""{"p1_modifier":null,"p2_modifier":null}""", DomainJson.ToJson(new WildSwapPairInputs(null, null)));
        Assert.Equal($$"""{"stolen_instance_id":"{{g1}}"}""", DomainJson.ToJson(new CardHeistInputs(g1)));
        Assert.Equal("""{"branch":4}""", DomainJson.ToJson(new WildDispatchInputs(4)));
        Assert.Equal("""{"dice_roll":6}""", DomainJson.ToJson(new DiceRollInputs(6)));
        Assert.Equal("""{"invoked_card":"Cold Tea"}""", DomainJson.ToJson(new InvokedCardInputs("Cold Tea")));
        Assert.Equal($$"""{"seized_cast_id":"{{g1}}"}""", DomainJson.ToJson(new SeizeCastInputs(g1)));
        Assert.Equal("""{"spend_amount":3}""", DomainJson.ToJson(new SpendModifierInputs(3)));
        Assert.Equal($$"""{"compelled_by":"{{g1}}"}""", DomainJson.ToJson(new CompelledByInputs(g1)));
        Assert.Equal($$"""{"courage_token_cast_id":"{{g1}}"}""", DomainJson.ToJson(new CourageTokenSpendInputs(g1)));

        var copyPayload = new CopyInputsPayload(new Dictionary<string, CopyCastInput>
        {
            [g2.ToString()] = new CopyCastInput(DiceRoll: 5),
        });
        Assert.Equal(
            $$$$$"""{"copied_cast_id":"{{{{{g1}}}}}","copy_inputs":{"by_cast":{"{{{{{g2}}}}}":{"dice_roll":5}}}}""",
            DomainJson.ToJson(new CopyInvocationInputs(g1, copyPayload)));

        Assert.Equal("""{"dc_d20":14,"dc":10}""", DomainJson.ToJson(new ContestedNegateInputs(14, 10)));
        var backfire = new BackfirePayload(
            [new BackfireTransform("forced_reroll", 2, [11])],
            new Dictionary<string, int> { [g2.ToString()] = 4 });
        Assert.Equal(
            $$$$"""{"dc_d20":1,"dc":10,"backfire":{"transforms":[{"kind":"forced_reroll","order":2,"extra_dice":[11]}],"dice_rolls":{"{{{{g2}}}}":4}}}""",
            DomainJson.ToJson(new ContestedNegateInputs(1, 10, backfire)));
    }
}
