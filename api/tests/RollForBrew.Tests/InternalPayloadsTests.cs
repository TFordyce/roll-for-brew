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
}
