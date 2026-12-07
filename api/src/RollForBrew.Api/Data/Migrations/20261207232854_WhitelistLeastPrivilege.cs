using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RollForBrew.Api.Data.Migrations
{
    /// <summary>
    /// Issue #679: the admin whitelist endpoints (<c>WhitelistEndpoints</c>) list, add and remove rows in
    /// <c>public.whitelist</c>, so <c>rfb_api</c> needs <c>select</c>, <c>insert</c> and <c>delete</c> there and
    /// nothing else. It had <c>update</c> too, from 0157's grant on every table. An email is the table's whole key, so
    /// nothing ever updates a row, and the table decides who can sign in: this takes <c>update</c> (and anything else
    /// beyond the three) away. <c>anon</c> and <c>authenticated</c> stay closed (#666), and the Auth hooks, which run as
    /// <c>supabase_auth_admin</c>, are untouched. <c>RfbApiRoleTests</c> pins the result.
    /// </summary>
    public partial class WhitelistLeastPrivilege : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                revoke all on public.whitelist from rfb_api;
                grant select, insert, delete on public.whitelist to rfb_api;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("grant update on public.whitelist to rfb_api;");
        }
    }
}
