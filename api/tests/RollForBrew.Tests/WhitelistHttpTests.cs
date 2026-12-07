using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>#679: the admin whitelist endpoints over HTTP, against real Postgres as <c>rfb_api</c> (so migration 0190's
/// narrower grant is what they run under). Each test uses its own email domain, since the class shares one database.</summary>
public class WhitelistHttpTests(ApiHost api) : IClassFixture<ApiHost>
{
    private static int _seq;

    private async Task<TestUser> User(string tag, bool admin = false) => await api.Db.AddUser($"{tag}-{Interlocked.Increment(ref _seq)}", admin);

    private static string Domain() => $"wl{Interlocked.Increment(ref _seq)}.test";

    private Task<HttpResponseMessage> Add(TestUser who, params string[] emails) =>
        api.Client(api.Token(who)).PostAsync("/admin/whitelist", JsonContent.Create(new { emails }));

    private Task<HttpResponseMessage> Remove(TestUser who, string email) =>
        api.Client(api.Token(who)).DeleteAsync($"/admin/whitelist/{Uri.EscapeDataString(email)}");

    private Task<long> Rows(string domain) =>
        api.Db.Scalar<long>($"select count(*) from public.whitelist where lower(email) like '%@{domain}'");

    private static async Task<JsonElement> Json(HttpResponseMessage res) => await res.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<(HttpStatusCode Status, string Code)> Problem(HttpResponseMessage res) =>
        (res.StatusCode, (await Json(res)).GetProperty("code").GetString()!);

    private static string[] Strings(JsonElement body, string name) =>
        body.GetProperty(name).EnumerateArray().Select(e => e.GetString()!).ToArray();

    [Fact]
    public async Task Every_whitelist_endpoint_needs_a_token()
    {
        var anon = api.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/admin/whitelist")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsync("/admin/whitelist", JsonContent.Create(new { emails = new[] { "a@b.test" } }))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.DeleteAsync("/admin/whitelist/a%40b.test")).StatusCode);
    }

    [Fact]
    public async Task Every_whitelist_endpoint_refuses_a_non_admin_and_changes_nothing()
    {
        var player = await User("player");
        var domain = Domain();
        await api.Db.Execute($"insert into public.whitelist (email) values ('kept@{domain}')");

        Assert.Equal((HttpStatusCode.Forbidden, "admin_required"), await Problem(await api.Client(api.Token(player)).GetAsync("/admin/whitelist")));
        Assert.Equal((HttpStatusCode.Forbidden, "admin_required"), await Problem(await Add(player, $"new@{domain}")));
        Assert.Equal((HttpStatusCode.Forbidden, "admin_required"), await Problem(await Remove(player, $"kept@{domain}")));
        // The admin check runs before validation, so a non-admin learns nothing from a bad payload either.
        Assert.Equal((HttpStatusCode.Forbidden, "admin_required"), await Problem(await Add(player, "not-an-email")));

        Assert.Equal(1, await Rows(domain));
        Assert.Equal(1, await api.Db.Scalar<long>($"select count(*) from public.whitelist where email = 'kept@{domain}'"));
    }

    [Fact]
    public async Task Add_trims_lowercases_and_reports_what_was_added()
    {
        var admin = await User("admin", admin: true);
        var domain = Domain();

        var res = await Add(admin, $"  Alice@{domain.ToUpperInvariant()} ", $"bob@{domain}");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await Json(res);
        Assert.Equal(new[] { $"alice@{domain}", $"bob@{domain}" }, Strings(body, "added"));
        Assert.Empty(Strings(body, "alreadyWhitelisted"));
        Assert.Equal(1, await api.Db.Scalar<long>($"select count(*) from public.whitelist where email = 'alice@{domain}'"));
        Assert.Equal(2, await Rows(domain));
    }

    [Fact]
    public async Task Add_skips_repeats_and_emails_already_on_the_list_in_any_case()
    {
        var admin = await User("admin", admin: true);
        var domain = Domain();
        // A row typed into the SQL editor in mixed case still counts, as it does for the Auth hooks.
        await api.Db.Execute($"insert into public.whitelist (email) values ('Old@{domain}')");

        var res = await Add(admin, $"old@{domain}", $"new@{domain}", $"NEW@{domain}", "", "   ");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await Json(res);
        Assert.Equal(new[] { $"new@{domain}" }, Strings(body, "added"));
        Assert.Equal(new[] { $"old@{domain}" }, Strings(body, "alreadyWhitelisted"));
        Assert.Equal(2, await Rows(domain));

        var again = await Json(await Add(admin, $"new@{domain}"));
        Assert.Empty(Strings(again, "added"));
        Assert.Equal(new[] { $"new@{domain}" }, Strings(again, "alreadyWhitelisted"));
    }

    [Fact]
    public async Task Add_refuses_the_whole_request_when_any_email_is_malformed()
    {
        var admin = await User("admin", admin: true);
        var domain = Domain();

        foreach (var bad in new[] { "no-at-sign", "two@@signs.test", "spaces in@x.test", "nodot@localhost", $"{new string('a', 250)}@{domain}" })
        {
            var res = await Add(admin, $"good@{domain}", bad);
            var (status, code) = await Problem(res);
            Assert.Equal((HttpStatusCode.BadRequest, "whitelist_email_invalid"), (status, code));
        }
        var detail = (await Json(await Add(admin, "nope"))).GetProperty("detail").GetString();
        Assert.Contains("nope", detail);
        Assert.Equal(0, await Rows(domain));
    }

    [Fact]
    public async Task Add_refuses_an_empty_or_oversized_list()
    {
        var admin = await User("admin", admin: true);
        var domain = Domain();

        Assert.Equal((HttpStatusCode.BadRequest, "whitelist_emails_required"), await Problem(await Add(admin)));
        Assert.Equal((HttpStatusCode.BadRequest, "whitelist_emails_required"), await Problem(await Add(admin, " ", "")));
        Assert.Equal((HttpStatusCode.BadRequest, "whitelist_emails_required"),
            await Problem(await api.Client(api.Token(admin)).PostAsync("/admin/whitelist", JsonContent.Create(new { }))));
        var many = Enumerable.Range(0, 101).Select(i => $"p{i}@{domain}").ToArray();
        Assert.Equal((HttpStatusCode.BadRequest, "whitelist_too_many_emails"), await Problem(await Add(admin, many)));
        Assert.Equal(0, await Rows(domain));
    }

    [Fact]
    public async Task List_returns_every_email_in_order()
    {
        var admin = await User("admin", admin: true);
        var domain = Domain();
        await api.Db.Execute($"insert into public.whitelist (email) values ('zed@{domain}'), ('Amy@{domain}')");

        var res = await api.Client(api.Token(admin)).GetAsync("/admin/whitelist");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var mine = (await Json(res)).EnumerateArray()
            .Select(e => e.GetProperty("email").GetString()!).Where(e => e.EndsWith($"@{domain}")).ToArray();
        Assert.Equal(new[] { $"Amy@{domain}", $"zed@{domain}" }, mine);
    }

    [Fact]
    public async Task Remove_deletes_the_email_in_any_case_and_404s_when_it_is_not_there()
    {
        var admin = await User("admin", admin: true);
        var domain = Domain();
        await api.Db.Execute($"insert into public.whitelist (email) values ('Gone@{domain}'), ('stays@{domain}')");

        Assert.Equal(HttpStatusCode.NoContent, (await Remove(admin, $" gone@{domain} ")).StatusCode);
        Assert.Equal(1, await Rows(domain));
        Assert.Equal((HttpStatusCode.NotFound, "whitelist_email_not_found"), await Problem(await Remove(admin, $"gone@{domain}")));
    }
}
