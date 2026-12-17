using System.Data;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using RollForBrew.Api.Auth;
using RollForBrew.Api.Problems;
using RollForBrew.Domain.Commands;
using RollForBrew.Domain.Resolver;
using RollForBrew.Domain.Snapshot;

namespace RollForBrew.Api.Data;

/// <summary>Per-command options for <see cref="RoomStore.Command{T}"/>.</summary>
public sealed record CommandOptions(
    /// <summary>When set, a missing round row throws <see cref="CommandRefusal"/> with this code instead of passing a null snapshot.</summary>
    string? MissingCode = null,
    /// <summary>When true, loads the snapshot with <see cref="RoundSnapshotLoader.LoadForViewer"/> so the actor's held/pending cards and carried effects are included.</summary>
    bool LoadViewer = false,
    /// <summary>When set, loads the snapshot with <see cref="RoundSnapshotLoader.LoadForViewer"/> for this player instead of the resolved actor.</summary>
    string? ViewerOverride = null,
    /// <summary>When true (default), resolves the Acting As player for Test Room rounds before deciding.</summary>
    bool ResolveActor = true,
    /// <summary>When true, bumps <c>rooms.version</c> and announces even if the write list is empty (e.g. empty-deck <c>drawSpellCardAs</c>).</summary>
    bool AlwaysAnnounce = false);

/// <summary>Locked-transaction context passed to async <see cref="RoomStore.Command{T}"/> delegates.</summary>
public sealed record CommandContext(StoreSession Session, RoundLock? Round, RoundSnapshot? Snapshot, string Actor);

public sealed class RoomStore
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly ILogger _log;

    public RoomStore(NpgsqlDataSource dataSource, ILogger<RoomStore>? log = null)
    {
        _dataSource = dataSource;
        _log = (ILogger?)log ?? NullLogger.Instance;
    }

    public static string ApplyPoolerSettings(string connectionString)
    {
        var b = new NpgsqlConnectionStringBuilder(connectionString)
        {
            MaxAutoPrepare = 0,
            NoResetOnClose = true,
            Multiplexing = false,
            MaxPoolSize = 5,
        };
        return b.ConnectionString;
    }

    public static NpgsqlDataSource BuildDataSource(string connectionString) =>
        new NpgsqlDataSourceBuilder(ApplyPoolerSettings(connectionString)).Build();

    /// <summary>A read whose statements all see one moment, in a transaction the database
    /// refuses to write in. It takes no lock, so it never waits on a round being finalized,
    /// and it sees that commit whole or not at all.</summary>
    public Task<T> Read<T>(Caller actor, Func<StoreSession, Task<T>> work, CancellationToken ct = default) =>
        InTransaction(actor, readOnly: true, work, ct);

    public Task<T> Filler<T>(Caller actor, Func<StoreSession, Task<T>> work, CancellationToken ct = default) =>
        InTransaction(actor, readOnly: false, work, ct);

    /// <summary>The single round-locked write path (ADR 0012), in one transaction and one pass:
    /// round-row <c>for update</c>, optional Acting As resolution (Test Room only), snapshot load,
    /// decide, write batch, <c>rooms.version</c> bump, broadcast.</summary>
    public Task<CommandOutcome<T>> Command<T>(
        Guid roundId, Caller actor, Func<RoundSnapshot?, Decision<T>> decide, CancellationToken ct = default) =>
        Command(roundId, actor, ctx => Task.FromResult(decide(ctx.Snapshot)),
            new CommandOptions(ResolveActor: false), ct);

    /// <summary><see cref="Command{T}(Guid, Caller, Func{RoundSnapshot?, Decision{T}}, CancellationToken)"/> with explicit options.</summary>
    public Task<CommandOutcome<T>> Command<T>(
        Guid roundId, Caller actor, Func<RoundSnapshot?, Decision<T>> decide,
        CommandOptions? options, CancellationToken ct = default) =>
        Command(roundId, actor, ctx => Task.FromResult(decide(ctx.Snapshot)),
            (options ?? new CommandOptions()) with { ResolveActor = false }, ct);

    /// <summary>Round-locked command whose decision receives the resolved acting player (Acting As in the Test Room).</summary>
    public Task<CommandOutcome<T>> Command<T>(
        Guid roundId, Caller actor, Func<RoundSnapshot?, string, Decision<T>> decide,
        CommandOptions? options = null, CancellationToken ct = default) =>
        Command(roundId, actor, ctx => Task.FromResult(decide(ctx.Snapshot, ctx.Actor)), options, ct);

    /// <summary>Round-locked command whose decision may run auxiliary transaction reads/claims (e.g. skip-locked deck claims).</summary>
    public Task<CommandOutcome<T>> Command<T>(
        Guid roundId, Caller actor, Func<CommandContext, Task<Decision<T>>> decide,
        CommandOptions? options = null, CancellationToken ct = default) =>
        InTransaction(actor, readOnly: false, async session =>
            await CommandUnderLock(session, await LockRound(session, roundId, ct), decide, options ?? new CommandOptions(), ct), ct);

    private static async Task<CommandOutcome<T>> CommandUnderLock<T>(
        StoreSession session, RoundLock? round, Func<CommandContext, Task<Decision<T>>> decide,
        CommandOptions options, CancellationToken ct)
    {
        if (round is null && options.MissingCode is { } missing)
            throw new CommandRefusal(missing, missing == "cast_not_found" ? "cast not found" : "round not found");

        var actor = options.ResolveActor && round is not null
            ? await session.CurrentPlayerId(round.RoundId, round.RoomId, round.IsTest, ct)
            : session.Caller.PlayerId;

        var viewer = options.ViewerOverride ?? (options.LoadViewer ? actor : null);
        var snapshot = round is null ? null
            : viewer is not null ? await session.LoadForViewer(round.RoomId, viewer, ct)
            : await session.Load(round.RoomId, ct);

        var decision = await decide(new CommandContext(session, round, snapshot, actor));
        foreach (var write in decision.Writes)
            await WritePersister.Apply(session, write, ct);

        var shouldAnnounce = (decision.Writes.Count > 0 || options.AlwaysAnnounce) && round is not null;
        var version = shouldAnnounce
            ? await session.BumpAndBroadcast(round!.RoomId, decision.Events, ct)
            : (long?)null;
        return new CommandOutcome<T>(decision.Result, version);
    }

    /// <summary>The shared transaction shell: open → begin → work → commit (rollback when read-only),
    /// with SQL/domain error translation.</summary>
    private async Task<T> InTransaction<T>(
        Caller actor, bool readOnly, Func<StoreSession, Task<T>> work, CancellationToken ct)
    {
        try
        {
            await using var conn = await _dataSource.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(readOnly ? IsolationLevel.RepeatableRead : IsolationLevel.ReadCommitted, ct);
            if (readOnly)
            {
                await using var ro = new NpgsqlCommand("set transaction read only", conn, tx);
                await ro.ExecuteNonQueryAsync(ct);
            }

            await using var session = new StoreSession(conn, tx, actor, _log);
            var result = await work(session);
            if (readOnly) await tx.RollbackAsync(ct); else await tx.CommitAsync(ct);
            return result;
        }
        catch (PostgresException e)
        {
            throw Translate(e);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException pe)
        {
            throw Translate(pe);
        }
        catch (ResolveException e)
        {
            throw ProblemCatalog.FromResolveException(e);
        }
        catch (CommandRefusal e)
        {
            throw ProblemCatalog.FromRefusal(e);
        }
    }

    internal static async Task<RoundLock?> LockRound(StoreSession session, Guid roundId, CancellationToken ct = default)
    {
        await using var cmd = new NpgsqlCommand("""
            select r.room_id, r.status, r.current_layer, rm.is_test
              from public.rounds r
              join public.rooms rm on rm.id = r.room_id
             where r.id = @id
               for update of r
            """, session.Connection, session.Transaction);
        cmd.Parameters.Add(new NpgsqlParameter("id", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = roundId });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new RoundLock(roundId, r.GetGuid(0), r.GetString(1), r.GetInt32(2), r.GetBoolean(3)) : null;
    }

    public static Exception Translate(PostgresException e) =>
        ProblemCatalog.FromSqlState(e.SqlState) is { } info
            ? ProblemException.FromInfo(info, e.Detail ?? e.MessageText)
            : e is { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "rounds_one_active_per_room" }
                ? ProblemCatalog.FromRefusal(new CommandRefusal("round_already_active", e.MessageText))
                : e;
}

/// <summary>What a swallowed <c>realtime.send</c> failure does to the write (ADR 0011).</summary>
public enum Announce
{
    /// <summary>Roll the write back and answer 503 <c>broadcast_failed</c>.</summary>
    Required,
    /// <summary>Log <c>rfb-broadcast-unsent</c> and commit anyway.</summary>
    BestEffort,
}

public sealed record RoundLock(Guid RoundId, Guid RoomId, string Status, int CurrentLayer, bool IsTest = false);

/// <summary>What a command returns; <paramref name="Version"/> is the bumped
/// <c>rooms.version</c>, or null when it wrote nothing.</summary>
public sealed record CommandOutcome<T>(T Result, long? Version);

public sealed class StoreSession(NpgsqlConnection connection, NpgsqlTransaction transaction, Caller caller, ILogger? log = null) : IAsyncDisposable
{
    private RfbDbContext? _db;

    public NpgsqlConnection Connection { get; } = connection;
    public NpgsqlTransaction Transaction { get; } = transaction;

    /// <summary>The validated caller this transaction runs for.</summary>
    public Caller Caller { get; } = caller;

    public RfbDbContext Db => _db ??= CreateDb();

    private readonly ILogger _log = log ?? NullLogger.Instance;

    internal async Task<long> BumpAndBroadcast(
        Guid roomId, IReadOnlyList<RoomEvent> events, CancellationToken ct, Announce announce = Announce.Required)
    {
        await using var bump = new NpgsqlCommand(
            "update public.rooms set version = version + 1 where id = @room returning version", Connection, Transaction);
        bump.Parameters.AddWithValue("room", roomId);
        var version = (long)(await bump.ExecuteScalarAsync(ct))!;

        // realtime.send swallows every failure as a WARNING (ADR 0011). Unwatched, a failed
        // send would commit with nobody told.
        string? swallowed = null;
        void Watch(object sender, NpgsqlNoticeEventArgs e)
        {
            if (e.Notice.MessageText.Contains("SendingBroadcastMessage", StringComparison.Ordinal))
                swallowed = e.Notice.MessageText;
        }

        Connection.Notice += Watch;
        try
        {
            foreach (var e in events)
            {
                var payload = (JsonObject)e.Payload.DeepClone();
                payload["version"] = version;
                await using var send = new NpgsqlCommand(
                    "select public.rfb_broadcast(@topic, @event, @payload)", Connection, Transaction);
                send.Parameters.AddWithValue("topic", $"room:{roomId}");
                send.Parameters.AddWithValue("event", e.Name);
                send.Parameters.Add(new NpgsqlParameter("payload", NpgsqlTypes.NpgsqlDbType.Jsonb) { Value = payload.ToJsonString() });
                await send.ExecuteNonQueryAsync(ct);
                if (swallowed is null) continue;
                if (announce == Announce.Required)
                    throw new ProblemException("broadcast_failed", ProblemClass.Unavailable, "The change could not be announced, so it was not applied.", swallowed);
                _log.LogWarning("rfb-broadcast-unsent room {RoomId} event {Event} version {Version}: {Notice}",
                    roomId, e.Name, version, swallowed);
                break;
            }
        }
        finally
        {
            Connection.Notice -= Watch;
        }
        return version;
    }

    /// <summary>For a Filler whose write changes what another player sees: one <c>rooms.version</c>
    /// bump and a <c>room-changed</c> carrying it, sent in this transaction (ADR 0011). With
    /// <see cref="Announce.BestEffort"/> a swallowed send is logged and the write still commits;
    /// the bumped version reaches other clients on their next refetch.</summary>
    public Task<long> BumpAndAnnounce(Guid roomId, Announce announce, CancellationToken ct = default) =>
        BumpAndBroadcast(roomId, [new RoomEvent("room-changed", [])], ct, announce);

    /// <summary>The actor (ADR 0001, ported from SQL <c>current_player_id</c> at #665). With no round or room,
    /// or when <paramref name="isTest"/> is known to be <c>false</c>, returns the real caller with no database read.
    /// Otherwise an admin's Acting As pointer replaces the caller, but only in the Test Room (ADR 0002).</summary>
    public async Task<string> CurrentPlayerId(Guid? roundId = null, Guid? roomId = null, bool? isTest = null, CancellationToken ct = default)
    {
        var real = Caller.PlayerId;
        if ((roundId is null && roomId is null) || isTest is false) return real;

        var sql = isTest is true
            ? """
              select a.acting_as_player_id
                from public.players p
                join public.admin_acting_as a on a.admin_player_id = p.id
               where p.id = @me and p.is_admin and a.acting_as_player_id is not null
              """
            : """
              select a.acting_as_player_id
                from public.players p
                join public.admin_acting_as a on a.admin_player_id = p.id
               where p.id = @me and p.is_admin and a.acting_as_player_id is not null
                 and exists (select 1 from public.rooms rm
                              where rm.id = coalesce(@room, (select r.room_id from public.rounds r where r.id = @round))
                                and rm.is_test)
              """;
        await using var cmd = new NpgsqlCommand(sql, Connection, Transaction);
        cmd.Parameters.AddWithValue("me", real);
        if (isTest is null)
        {
            cmd.Parameters.Add(new NpgsqlParameter("round", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)roundId ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("room", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)roomId ?? DBNull.Value });
        }
        return await cmd.ExecuteScalarAsync(ct) as string ?? real;
    }

    private RfbDbContext CreateDb()
    {
        var db = new RfbDbContext(new DbContextOptionsBuilder<RfbDbContext>().UseNpgsql(Connection, RfbDbContext.Configure).Options);
        db.Database.UseTransaction(Transaction);
        return db;
    }

    public async ValueTask DisposeAsync()
    {
        if (_db is not null) await _db.DisposeAsync();
    }
}
