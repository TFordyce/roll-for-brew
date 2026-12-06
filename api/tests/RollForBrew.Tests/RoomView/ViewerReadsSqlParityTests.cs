using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using RollForBrew.Api.Problems;
using RollForBrew.Domain.RoomView;
using RollForBrew.Domain.Snapshot;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests.RoomView;

/// <summary>#665 parity: the C# viewer reads against the 15 SQL reads they replace, for every viewer
/// of every room in <see cref="ViewerReadsScenario"/>. This file goes with the SQL in the drop PR;
/// <see cref="ViewerReadsTests"/> pins the same answers after that.</summary>
public class ViewerReadsSqlParityTests(ViewerReadsScenario sc) : IClassFixture<ViewerReadsScenario>
{
    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (var viewer in new[] { "A", "B", "C", "D", "E", "F", "F as A" })
            foreach (var room in new[] { "R0", "R1", "Test" })
                data.Add(viewer, room);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task CSharp_reads_match_the_sql_reads(string viewer, string room)
    {
        var caller = viewer switch
        {
            "A" => sc.A, "B" => sc.B, "C" => sc.C, "D" => sc.D, "E" => sc.E, _ => sc.F,
        };
        var roomId = room switch { "R0" => sc.R0, "R1" => sc.R1, _ => sc.TestRoom };
        await sc.SetActingAs(sc.F, viewer == "F as A" ? sc.A : null);
        try
        {
            var sql = await Sql(caller, roomId);
            if (sql is null)
            {
                await Assert.ThrowsAsync<ProblemException>(() => sc.CSharp(caller, roomId));
                return;
            }
            var (_, cs) = await sc.CSharp(caller, roomId);
            Assert.Equal(Canon(sql), Canon(cs));
        }
        finally { await sc.SetActingAs(sc.F, null); }
    }

    /// <summary>Lists whose order SQL left to the plan are compared as sets.</summary>
    private static string Canon(ViewerReads r) => JsonSerializer.Serialize(r with
    {
        HeldCards = [.. r.HeldCards.OrderBy(c => c.InstanceId)],
        EffectBadges = [.. r.EffectBadges.OrderBy(b => b.EffectId)],
        Dispellable = [.. r.Dispellable.OrderBy(d => d.EffectId)],
        PendingCasts = [.. r.PendingCasts.OrderBy(c => c.CastId)],
        ExpectedRollerIds = [.. r.ExpectedRollerIds.Order(StringComparer.Ordinal)],
        ReactionWindow = null,
        ReactionPendingPlayers = [],
        SkipVote = null,
    }, RoundSnapshot.Json);

    /// <summary>The reads as <c>RoomViewLoader</c> made them before #665; null when SQL refused.</summary>
    private async Task<ViewerReads?> Sql(TestUser caller, Guid room)
    {
        try
        {
            return await sc.Db.AsCaller(caller, async (conn, tx) =>
            {
                Guid? round = null; var closed = false; var layer = 0;
                await using (var a = new NpgsqlCommand(
                    "select id, status, current_layer from public.rounds where room_id = @room and status in ('open', 'closed')", conn, tx))
                {
                    a.Parameters.AddWithValue("room", room);
                    await using var rd = await a.ExecuteReaderAsync();
                    if (await rd.ReadAsync()) { round = rd.GetGuid(0); closed = rd.GetString(1) == "closed"; layer = rd.GetInt32(2); }
                }
                await using var cmd = new NpgsqlCommand(Bridges, conn, tx);
                cmd.Parameters.Add(new NpgsqlParameter("room", NpgsqlDbType.Uuid) { Value = room });
                cmd.Parameters.Add(new NpgsqlParameter("round", NpgsqlDbType.Uuid) { Value = (object?)round ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("closed", NpgsqlDbType.Boolean) { Value = closed });
                cmd.Parameters.Add(new NpgsqlParameter("layer", NpgsqlDbType.Integer) { Value = layer });
                var json = (string)(await cmd.ExecuteScalarAsync())!;
                return JsonSerializer.Deserialize<ViewerReads>(json, RoundSnapshot.Json)!;
            });
        }
        catch (PostgresException e) when (e.MessageText.Contains("not a member of this room"))
        {
            return null;
        }
    }

    // RoomViewLoader.Bridges before #665, verbatim.
    private const string Bridges = """
        select jsonb_build_object(
          'held_cards', coalesce((select jsonb_agg(to_jsonb(t)) from public.get_my_spell_cards(@room) t), '[]'),
          'pending_spell_draw', (select to_jsonb(t) from public.get_my_pending_spell_draw() t limit 1),
          'effect_badges', coalesce((select jsonb_agg(to_jsonb(t)) from public.get_room_active_effects(@room) t), '[]'),
          'pending_dice', case when @round is null then '[]'::jsonb
              else coalesce((select jsonb_agg(to_jsonb(t)) from public.get_my_pending_spell_dice(@round) t), '[]') end,
          'dispellable', case when @round is null then '[]'::jsonb
              else coalesce((select jsonb_agg(to_jsonb(t)) from public.get_dispellable_active_effects(@round) t), '[]') end,
          'heist_target_ids', case when @round is null then '[]'::jsonb
              else coalesce((select jsonb_agg(h) from public.get_heist_targets(@round) h), '[]') end,
          'last_drip_preview', case when @round is null then null
              else public.get_last_drip_preview(@round) end,
          'pending_casts', case when @round is null or not @closed then '[]'::jsonb
              else coalesce((select jsonb_agg(to_jsonb(t)) from public.get_my_pending_casts(@round) t), '[]') end,
          'compelled_cast', case when @round is null or not @closed then null
              else (select to_jsonb(t) from public.get_my_compelled_cast(@round) t limit 1) end,
          'compelled_step', case when @round is null or not @closed then null
              else (select to_jsonb(t) from public.get_compelled_cast_step(@round) t limit 1) end,
          'revolt_picker_id', case when @round is null or not @closed then null
              else to_jsonb(public.get_tea_party_revolt_picker(@round)) end,
          'reaction_stack', case when @round is null or not @closed then '[]'::jsonb
              else coalesce((select jsonb_agg(to_jsonb(t) order by t.seq) from public.get_reaction_stack(@round) t), '[]') end,
          'courage_tokens', case when @round is null or not @closed then '[]'::jsonb
              else coalesce((select jsonb_agg(to_jsonb(t)) from public.get_my_courage_tokens(@round) t), '[]') end,
          'expected_roller_ids', case when @round is null or not @closed then '[]'::jsonb
              else coalesce((select jsonb_agg(t.player_id) from public.get_expected_layer_roller_ids(@round, @layer) t), '[]') end,
          'layer_zero_window_closed_at', case when @round is null or not @closed or @layer <> 0 then null
              else to_jsonb(public.get_layer_zero_window_closed_at(@round)) end
        )::text
        """;
}
