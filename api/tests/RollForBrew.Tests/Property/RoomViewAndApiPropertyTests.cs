using System.Reflection;
using CsCheck;
using RollForBrew.Domain;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.RoomView;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Tests.Property;

public class RoomViewAndApiPropertyTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-01-01T00:00:00Z");

    private static ViewExtras EmptyExtras(bool viewerIsAdmin = false) =>
        new([], null, null, [], null, null, viewerIsAdmin);

    /// <summary>
    /// 06acf3e4b / cc3153214: An Admin viewing the Test Room as themselves (no RoomPlayerRow) succeeds,
    /// while a non-member in a real room (or non-admin in Test Room) is refused with NotRoomMember (403).
    /// </summary>
    [Fact]
    public void Prop_06acf3e4b_Admin_in_TestRoom_bypasses_membership_while_others_refused()
    {
        var gen = Gen.Select(Gen.Bool, Gen.Bool, Gen.Bool); // (isTestRoom, viewerIsAdmin, isMember)

        gen.Sample((isTestRoom, isAdmin, isMember) =>
        {
            var roomId = Guid.NewGuid();
            var snap = new RoundSnapshot(
                roomId, T0,
                [new RoomRow(roomId, isTestRoom)],
                [], [], [], [], [], [], [], [], [],
                isMember ? [new RoomPlayerRow(roomId, "viewer", 0)] : [],
                []);

            var allowed = isMember || (isAdmin && isTestRoom);
            if (allowed)
            {
                var view = RoomViewProjector.Project(snap, 1, "viewer", EmptyExtras(isAdmin));
                Assert.Equal(roomId, view.Room.RoomId);
                Assert.Equal("viewer", view.Viewer.PlayerId);
            }
            else
            {
                var ex = Assert.Throws<RefusalException>(() =>
                    RoomViewProjector.Project(snap, 1, "viewer", EmptyExtras(isAdmin)));
                Assert.Equal(Refusals.NotRoomMember.Code, ex.Code);
                Assert.Equal(403, ex.Status);
            }
        });
    }

    /// <summary>
    /// #591 / RoomViewSecrecy: While a round is closed with an unrevealed layer-0 roll,
    /// RoomViewProjector never exposes another player's roll value to a viewer.
    /// </summary>
    [Fact]
    public void Prop_RoomView_never_leaks_unrevealed_other_player_rolls()
    {
        Gen.Int[1, 20].Sample(secretRoll =>
        {
            var roomId = Guid.NewGuid();
            var roundId = Guid.NewGuid();
            var winId = Guid.NewGuid();

            var snap = new RoundSnapshot(
                roomId, T0,
                [new RoomRow(roomId, false)],
                [new RoundRow(roundId, roomId, "p0", "closed", T0, null, T0, null, null, 0, 0, 0, [], null, null, null)],
                [
                    new RoundParticipantRow(roundId, "p0", T0, null),
                    new RoundParticipantRow(roundId, "p1", T0, null),
                ],
                [],
                [new RollRow(roundId, "p1", 0, secretRoll, "manual", 0, T0, null, false, 0)],
                [], [], [], [], [],
                [
                    new RoomPlayerRow(roomId, "p0", 0),
                    new RoomPlayerRow(roomId, "p1", 0),
                ],
                [],
                ReactionWindows: [new ReactionWindowRow(winId, roundId, 0, "open", 1, T0, T0)]);

            var viewForP0 = RoomViewProjector.Project(snap, 1, "p0", EmptyExtras());
            Assert.Null(viewForP0.Viewer.OwnRoll);
            Assert.NotNull(viewForP0.Room.ActiveRound);
            // p0 has not rolled, p1 has rolled; p1's numeric roll value is not exposed on ActiveRoundView.
            Assert.Equal(["p1"], viewForP0.Room.ActiveRound!.RolledPlayerIds);
        });
    }

    /// <summary>
    /// 308904a2d / e6259ac0d: Every Refusal in the catalog has a non-empty code, non-empty title,
    /// and a valid 4xx or 503 HTTP status (never 500), and RefusalException preserves them.
    /// </summary>
    [Fact]
    public void Prop_308904a2d_All_Refusals_map_to_valid_non_500_statuses()
    {
        var allRefusals = typeof(Refusals)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(Refusal))
            .Select(f => (Refusal)f.GetValue(null)!)
            .ToArray();

        Assert.NotEmpty(allRefusals);

        Gen.Int[0, allRefusals.Length - 1].Sample(idx =>
        {
            var r = allRefusals[idx];
            Assert.False(string.IsNullOrWhiteSpace(r.Code));
            Assert.False(string.IsNullOrWhiteSpace(r.Title));
            Assert.InRange(r.Status, 400, 503);
            Assert.NotEqual(500, r.Status);

            var ex = r.Exception("detail");
            Assert.Equal(r.Code, ex.Code);
            Assert.Equal(r.Status, ex.Status);
            Assert.Equal(r.Title, ex.Title);
            Assert.Equal("detail", ex.Detail);
        });
    }

    /// <summary>
    /// d9e802522: SnapshotPatcher.Apply never mutates the input RoundSnapshot's collections.
    /// </summary>
    [Fact]
    public void Prop_d9e802522_SnapshotPatcher_never_mutates_input_snapshot()
    {
        Gen.Int[-20, 20].List[1, 5].Sample(deltas =>
        {
            var roomId = Guid.NewGuid();
            var roundId = Guid.NewGuid();
            var players = Enumerable.Range(0, deltas.Count).Select(i => $"p{i}").ToArray();

            var snap = new RoundSnapshot(
                roomId, T0,
                [new RoomRow(roomId, false)],
                [new RoundRow(roundId, roomId, "p0", "resolved", T0, T0, T0, "p0", deltas.Count, 0, deltas.Count, 0, [], null, null, null)],
                players.Select(p => new RoundParticipantRow(roundId, p, T0, null)).ToList(),
                [], [], [], [], [], [], [],
                players.Select(p => new RoomPlayerRow(roomId, p, 0)).ToList(),
                []);

            var writes = players.Select((p, i) => (Write)new SetRoomPlayerModifier(roomId, p, deltas[i])).ToList();
            var patched = SnapshotPatcher.Apply(snap, writes);

            // Original snapshot must still have all modifiers at 0.
            Assert.All(snap.RoomPlayers, rp => Assert.Equal(0, rp.Modifier));
            // Patched snapshot must have each delta applied.
            for (var i = 0; i < players.Length; i++)
                Assert.Equal(deltas[i], patched.RoomPlayers.First(rp => rp.PlayerId == players[i]).Modifier);
        });
    }
}
