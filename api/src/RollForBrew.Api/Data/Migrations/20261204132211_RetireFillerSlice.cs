using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RollForBrew.Api.Data.Migrations
{
    /// <summary>
    /// Issue #662 (spec #533): retire the Filler slice, the last strangler retire. Its 11 flags went on globally on
    /// 4 Dec 2026 and Tom shipped on tests, with no log gate. The app half of the same PR removed every caller, so
    /// no deployed build reaches what this drops.
    ///
    /// The ten Filler entry points C# replaced (#565-#568). Reachability over the live function bodies (comments and
    /// strings stripped), rooted at TS <c>.rpc</c> calls, C# string literals (each checked by hand), triggers,
    /// policies, views and cron jobs, finds no other caller of any of them, and leaves each callee reachable:
    /// <c>current_player_id</c> (the Acting As bridge), <c>player_has_eligible_spell_cast</c> (called by
    /// <c>get_player_spell_collection</c>) and <c>_rr_spell_modifier_delta</c> (called by the C# Round Deletion
    /// bridge <c>_rr_recompute_modifier_cache</c>). So no helper goes; the rest of db/sql is #664's job.
    ///
    /// Then <c>port_flags</c>: no TS or C# code reads it any more, so the table goes with its 23 race-guard rows
    /// (0180-0182) and its select policy. The previous app build, which can serve for a minute or two after this
    /// applies, then reads no flag on the Filler wrappers and falls back to the dropped <c>.rpc</c> until the new build
    /// serves. #662 asks for the rows to go here anyway, with no race-guard release after it.
    ///
    /// Down restores the empty table only. The dropped functions are not restored: revert to 0183 instead.
    /// </summary>
    public partial class RetireFillerSlice : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                do $$
                declare
                  fn regprocedure;
                begin
                  for fn in
                    select p.oid::regprocedure
                      from pg_proc p
                     where p.pronamespace = 'public'::regnamespace
                       and p.proname = any (array[
                         'submit_order', 'get_acting_as', 'submit_brew_rating', 'withdraw_brew_rating',
                         'rate_spell_card', 'withdraw_spell_card_rating', 'log_modifier_adjustment',
                         'delete_modifier_adjustment', 'admin_delete_modifier_adjustment', 'get_modifier_breakdown'
                       ])
                  loop
                    execute format('drop function %s', fn);
                  end loop;
                end
                $$;
                """);

            migrationBuilder.DropTable(
                name: "port_flags");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "port_flags",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    room_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    slice = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("port_flags_pkey", x => x.id);
                    table.ForeignKey(
                        name: "port_flags_room_id_fkey",
                        column: x => x.room_id,
                        principalTable: "rooms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "port_flags_slice_room_id_key",
                table: "port_flags",
                columns: new[] { "slice", "room_id" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }
    }
}
