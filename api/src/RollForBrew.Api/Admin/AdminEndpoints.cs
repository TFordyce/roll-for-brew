using Npgsql;
using RollForBrew.Api.Auth;
using RollForBrew.Api.Data;
using RollForBrew.Api.ModifierAdjustments;
using RollForBrew.Api.RoundCommands;
using RollForBrew.Domain.Commands;

namespace RollForBrew.Api.Admin;

/// <summary>Admin commands (spec #533, slice 8, #563): spell card allocation and unassign, the
/// card assignments list, Admin Round Deletion and End Test Session. Each checks in C# that the
/// caller is an admin. The caller is <c>current_player_id()</c> with no round or room, so Acting As
/// never applies: the admin is always the real one, as in SQL. Two write helpers stay in SQL as
/// bridges because unported SQL still calls them: <c>_lock_next_draw_mark</c> (also under the
/// <c>_land_drawn_instance</c> bridge) and <c>_rr_recompute_modifier_cache</c> (also under
/// <c>_rr_scrap_round</c>).</summary>
public static class AdminEndpoints
{
    public sealed record AllocateRequest(string PlayerId, string? MarkChoice);

    /// <summary><paramref name="DrawRedirectOutcome"/> is redirected or fizzled when the
    /// 'beneficiary' choice ran, otherwise null. <paramref name="IsTestCopy"/> is true when the card
    /// went to a Test Player as a new test copy (#644); <paramref name="InstanceId"/> is then the copy.</summary>
    public sealed record AllocationResponse(Guid InstanceId, string RecipientPlayerId, string? DrawRedirectOutcome, bool IsTestCopy);

    /// <summary>One deck instance. A test copy (#644) is its own row, next to the card's real one;
    /// a copy parked at <c>test_spent</c> is left out.</summary>
    public sealed record CardAssignment(
        Guid CardId, string Name, string Tier, Guid InstanceId, string Location,
        string? HeldByPlayer, string? HeldByDisplayName, string? HeldByEmail, bool IsTestCopy);

    public sealed record DeleteRoundRequest(string? Reason);

    public static IEndpointRouteBuilder MapAdmin(this IEndpointRouteBuilder app)
    {
        app.MapGet("/admin/card-assignments", async (HttpContext http, RoomStore store, CancellationToken ct) =>
            Results.Ok(await store.Read(http.GetCaller(), async s =>
            {
                await RequireAdmin(s, "admin_required", ct);
                return await CardAssignments(s, ct);
            }, ct)))
            .Produces<List<CardAssignment>>().WithName("adminGetCardAssignments");

        app.MapPost("/admin/cards/{cardId:guid}/allocation", async (Guid cardId, AllocateRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
            Results.Ok(await store.Filler(http.GetCaller(), s => Allocate(s, cardId, body, ct), ct)))
            .Produces<AllocationResponse>().WithName("adminAllocateSpellCard");

        app.MapDelete("/admin/cards/{cardId:guid}/allocation", async (Guid cardId, Guid? instanceId, HttpContext http, RoomStore store, CancellationToken ct) =>
        {
            await store.Filler(http.GetCaller(), async s => { await Unassign(s, cardId, instanceId, ct); return 0; }, ct);
            return Results.NoContent();
        }).Produces(StatusCodes.Status204NoContent).WithName("adminUnassignSpellCard");

        app.MapPost("/rounds/{roundId:guid}/admin-delete", async (Guid roundId, DeleteRoundRequest body, HttpContext http, RoomStore store, CancellationToken ct) =>
            Results.Ok(new RoundCommandEndpoints.CommandResponse(
                await store.Filler(http.GetCaller(), s => DeleteRound(s, roundId, body.Reason, ct), ct))))
            .Produces<RoundCommandEndpoints.CommandResponse>().WithName("adminDeleteRound");

        app.MapPost("/test-room/end-session", async (HttpContext http, RoomStore store, CancellationToken ct) =>
            Results.Ok(new RoundCommandEndpoints.CommandResponse(
                await store.Filler(http.GetCaller(), s => EndTestSession(s, ct), ct))))
            .Produces<RoundCommandEndpoints.CommandResponse>().WithName("endTestSession");
        return app;
    }

    /// <summary>The caller, once they are known to be an admin; <paramref name="code"/> otherwise.</summary>
    private static async Task<string> RequireAdmin(StoreSession s, string code, CancellationToken ct)
    {
        var caller = await s.CurrentPlayerId(ct: ct);
        if (await Scalar(s, ct, "select is_admin from public.players where id = @id", ("id", caller)) is not true)
            throw new CommandRefusal(code, "caller is not an admin");
        return caller;
    }

    private static async Task<List<CardAssignment>> CardAssignments(StoreSession s, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select sc.id, sc.name, sc.tier, sdi.id, sdi.location, sdi.held_by_player, p.display_name, p.email, sdi.is_test_copy
              from public.spell_cards sc
              join public.spell_deck_instances sdi on sdi.card_id = sc.id
              left join public.players p on p.id = sdi.held_by_player
             where not (sdi.is_test_copy and sdi.location = 'test_spent')
             order by sc.tier, sc.name, sdi.is_test_copy, sdi.id
            """, s.Connection, s.Transaction);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var rows = new List<CardAssignment>();
        string? Text(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        while (await r.ReadAsync(ct))
            rows.Add(new CardAssignment(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetGuid(3), r.GetString(4), Text(5), Text(6), Text(7), r.GetBoolean(8)));
        return rows;
    }

    /// <summary>SQL <c>admin_allocate_spell_card</c>: reads in SQL's order (the card's instance
    /// row locked first, then the mark through its bridge, which locks the mark's cast row), lets
    /// <see cref="CardAllocation"/> decide, then lands the card with an <c>admin_allocation</c>
    /// spell_draws row and stamps a spent mark. A Test Player gets a new test copy instead of the
    /// real instance (#644), so the real holder is never touched.</summary>
    private static async Task<AllocationResponse> Allocate(StoreSession s, Guid cardId, AllocateRequest body, CancellationToken ct)
    {
        await RequireAdmin(s, "admin_required", ct);
        CardAllocation.RequireMarkChoice(body.MarkChoice);
        var target = body.PlayerId;
        var targetIsTest = await Scalar(s, ct, "select is_test from public.players where id = @id", ("id", target)) as bool?;
        var targetExists = targetIsTest is not null;

        Guid? instance = null;
        string? location = null, holder = null;
        if (targetExists)
        {
            await using var cmd = new NpgsqlCommand(
                "select id, location, held_by_player from public.spell_deck_instances where card_id = @card and not is_test_copy limit 1 for update",
                s.Connection, s.Transaction);
            cmd.Parameters.AddWithValue("card", cardId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                instance = r.GetGuid(0);
                location = r.GetString(1);
                holder = r.IsDBNull(2) ? null : r.GetString(2);
            }
        }

        string? holderName = null;
        LiveDrawMark? mark = null;
        string? freeSlot = null, heldCard = null;
        var beneficiaryIsTest = false;
        if (instance is not null && location != "in_deck")
            holderName = await NameOf(s, holder, ct) ?? holder;
        // A real target stops at RFB07; a Test Player goes on to the mark and hand checks.
        if (instance is not null && (location == "in_deck" || targetIsTest is true))
        {
            mark = await LockNextDrawMark(s, target, ct);
            if (mark is not null)
            {
                freeSlot = await FreeHandSlot(s, mark.BeneficiaryId, ct);
                beneficiaryIsTest = await Scalar(s, ct, "select is_test from public.players where id = @id", ("id", mark.BeneficiaryId)) is true;
            }
            heldCard = await Scalar(s, ct, """
                select sc.name from public.spell_deck_instances sdi
                  join public.spell_cards sc on sc.id = sdi.card_id
                 where sdi.held_by_player = @player and sdi.location in ('held', 'pending_swap')
                 limit 1
                """, ("player", target)) as string;
        }

        var plan = CardAllocation.Decide(
            new AllocationFacts(targetExists, instance, location, holderName, mark, freeSlot, heldCard, targetIsTest is true, beneficiaryIsTest),
            target, body.MarkChoice);

        var landed = plan.InstanceId;
        if (plan.TestCopy)
            landed = (Guid)(await Scalar(s, ct, """
                insert into public.spell_deck_instances (card_id, location, held_by_player, is_test_copy)
                values (@card, @slot, @player, true)
                returning id
                """, ("card", cardId), ("slot", plan.Slot), ("player", plan.Recipient)))!;
        else
            await Exec(s, ct, "update public.spell_deck_instances set location = @slot, held_by_player = @player where id = @id",
                ("slot", plan.Slot), ("player", plan.Recipient), ("id", plan.InstanceId));
        var drawId = (Guid)(await Scalar(s, ct, """
            insert into public.spell_draws (player_id, card_instance_id, trigger)
            values (@player, @instance, 'admin_allocation')
            returning id
            """, ("player", plan.Recipient), ("instance", landed)))!;
        if (plan.SpendMark is { } cast)
            await Exec(s, ct, """
                update public.spell_casts
                   set cast_inputs = coalesce(cast_inputs, '{}'::jsonb)
                                     || jsonb_build_object('consumed_by_draw', @draw, 'draw_redirect_outcome', @outcome::text)
                 where id = @cast
                """, ("draw", drawId), ("outcome", plan.Outcome!), ("cast", cast));
        return new AllocationResponse(landed, plan.Recipient, plan.Outcome, plan.TestCopy);
    }

    /// <summary>SQL <c>admin_unassign_spell_card</c>: a held or pending-swap card back to the deck.
    /// spell_draws is an append-only history, so it is left alone. With no
    /// <paramref name="instanceId"/> it acts on the card's real instance. A test copy (#644) never
    /// goes back to the deck: it is deleted, with its admin-allocation draw rows.</summary>
    private static async Task Unassign(StoreSession s, Guid cardId, Guid? instanceId, CancellationToken ct)
    {
        await RequireAdmin(s, "admin_required", ct);
        await using var cmd = new NpgsqlCommand(instanceId is null
            ? "select id, location, is_test_copy from public.spell_deck_instances where card_id = @card and not is_test_copy limit 1 for update"
            : "select id, location, is_test_copy from public.spell_deck_instances where card_id = @card and id = @instance for update",
            s.Connection, s.Transaction);
        cmd.Parameters.AddWithValue("card", cardId);
        if (instanceId is { } id) cmd.Parameters.AddWithValue("instance", id);
        Guid instance;
        string location;
        bool copy;
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) throw new CommandRefusal("card_not_found", "unknown card");
            instance = r.GetGuid(0);
            location = r.GetString(1);
            copy = r.GetBoolean(2);
        }
        if (location is "in_deck" or "test_spent")
            throw new CommandRefusal("card_not_assigned", "that card is not currently assigned to anyone");
        if (copy) await RetireTestCopies(s, ct, instance);
        else await Exec(s, ct, "update public.spell_deck_instances set location = 'in_deck', held_by_player = null where id = @id", ("id", instance));
    }

    /// <summary>Deletes test copies (#644), one or all, with their draw rows. A copy some Cast Log
    /// row still references (the foreign key has no ON DELETE action) is parked at
    /// <c>test_spent</c> instead; End Test Session deletes it once its rounds are gone.</summary>
    private static async Task RetireTestCopies(StoreSession s, CancellationToken ct, Guid? only = null)
    {
        const string Which = "is_test_copy and (@only::uuid is null or id = @only::uuid)";
        object one = (object?)only ?? DBNull.Value;
        await Exec(s, ct, $"""
            delete from public.spell_draws
             where card_instance_id in (select id from public.spell_deck_instances where {Which})
            """, ("only", one));
        await Exec(s, ct, $"""
            delete from public.spell_deck_instances sdi
             where {Which}
               and not exists (select 1 from public.spell_casts sc where sc.card_instance_id = sdi.id)
            """, ("only", one));
        await Exec(s, ct, $"update public.spell_deck_instances set location = 'test_spent', held_by_player = null where {Which}",
            ("only", one));
    }

    /// <summary>SQL <c>admin_delete_round</c>: audit row, cascade delete, then the modifier cache
    /// recomputed for the brewer and every persistent-modifier target of the round, captured before
    /// the cascade removes their rows. Announces the room once (best effort, as a Filler).</summary>
    private static async Task<long?> DeleteRound(StoreSession s, Guid roundId, string? reason, CancellationToken ct)
    {
        var caller = await RequireAdmin(s, "admin_required_delete_round", ct);
        var trimmed = (reason ?? "").Trim();
        if (trimmed.Length == 0) throw new CommandRefusal("delete_round_reason_required", "reason is required");

        Guid room;
        string status;
        string? startedBy;
        DateTime startedAt;
        string? brewer;
        int? gain;
        await using (var cmd = new NpgsqlCommand("""
            select room_id, status, started_by, started_at, brewer_id, brewer_modifier_gain
              from public.rounds where id = @id for update
            """, s.Connection, s.Transaction))
        {
            cmd.Parameters.AddWithValue("id", roundId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new CommandRefusal("round_not_found", "round not found");
            room = r.GetGuid(0);
            status = r.GetString(1);
            startedBy = r.IsDBNull(2) ? null : r.GetString(2);
            startedAt = r.GetDateTime(3);
            brewer = r.IsDBNull(4) ? null : r.GetString(4);
            gain = r.IsDBNull(5) ? null : r.GetInt32(5);
        }

        var affected = new List<string>();
        await using (var cmd = new NpgsqlCommand("""
            select distinct p from (
              select @brewer::text as p
              union
              select sc.target_player_id from public.spell_casts sc
               where sc.round_id = @id
                 and sc.effect_kind in ('persistent_modifier_transfer', 'persistent_modifier_spend')
            ) t where p is not null
            """, s.Connection, s.Transaction))
        {
            cmd.Parameters.AddWithValue("id", roundId);
            cmd.Parameters.AddWithValue("brewer", (object?)brewer ?? DBNull.Value);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) affected.Add(r.GetString(0));
        }

        var reverted = status == "resolved" && brewer is not null && (gain ?? 0) != 0 ? gain!.Value : 0;
        await Exec(s, ct, """
            insert into public.admin_round_deletions
              (round_id, room_id, round_status, round_started_by, round_started_at, actor_player_id, reason,
               brewer_id, brewer_modifier_gain_reverted)
            values (@round, @room, @status, @startedBy, @startedAt, @actor, @reason, @brewer, @gain)
            """, ("round", roundId), ("room", room), ("status", status), ("startedBy", (object?)startedBy ?? DBNull.Value), ("startedAt", startedAt),
            ("actor", caller), ("reason", trimmed), ("brewer", (object?)brewer ?? DBNull.Value), ("gain", reverted));
        await Exec(s, ct, "delete from public.rounds where id = @id", ("id", roundId));

        // _rr_recompute_modifier_cache (ported at #664): the cache goes back to what the remaining history sums to.
        foreach (var player in affected)
        {
            var parts = await ModAdjReads.Sums(s, room, player, ct);
            await Exec(s, ct, "update public.room_players set modifier = @value where room_id = @room and player_id = @player",
                ("room", room), ("player", player), ("value", parts.CupsMade + parts.Adjustments + parts.SpellEffects));
        }
        return await s.BumpAndAnnounce(room, Announce.BestEffort, ct);
    }

    /// <summary>SQL <c>end_test_session</c>: clears the Test Room's effects and rounds, zeroes its
    /// modifiers, and clears the caller's own Acting As pointer. Then every test copy goes (#644),
    /// after the rounds, so their Cast Log rows no longer hold the copies. Announces the Test Room once.</summary>
    private static async Task<long?> EndTestSession(StoreSession s, CancellationToken ct)
    {
        var caller = await RequireAdmin(s, "admin_required", ct);
        var room = await Scalar(s, ct, "select id from public.rooms where is_test limit 1") as Guid?
            ?? throw new CommandRefusal("test_room_not_found", "test room not found");

        await Exec(s, ct, "delete from public.spell_active_effects where room_id = @room", ("room", room));
        await Exec(s, ct, "delete from public.rounds where room_id = @room", ("room", room));
        await Exec(s, ct, "update public.room_players set modifier = 0 where room_id = @room", ("room", room));
        await Exec(s, ct, "delete from public.admin_acting_as where admin_player_id = @me", ("me", caller));
        await RetireTestCopies(s, ct);
        return await s.BumpAndAnnounce(room, Announce.BestEffort, ct);
    }

    /// <summary>Bridge: <c>_lock_next_draw_mark</c>, the one live-mark read (it locks the mark's
    /// cast row). Kept in SQL because the bridged <c>_land_drawn_instance</c> still calls it.</summary>
    private static async Task<LiveDrawMark?> LockNextDrawMark(StoreSession s, string player, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "select beneficiary_id, source_cast_id from public._lock_next_draw_mark(@player)", s.Connection, s.Transaction);
        cmd.Parameters.AddWithValue("player", player);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new LiveDrawMark(r.GetString(0), r.GetGuid(1)) : null;
    }

    /// <summary>A C# copy of the read <c>_rr_free_hand_slot</c>: held for an empty hand,
    /// pending_swap when holding one, null when both slots are taken.</summary>
    private static async Task<string?> FreeHandSlot(StoreSession s, string player, CancellationToken ct) =>
        await Scalar(s, ct, """
            select case
              when not exists (select 1 from public.spell_deck_instances where held_by_player = @player and location = 'held') then 'held'
              when not exists (select 1 from public.spell_deck_instances where held_by_player = @player and location = 'pending_swap') then 'pending_swap'
            end
            """, ("player", player)) as string;

    private static async Task<string?> NameOf(StoreSession s, string? player, CancellationToken ct) =>
        player is null ? null
        : await Scalar(s, ct, "select coalesce(display_name, email) from public.players where id = @id", ("id", player)) as string;

    private static async Task<object?> Scalar(StoreSession s, CancellationToken ct, string sql, params (string Name, object Value)[] args)
    {
        await using var cmd = new NpgsqlCommand(sql, s.Connection, s.Transaction);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return await cmd.ExecuteScalarAsync(ct) is { } v and not DBNull ? v : null;
    }

    private static async Task Exec(StoreSession s, CancellationToken ct, string sql, params (string Name, object Value)[] args)
    {
        await using var cmd = new NpgsqlCommand(sql, s.Connection, s.Transaction);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
