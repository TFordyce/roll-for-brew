using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>The API's JWT and problem handling. Each case probes one plain authenticated read; until #662 that was
/// <c>GET /acting-as</c>, which went with its last caller.</summary>
public class ApiAuthHttpTests(ApiHost api) : IClassFixture<ApiHost>
{
    private static readonly string Probe = $"/rooms/{Guid.NewGuid()}/modifier-adjustments";

    private static async Task<JsonElement> Problem(HttpResponseMessage res)
    {
        Assert.Equal("application/problem+json", res.Content.Headers.ContentType?.MediaType);
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(json.TryGetProperty("code", out _));
        Assert.True(json.TryGetProperty("title", out _));
        Assert.Equal((int)res.StatusCode, json.GetProperty("status").GetInt32());
        return json;
    }

    [Fact]
    public async Task Missing_token_is_401_problem()
    {
        var res = await api.Client().GetAsync(Probe);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        Assert.Equal("unauthenticated", (await Problem(res)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Garbage_token_is_401_problem()
    {
        var res = await api.Client("not-a-jwt").GetAsync(Probe);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        await Problem(res);
    }

    [Fact]
    public async Task Expired_token_is_401()
    {
        var u = await api.Db.AddUser("g-expired");
        var res = await api.Client(api.Token(u, TimeSpan.FromHours(-1))).GetAsync(Probe);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Token_signed_by_a_foreign_key_is_401()
    {
        var u = await api.Db.AddUser("g-foreign");
        var res = await api.Client(api.Foreign(u)).GetAsync(Probe);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Wrong_audience_and_wrong_issuer_are_401()
    {
        var u = await api.Db.AddUser("g-aud");
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.Client(api.Token(u, audience: "someone-else")).GetAsync(Probe)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.Client(api.Token(u, issuer: "https://evil.example/auth/v1")).GetAsync(Probe)).StatusCode);
    }

    [Fact]
    public async Task The_caller_is_never_client_supplied()
    {
        var admin = await api.Db.AddUser("g-admin-own", admin: true);
        var other = await api.Db.AddUser("g-admin-other", admin: true);
        await api.Db.AddUser("g-other-target");

        var client = api.Client(api.Token(admin));
        client.DefaultRequestHeaders.Add("X-Acting-As", "g-other-target");
        client.DefaultRequestHeaders.Add("X-Admin-Player-Id", other.PlayerId);
        var res = await client.PutAsJsonAsync($"/acting-as?adminPlayerId={other.PlayerId}&player={other.PlayerId}",
            new { targetPlayerId = "g-other-target", adminPlayerId = other.PlayerId });

        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.Equal("g-other-target", await api.Db.Scalar<string>(
            "select acting_as_player_id from public.admin_acting_as where admin_player_id = 'g-admin-own'"));
        Assert.Equal(0L, await api.Db.Scalar<long>(
            "select count(*) from public.admin_acting_as where admin_player_id = 'g-admin-other'"));
    }

    [Fact]
    public async Task User_with_no_auth_row_gets_a_problem_not_raw_sqlstate()
    {
        var ghost = new TestUser(Guid.NewGuid(), "ghost");
        var res = await api.Client(api.Token(ghost)).GetAsync(Probe);
        var body = await res.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.InternalServerError, res.StatusCode);
        Assert.Equal("application/problem+json", res.Content.Headers.ContentType?.MediaType);
        Assert.Contains("internal_error", body);
        Assert.DoesNotContain("P0001", body);
        Assert.DoesNotContain("current_player_id", body);
    }

    [Fact]
    public async Task Health_stays_anonymous()
    {
        Assert.Equal(HttpStatusCode.OK, (await api.Client().GetAsync("/health")).StatusCode);
    }
}
