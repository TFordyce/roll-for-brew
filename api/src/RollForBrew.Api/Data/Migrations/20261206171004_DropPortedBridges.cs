using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RollForBrew.Api.Data.Migrations
{
    /// <summary>
    /// Issue #664 (#570b, spec #533): drop the SQL whose C# port shipped in the previous PR. Merge this only after
    /// that API revision is live: the revision before it still calls <c>open_reaction_window</c>,
    /// <c>_rr_finish_compelled_cast</c> and <c>attach_pre_roll_forced_reroll_casts</c>.
    ///
    /// Reachability over the latest live bodies (comments and strings stripped), rooted at C# string literals, the
    /// generic <c>Bridge</c> writes, triggers, policies, views and the Auth hooks, finds these eight unreachable:
    /// <c>open_reaction_window</c> and what only it called (<c>attach_pre_roll_forced_reroll_casts</c>,
    /// <c>attach_pre_roll_roll_pair_transform_casts</c>, <c>close_reaction_window</c>,
    /// <c>count_eligible_reaction_holders</c>, <c>_is_reaction_source</c>, <c>holds_usable_reaction_card</c>), and
    /// <c>_rr_finish_compelled_cast</c>. <c>_compelled_outstanding</c> and <c>_fan_out_table_placeholder_casts</c>
    /// stay: other SQL and C# bridges still call them.
    ///
    /// <c>_rr_recompute_modifier_cache</c> stays for <c>_rr_scrap_round</c>, but C# no longer calls it, so
    /// <c>rfb_api</c> loses its grant.
    ///
    /// Down is empty: the dropped functions are not restored. Revert to 0185 instead.
    /// </summary>
    public partial class DropPortedBridges : Migration
    {
        /// <inheritdoc />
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
                         'open_reaction_window', 'attach_pre_roll_forced_reroll_casts',
                         'attach_pre_roll_roll_pair_transform_casts', 'close_reaction_window',
                         'count_eligible_reaction_holders', '_is_reaction_source', 'holds_usable_reaction_card',
                         '_rr_finish_compelled_cast'
                       ])
                  loop
                    execute format('drop function %s', fn);
                  end loop;
                end
                $$;

                revoke execute on function public._rr_recompute_modifier_cache(uuid, text) from rfb_api;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
