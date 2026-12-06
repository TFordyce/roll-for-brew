using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RollForBrew.Api.Data.Migrations
{
    /// <summary>
    /// The EF baseline (#569, ADR 0012). Every table, index and key in the model already
    /// exists: the hand-written supabase/migrations before this one built them. So Up()
    /// creates nothing, and the scripted file (0183_ef_baseline.sql) only creates EF's history
    /// table and records this migration as applied. The target model in the Designer file is
    /// what later migrations diff against.
    ///
    /// The one statement here locks down the history schema. EF creates <c>rfb_ef</c> outside
    /// <c>public</c>, so PostgREST never exposes it, and nobody but its owner gets any grant.
    /// </summary>
    public partial class Baseline : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                revoke all on schema rfb_ef from public, anon, authenticated, service_role;
                revoke all on all tables in schema rfb_ef from public, anon, authenticated, service_role;
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
