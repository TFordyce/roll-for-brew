using Npgsql;
using NpgsqlTypes;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>#665 parity: the C# actor resolver against SQL <c>current_player_id</c> for the same
/// caller and context. This file goes with the SQL in the drop PR; <see cref="ActorResolverTests"/>
/// pins the same answers after that.</summary>
public class ActorResolverSqlParityTests(ActorScene sc) : IClassFixture<ActorScene>
{
    public static TheoryData<string, string, string> Cases()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var who in new[] { "player", "admin", "demoted" })
            foreach (var round in new[] { "none", "normal", "test", "missing" })
                foreach (var room in new[] { "none", "normal", "test", "missing" })
                    data.Add(who, round, room);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task CSharp_matches_current_player_id(string who, string round, string room)
    {
        var u = who switch { "player" => sc.Player, "admin" => sc.Admin, _ => sc.Demoted };
        Guid? roundId = round switch { "normal" => sc.NormalRound, "test" => sc.TestRound, "missing" => Guid.NewGuid(), _ => null };
        Guid? roomId = room switch { "normal" => sc.NormalRoom, "test" => sc.TestRoom, "missing" => Guid.NewGuid(), _ => null };

        var sql = await sc.Db.AsCaller(u, async (conn, tx) =>
        {
            await using var cmd = new NpgsqlCommand("select public.current_player_id(@round, @room)", conn, tx);
            cmd.Parameters.Add(new NpgsqlParameter("round", NpgsqlDbType.Uuid) { Value = (object?)roundId ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("room", NpgsqlDbType.Uuid) { Value = (object?)roomId ?? DBNull.Value });
            return (string)(await cmd.ExecuteScalarAsync())!;
        });
        Assert.Equal(sql, await sc.Resolve(u, roundId, roomId));
    }
}
