using Npgsql;
using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;
using RollForBrew.Tests.Harness;
using Xunit;

namespace RollForBrew.Tests;

/// <summary>
/// Verifies that <see cref="SnapshotPatcher.Apply"/> produces the same <see cref="RoundSnapshot"/>
/// state as persisting those <see cref="Write"/>s via <see cref="WritePersister.Apply"/> and
/// reloading via <see cref="RoundSnapshotLoader.Load"/>.
/// </summary>
public sealed class SnapshotPatcherParityTests
{
    private static readonly Guid Room = Guid.Parse("70000000-0000-4000-8000-000000000001");
    private static readonly Guid Round = Guid.Parse("70000000-0000-4000-8000-000000000002");

    private static async Task<TestDatabase> Seed()
    {
        var db = await TestPostgres.CreateDatabase();
        await db.Execute($$"""
            insert into public.players (id, email, display_name)
            values ('p-a', 'a@test.local', 'Alice'), ('p-b', 'b@test.local', 'Bob'), ('p-c', 'c@test.local', 'Charlie');
            insert into public.rooms (id, date) values ('{{Room}}', '2026-10-08');
            insert into public.room_players (room_id, player_id, modifier)
            values ('{{Room}}', 'p-a', 2), ('{{Room}}', 'p-b', 4), ('{{Room}}', 'p-c', 0);
            insert into public.rounds (id, room_id, started_by, status, current_layer) values ('{{Round}}', '{{Room}}', 'p-a', 'closed', 0);
            insert into public.round_participants (round_id, player_id) values ('{{Round}}', 'p-a'), ('{{Round}}', 'p-b');
            insert into public.round_layer_participants (round_id, layer, player_id) values ('{{Round}}', 0, 'p-a'), ('{{Round}}', 0, 'p-b');
            """);
        return db;
    }

    private static async Task AssertParity(
        TestDatabase db,
        IReadOnlyList<Write> writes,
        Action<RoundSnapshot, RoundSnapshot> assert)
    {
        await using var conn = new NpgsqlConnection(db.AdminConnectionString);
        await conn.OpenAsync();

        await using var readInitialTx = await conn.BeginTransactionAsync();
        var initial = await new StoreSession(conn, readInitialTx, new Caller("p-a", null)).Load(Room, CancellationToken.None);
        await readInitialTx.CommitAsync();

        await using var writeTx = await conn.BeginTransactionAsync();
        var writeSession = new StoreSession(conn, writeTx, new Caller("p-a", null));
        foreach (var w in writes)
            await WritePersister.Apply(writeSession, w, CancellationToken.None);
        await writeTx.CommitAsync();

        await using var readFinalTx = await conn.BeginTransactionAsync();
        var reloaded = await new StoreSession(conn, readFinalTx, new Caller("p-a", null)).Load(Room, CancellationToken.None);
        var patched = SnapshotPatcher.Apply(initial, writes);

        assert(reloaded, patched);
    }

    [Fact]
    public async Task RoomPlayerModifier_writes_match_between_patcher_and_persister()
    {
        var db = await Seed();
        var writes = new Write[]
        {
            new SetRoomPlayerModifier(Room, "p-a", 7),
            new IncrementRoomPlayerModifier(Room, "p-b", 3),
        };

        await AssertParity(db, writes, (reloaded, patched) =>
        {
            Assert.Equal(
                reloaded.RoomPlayers.Select(p => (p.PlayerId, p.Modifier)).OrderBy(x => x),
                patched.RoomPlayers.Select(p => (p.PlayerId, p.Modifier)).OrderBy(x => x));
        });
    }

    [Fact]
    public async Task RoundParticipant_and_TieLayer_writes_match_between_patcher_and_persister()
    {
        var db = await Seed();
        var writes = new Write[]
        {
            new InsertRoundParticipant(Round, "p-c"),
            new DeleteRoundParticipant(Round, "p-b"),
            new AdvanceTieLayer(Round, ["p-a", "p-c"]),
        };

        await AssertParity(db, writes, (reloaded, patched) =>
        {
            Assert.Equal(
                reloaded.RoundParticipants.Select(p => p.PlayerId).OrderBy(x => x),
                patched.RoundParticipants.Select(p => p.PlayerId).OrderBy(x => x));
            Assert.Equal(
                reloaded.Rounds.Single(r => r.Id == Round).CurrentLayer,
                patched.Rounds.Single(r => r.Id == Round).CurrentLayer);
            Assert.Equal(
                reloaded.RoundLayerParticipants.Where(p => p.Layer == 1).Select(p => p.PlayerId).OrderBy(x => x),
                patched.RoundLayerParticipants.Where(p => p.Layer == 1).Select(p => p.PlayerId).OrderBy(x => x));
        });
    }
}
