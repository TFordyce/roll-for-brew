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
    /// Race guard: <c>port_flags</c> and every row in it stay. Supabase applies this on merge a few minutes before
    /// Vercel deploys, and the previous app build, still serving then, reads the Filler flags. With the rows on it
    /// keeps calling the API, which needs none of the dropped SQL; with the table gone it would fall back to the
    /// dropped <c>.rpc</c>. The new build and C# read no flag. #664's migration drops the table.
    ///
    /// Down is empty: the dropped functions are not restored. Revert to 0183 instead.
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
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
