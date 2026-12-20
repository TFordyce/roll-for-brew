using Npgsql;
using NpgsqlTypes;
using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Domain;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Dice;
using RollForBrew.Domain.Resolver;

namespace RollForBrew.Api.RoundCommands;

/// <summary>Round lifecycle commands (spec #533, slice 3a). Each runs directly through
/// <see cref="RoomStore.Command{T}"/> and answers <c>{ version }</c>: the bumped
/// <c>rooms.version</c> the actor's client waits for, or null when the call changed nothing.</summary>
public static class RoundCommandEndpoints
{
    public sealed record CommandResponse(long? Version);
    public sealed record StartRoundRequest(Guid? RoomId);
    public sealed record StartRoundResponse(Guid RoundId, long Version);
    public sealed record ExcludeRequest(string PlayerId, int Layer);

    public static IEndpointRouteBuilder MapRoundCommands(this IEndpointRouteBuilder app)
    {
        app.MapPost("/rounds", async (StartRoundRequest? body, HttpContext http, RoomStore store, CancellationToken ct) =>
            Results.Ok(await store.Filler(http.GetCaller(), s => RoundStart.Start(s, body?.RoomId, ct), ct)))
            .Produces<StartRoundResponse>().WithName("startRound");

        app.MapPost("/rounds/{roundId:guid}/declaration", async (Guid roundId, HttpContext http, RoomStore store, CancellationToken ct) =>
            Respond(await store.Command(roundId, http.GetCaller(), (s, me) => RoundLifecycle.DeclareIn(s, roundId, me, late: false), ct: ct)))
            .Produces<CommandResponse>().WithName("declareIn");

        app.MapPost("/rounds/{roundId:guid}/declaration/late", async (Guid roundId, HttpContext http, RoomStore store, CancellationToken ct) =>
            Respond(await store.Command(roundId, http.GetCaller(), (s, me) =>
                RoundLifecycle.DeclareIn(s, roundId, me, late: true)
                    .AndThenAdvance(s, roundId, AdvanceRound.Entry.Advance, new RandomDieRoller()), ct: ct)))
            .Produces<CommandResponse>().WithName("declareInLate");

        app.MapDelete("/rounds/{roundId:guid}/declaration", async (Guid roundId, HttpContext http, RoomStore store, CancellationToken ct) =>
            Respond(await store.Command(roundId, http.GetCaller(), (s, me) => RoundLifecycle.Withdraw(s, roundId, me), ct: ct)))
            .Produces<CommandResponse>().WithName("withdrawDeclaration");

        app.MapPost("/rounds/{roundId:guid}/close", async (Guid roundId, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            var dice = new RandomDieRoller();
            return Respond(await store.Command(roundId, http.GetCaller(), (s, me) =>
                RoundLifecycle.Close(s, roundId, me, dice)
                    .AndThenAdvance(s, roundId, AdvanceRound.Entry.Advance, dice), ct: ct));
        })
            .Produces<CommandResponse>().WithName("closeRound");

        // The caller has already decided the round stalled; like the SQL it replaces, this only applies it.
        app.MapPost("/rounds/{roundId:guid}/cancel", async (Guid roundId, HttpContext http, RoomStore store, CancellationToken ct) =>
            Respond(await store.Command(roundId, http.GetCaller(), s => RoundLifecycle.Cancel(s, roundId), ct)))
            .Produces<CommandResponse>().WithName("cancelRound");

        app.MapPost("/rounds/{roundId:guid}/exclusions", async (Guid roundId, ExcludeRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
            Respond(await store.Command(roundId, http.GetCaller(), s => RoundLifecycle.Exclude(s, roundId, body.PlayerId, body.Layer), ct)))
            .Produces<CommandResponse>().WithName("excludeRoundParticipant");

        app.MapPost("/rounds/{roundId:guid}/replay/confirm", async (Guid roundId, HttpContext http, RoomStore store, CancellationToken ct) =>
            Respond(await store.Command(roundId, http.GetCaller(), (s, me) => RoundLifecycle.ConfirmReplay(s, roundId, me), ct: ct)))
            .Produces<CommandResponse>().WithName("confirmRoundReplay");

        app.MapPost("/rounds/{roundId:guid}/replay/decline", async (Guid roundId, HttpContext http, RoomStore store, CancellationToken ct) =>
            Respond(await store.Command(roundId, http.GetCaller(), (s, me) => RoundLifecycle.DeclineReplay(s, roundId, me), ct: ct)))
            .Produces<CommandResponse>().WithName("declineRoundReplay");
        return app;
    }

    private static IResult Respond(CommandOutcome<bool> outcome) => Results.Ok(new CommandResponse(outcome.Version));
}

/// <summary>start_round (0090). No round exists to lock yet, so it runs as a Filler; the
/// <c>rounds_one_active_per_room</c> unique index is what serialises two simultaneous starts.</summary>
public static class RoundStart
{
    public static async Task<RoundCommandEndpoints.StartRoundResponse> Start(StoreSession s, Guid? roomId, CancellationToken ct)
    {
        var room = roomId ?? await TodaysRoom(s, ct)
            ?? throw Refusals.NoRoomToday.Exception("start_round: no room for today");

        // A pending replay decision locks new rounds. Clear any stalled replays via Domain's StallCheck/StallEnforcement.
        var snap = await s.Load(room, ct);
        var seen = new HashSet<Guid>();
        while (StallCheck.Check(snap, snap.DbNow) is AutoDeclineStalledReplay stalled && seen.Add(stalled.RoundId))
        {
            await RoomStore.LockRound(s, stalled.RoundId, ct);
            // Reload under the round lock so a concurrent confirm/decline that committed before LockRound is observed.
            snap = await s.Load(room, ct);
            if (StallCheck.Check(snap, snap.DbNow) is not AutoDeclineStalledReplay rechecked || rechecked.RoundId != stalled.RoundId)
                continue;
            var decision = StallEnforcement.Decide(snap, stalled.RoundId, new NoDiceRoller());
            if (decision.Writes.Count == 0) continue;
            foreach (var write in decision.Writes)
                await WritePersister.Apply(s, write, ct);
            snap = SnapshotPatcher.Apply(snap, decision.Writes);
        }

        if (snap.PendingReplays.Any(r => r.RoomId == room))
            throw Refusals.ReplayDecisionState.Exception("start_round: a round replay decision is still pending for this room");

        var isTest = snap.Rooms.FirstOrDefault(r => r.Id == room)?.IsTest;
        var me = await s.CurrentPlayerId(roomId: room, isTest: isTest, ct: ct);
        Guid roundId;
        await using (var insert = new NpgsqlCommand(
            "insert into public.rounds (room_id, started_by, status) values (@room, @me, 'open') returning id", s.Connection, s.Transaction))
        {
            insert.Parameters.Add(new NpgsqlParameter("room", NpgsqlDbType.Uuid) { Value = room });
            insert.Parameters.AddWithValue("me", me);
            roundId = (Guid)(await insert.ExecuteScalarAsync(ct))!;
        }
        await WritePersister.Apply(s, new InsertRoundParticipant(roundId, me), ct);

        var version = await s.BumpAndAnnounce(room, Announce.Required, ct);
        return new RoundCommandEndpoints.StartRoundResponse(roundId, version);
    }

    private static async Task<Guid?> TodaysRoom(StoreSession s, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "select id from public.rooms where date = (now() at time zone 'Europe/London')::date", s.Connection, s.Transaction);
        return await cmd.ExecuteScalarAsync(ct) as Guid?;
    }
}
