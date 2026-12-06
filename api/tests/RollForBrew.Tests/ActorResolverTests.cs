using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>Players, rooms and rounds for the actor resolver tests (#665): a normal room and the
/// Test Room, each with a round; an admin acting as a player; and a former admin whose pointer
/// row outlived the flag.</summary>
public sealed class ActorScene : IAsyncLifetime
{
    public TestDatabase Db { get; private set; } = null!;
    public TestUser Player { get; private set; } = null!;
    public TestUser Admin { get; private set; } = null!;
    public TestUser Demoted { get; private set; } = null!;
    public Guid NormalRoom { get; } = Guid.NewGuid();
    public Guid NormalRound { get; } = Guid.NewGuid();
    public Guid TestRoom { get; private set; }
    public Guid TestRound { get; } = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        Db = await TestPostgres.CreateDatabase();
        Player = await Db.AddUser("ar-player");
        Admin = await Db.AddUser("ar-admin", admin: true);
        Demoted = await Db.AddUser("ar-demoted");
        TestRoom = await Db.Scalar<Guid>("select id from public.rooms where is_test limit 1");
        await Db.Execute($"""
            insert into public.rooms (id, date) values ('{NormalRoom}', date '2046-01-01');
            insert into public.rounds (id, room_id, started_by) values
              ('{NormalRound}', '{NormalRoom}', 'ar-player'), ('{TestRound}', '{TestRoom}', 'ar-player');
            insert into public.admin_acting_as (admin_player_id, acting_as_player_id) values
              ('ar-admin', 'ar-player'), ('ar-demoted', 'ar-player');
            """);
    }

    public async Task<string> Resolve(TestUser u, Guid? round = null, Guid? room = null)
    {
        await using var ds = RoomStore.BuildDataSource(Db.ApiConnectionString);
        return await new RoomStore(ds).Read(u.Caller, s => s.CurrentPlayerId(round, room));
    }

    public async Task DisposeAsync() => await Db.DisposeAsync();
}

/// <summary>#665: the C# actor resolver that replaced SQL <c>current_player_id</c>. Acting As is a
/// Test-Room-only admin feature (ADR 0001, ADR 0002).</summary>
public class ActorResolverTests(ActorScene sc) : IClassFixture<ActorScene>
{
    [Fact]
    public async Task A_normal_player_is_always_themself()
    {
        foreach (var (round, room) in Contexts())
            Assert.Equal("ar-player", await sc.Resolve(sc.Player, round, room));
    }

    [Fact]
    public async Task An_admin_acting_as_a_player_is_that_player_in_the_test_room()
    {
        Assert.Equal("ar-player", await sc.Resolve(sc.Admin, room: sc.TestRoom));
        Assert.Equal("ar-player", await sc.Resolve(sc.Admin, round: sc.TestRound));
    }

    [Fact]
    public async Task An_admin_outside_the_test_room_is_themself()
    {
        Assert.Equal("ar-admin", await sc.Resolve(sc.Admin));
        Assert.Equal("ar-admin", await sc.Resolve(sc.Admin, room: sc.NormalRoom));
        Assert.Equal("ar-admin", await sc.Resolve(sc.Admin, round: sc.NormalRound));
        // The room wins over the round, as the SQL took p_room_id first.
        Assert.Equal("ar-admin", await sc.Resolve(sc.Admin, sc.TestRound, sc.NormalRoom));
        Assert.Equal("ar-player", await sc.Resolve(sc.Admin, sc.NormalRound, sc.TestRoom));
        // A round or room that does not exist gives no room to check.
        Assert.Equal("ar-admin", await sc.Resolve(sc.Admin, round: Guid.NewGuid()));
        Assert.Equal("ar-admin", await sc.Resolve(sc.Admin, room: Guid.NewGuid()));
    }

    [Fact]
    public async Task A_pointer_counts_only_while_its_owner_is_an_admin()
    {
        Assert.Equal("ar-demoted", await sc.Resolve(sc.Demoted, room: sc.TestRoom));
    }

    private IEnumerable<(Guid? Round, Guid? Room)> Contexts() =>
    [
        (null, null), (null, sc.NormalRoom), (sc.NormalRound, null), (null, sc.TestRoom), (sc.TestRound, null),
    ];

    [Theory]
    [InlineData("""{"sub":"auth-id","user_metadata":{"sub":"google-sub"}}""", "google-sub")]
    [InlineData("""{"sub":"auth-id","user_metadata":{"full_name":"x"}}""", "auth-id")]
    [InlineData("""{"sub":"auth-id","user_metadata":{"sub":null}}""", "auth-id")]
    [InlineData("""{"sub":"auth-id"}""", "auth-id")]
    [InlineData("""{"sub":"auth-id","user_metadata":{"sub":""}}""", "")]
    public void The_real_caller_is_the_google_sub_else_the_auth_id(string claims, string expected) =>
        Assert.Equal(expected, new Caller("auth-id", claims).PlayerId);
}
