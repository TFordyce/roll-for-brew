using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RollForBrew.Api.Data.Migrations
{
    /// <summary>
    /// Issue #664 (#570b, spec #533): drop the SQL nothing reaches any more, and the <c>port_flags</c> table.
    ///
    /// The twelve functions come from a reachability check over the latest body of every live function (built from
    /// all migrations, comments and string literals stripped). Roots: C# string literals (each hit checked by hand),
    /// TS <c>.rpc</c> calls in the app (there are none since #663), triggers, policies, views, the two Auth hooks,
    /// and cron jobs (none). Nothing reaches these twelve. Each was a read the app or the SQL rules path used to call:
    /// #663 moved <c>round_has_any_rolls</c>, <c>get_todays_modifiers</c>, <c>get_current_layer_roller_ids</c>,
    /// <c>get_player_spell_collection</c> and <c>get_in_deck_spell_cards</c> to C#, which takes
    /// <c>player_has_eligible_spell_cast</c> with it; the other six lost their last caller in earlier retires.
    ///
    /// <c>port_flags</c> was the Filler race guard (0184). Every app build since #662 and the API read no flag, so the
    /// previous build still serving when this applies doesn't read it either. Its policy goes with it.
    ///
    /// Down recreates the empty table only. The dropped functions are not restored: revert to 0184 instead.
    /// </summary>
    public partial class DropDeadSqlAndPortFlags : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "port_flags");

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
                         '_rr_effect_rounds_elapsed', 'get_current_layer_roller_ids', 'get_in_deck_spell_cards',
                         'get_pending_spell_draw', 'get_player_spell_collection', 'get_round_layer_history',
                         'get_tea_maker_override', 'get_todays_modifiers', 'player_has_eligible_spell_cast',
                         'rebuild_active_effects_projection', 'round_has_any_rolls',
                         'round_layer_zero_reaction_window_exists'
                       ])
                  loop
                    execute format('drop function %s', fn);
                  end loop;
                end
                $$;
                """);
        }

        /// <inheritdoc />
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
