using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests;

/// <summary>#663: the player reads and own-row settings writes that were PostgREST calls.</summary>
public class PlayerReadsHttpTests(ApiHost api) : IClassFixture<ApiHost>
{
    private static int _seq;

    private async Task<TestUser> User(string tag, bool admin = false) =>
        await api.Db.AddUser($"pr-{tag}-{Interlocked.Increment(ref _seq)}", admin);

    private async Task<JsonElement> Get(TestUser u, string path)
    {
        var res = await api.Client(api.Token(u)).GetAsync(path);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<string> Code(HttpResponseMessage res) =>
        (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;

    [Theory]
    [InlineData("/players/x")]
    [InlineData("/players")]
    [InlineData("/players/x/usual-drinks")]
    [InlineData("/me/settings")]
    public async Task Reads_require_a_token(string path) =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Client().GetAsync(path)).StatusCode);

    [Fact]
    public async Task Any_player_reads_any_player()
    {
        var me = await User("reader");
        var other = await User("other", admin: true);
        await api.Db.Execute($"update public.players set display_name = 'Other', avatar_url = 'https://a/b.png' where id = '{other.PlayerId}'");

        var p = await Get(me, $"/players/{other.PlayerId}");

        Assert.Equal(other.PlayerId, p.GetProperty("id").GetString());
        Assert.Equal("Other", p.GetProperty("displayName").GetString());
        Assert.Equal("https://a/b.png", p.GetProperty("avatarUrl").GetString());
        Assert.True(p.GetProperty("isAdmin").GetBoolean());
        Assert.False(p.GetProperty("isTest").GetBoolean());
    }

    [Fact]
    public async Task Unknown_player_is_404()
    {
        var me = await User("lost");
        var res = await api.Client(api.Token(me)).GetAsync("/players/nobody-at-all");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Equal("player_not_found", await Code(res));
    }

    [Fact]
    public async Task List_filters_by_is_test_and_ids_and_orders_by_name_then_email()
    {
        var me = await User("lister");
        var b = await User("b");
        var a = await User("a");
        await api.Db.Execute($"""
            update public.players set display_name = 'Zed' where id = '{b.PlayerId}';
            update public.players set display_name = 'Amy' where id = '{a.PlayerId}';
            """);

        var some = await Get(me, $"/players?ids={b.PlayerId}&ids={a.PlayerId}");
        Assert.Equal([a.PlayerId, b.PlayerId], some.EnumerateArray().Select(p => p.GetProperty("id").GetString()!).ToArray());

        var tests = await Get(me, "/players?isTest=true");
        Assert.NotEmpty(tests.EnumerateArray());
        Assert.All(tests.EnumerateArray(), p => Assert.True(p.GetProperty("isTest").GetBoolean()));

        var real = (await Get(me, "/players?isTest=false")).EnumerateArray().Select(p => p.GetProperty("id").GetString()).ToList();
        Assert.Contains(a.PlayerId, real);
        Assert.DoesNotContain(tests.EnumerateArray().First().GetProperty("id").GetString(), real);
    }

    [Fact]
    public async Task Usual_drinks_are_world_readable_and_written_only_to_the_callers_own_row()
    {
        var me = await User("drinker");
        var other = await User("watcher");

        var put = await api.Client(api.Token(me)).PutAsJsonAsync("/me/usual-drinks/tea", new { milk = "Oat", sugar = "1 Tsp", decaf = true });
        Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
        await api.Client(api.Token(me)).PutAsJsonAsync("/me/usual-drinks/tea", new { milk = "Soy", sugar = "None", decaf = false });

        var seen = (await Get(other, $"/players/{me.PlayerId}/usual-drinks")).EnumerateArray().Single();
        Assert.Equal("tea", seen.GetProperty("drinkType").GetString());
        Assert.Equal("Soy", seen.GetProperty("milk").GetString());
        Assert.Equal("None", seen.GetProperty("sugar").GetString());
        Assert.False(seen.GetProperty("decaf").GetBoolean());
        Assert.Empty((await Get(other, $"/players/{other.PlayerId}/usual-drinks")).EnumerateArray());
    }

    [Theory]
    [InlineData("juice", "Oat", "None", "usual_drink_type_invalid")]
    [InlineData("tea", "Cream", "None", "usual_drink_milk_invalid")]
    [InlineData("coffee", "Oat", "Heaps", "usual_drink_sugar_invalid")]
    public async Task Usual_drink_values_are_checked(string drinkType, string milk, string sugar, string code)
    {
        var me = await User("bad-drink");
        var res = await api.Client(api.Token(me)).PutAsJsonAsync($"/me/usual-drinks/{drinkType}", new { milk, sugar, decaf = false });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal(code, await Code(res));
        Assert.Equal(0, await api.Db.Scalar<long>($"select count(*) from public.usual_drinks where player_id = '{me.PlayerId}'"));
    }

    [Fact]
    public async Task Settings_are_null_until_set_then_read_back()
    {
        var me = await User("settings");
        Assert.Equal(JsonValueKind.Null, (await Get(me, "/me/settings")).GetProperty("rollInputMode").ValueKind);

        Assert.Equal(HttpStatusCode.NoContent,
            (await api.Client(api.Token(me)).PutAsJsonAsync("/me/settings", new { rollInputMode = "manual_only" })).StatusCode);
        await api.Client(api.Token(me)).PutAsJsonAsync("/me/settings", new { rollInputMode = "both" });

        Assert.Equal("both", (await Get(me, "/me/settings")).GetProperty("rollInputMode").GetString());
        Assert.Equal(1, await api.Db.Scalar<long>($"select count(*) from public.player_settings where player_id = '{me.PlayerId}'"));
    }

    [Fact]
    public async Task Settings_mode_is_checked()
    {
        var me = await User("bad-mode");
        var res = await api.Client(api.Token(me)).PutAsJsonAsync("/me/settings", new { rollInputMode = "sometimes" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("roll_input_mode_invalid", await Code(res));
    }

    [Fact]
    public async Task An_acting_admin_still_writes_and_reads_their_own_rows()
    {
        // RLS checked current_player_id() with no room, which ignores the Acting As pointer.
        var admin = await User("admin", admin: true);
        var target = await User("target");
        await api.Db.Execute($"insert into public.admin_acting_as (admin_player_id, acting_as_player_id) values ('{admin.PlayerId}', '{target.PlayerId}')");

        await api.Client(api.Token(admin)).PutAsJsonAsync("/me/settings", new { rollInputMode = "manual_only" });
        await api.Client(api.Token(admin)).PutAsJsonAsync("/me/usual-drinks/coffee", new { milk = "Dairy", sugar = "None", decaf = false });

        Assert.Equal("manual_only", await api.Db.Scalar<string>($"select roll_input_mode from public.player_settings where player_id = '{admin.PlayerId}'"));
        Assert.Equal(0, await api.Db.Scalar<long>($"select count(*) from public.player_settings where player_id = '{target.PlayerId}'"));
        Assert.Equal(0, await api.Db.Scalar<long>($"select count(*) from public.usual_drinks where player_id = '{target.PlayerId}'"));
        Assert.Equal("manual_only", (await Get(admin, "/me/settings")).GetProperty("rollInputMode").GetString());
    }
}
