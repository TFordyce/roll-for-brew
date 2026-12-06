namespace RollForBrew.Tests.Harness;

/// <summary>One test's own database, and seed helpers for rooms, rounds, cards and casts (#672).</summary>
public sealed class World
{
    private static int _day;
    public required TestDatabase Db { get; init; }

    public static async Task<World> Create() => new() { Db = await TestPostgres.CreateDatabase() };

    public Task<TestUser> User(string tag) => Db.AddUser($"{tag}-{Guid.NewGuid():N}"[..16]);

    public async Task<Guid> Room(int daysAgo = 0)
    {
        var id = Guid.NewGuid();
        var day = new DateOnly(2030, 1, 1).AddDays(Interlocked.Increment(ref _day) * 3 - daysAgo);
        await Db.Execute($"insert into public.rooms (id, date) values ('{id}', '{day:yyyy-MM-dd}')");
        return id;
    }

    public async Task<Guid> Round(Guid room, TestUser starter, string status, int minutesAgo, params TestUser[] players)
    {
        var id = Guid.NewGuid();
        var resolved = status == "resolved" ? $"now() - interval '{minutesAgo - 5} minutes'" : "null";
        var closed = status == "open" ? "null" : $"now() - interval '{minutesAgo - 2} minutes'";
        await Db.Execute($"""
            insert into public.room_players (room_id, player_id)
            select '{room}', p from unnest(array[{string.Join(",", players.Select(p => $"'{p.PlayerId}'"))}]) p
            on conflict do nothing;
            insert into public.rounds (id, room_id, started_by, status, started_at, closed_at, resolved_at)
            values ('{id}', '{room}', '{starter.PlayerId}', '{status}', now() - interval '{minutesAgo} minutes', {closed}, {resolved});
            insert into public.round_participants (round_id, player_id)
            select '{id}', p from unnest(array[{string.Join(",", players.Select(p => $"'{p.PlayerId}'"))}]) p;
            """);
        return id;
    }

    public async Task<Guid> CardId(string name) => await Db.Scalar<Guid>($"select id from public.spell_cards where name = '{name.Replace("'", "''")}'");

    public async Task<Guid> Card(string name, string target, string tier, int? duration, params (string Role, string Kind, string Params)[] effects)
    {
        var id = Guid.NewGuid();
        await Db.Execute($"""
            insert into public.spell_cards (id, name, casting_time, target, tier, effect_text, duration_rounds)
            values ('{id}', '{name}', 'A', '{target}', '{tier}', '', {(duration?.ToString() ?? "null")});
            """);
        foreach (var (role, kind, ep) in effects)
            await Db.Execute($"insert into public.spell_card_effects (card_id, target_role, effect_kind, effect_params) values ('{id}', '{role}', '{kind}', '{ep}')");
        return id;
    }

    public async Task<Guid> Instance(string card, string location = "in_deck", TestUser? holder = null) =>
        await Instance(await CardId(card), location, holder);

    public async Task<Guid> Instance(Guid card, string location = "in_deck", TestUser? holder = null)
    {
        var id = Guid.NewGuid();
        await Db.Execute($"""
            insert into public.spell_deck_instances (id, card_id, location, held_by_player)
            values ('{id}', '{card}', '{location}', {(holder is null ? "null" : $"'{holder.PlayerId}'")})
            """);
        return id;
    }

    public async Task<Guid> Cast(
        Guid round, TestUser caster, Guid instance, string? target, string kind, string ep, string? role = "TARGET",
        bool pending = false, string? inputs = null, Guid? window = null, Guid? source = null)
    {
        var id = Guid.NewGuid();
        await Db.Execute($"""
            insert into public.spell_casts
              (id, round_id, caster_id, card_instance_id, target_player_id, target_pending, effect_kind, effect_params,
               target_role, cast_inputs, reaction_window_id, source_cast_id)
            values ('{id}', '{round}', '{caster.PlayerId}', '{instance}', {Q(target)}, {(pending ? "true" : "false")}, '{kind}', '{ep}',
                    {Q(role)}, {(inputs is null ? "null" : $"'{inputs}'")}, {Q(window?.ToString())}, {Q(source?.ToString())})
            """);
        return id;
    }

    public async Task<Guid> Effect(Guid room, TestUser target, TestUser caster, Guid cast, string card, string kind, string ep, int? remaining)
    {
        var id = Guid.NewGuid();
        await Db.Execute($"""
            insert into public.spell_active_effects
              (id, room_id, target_player_id, caster_id, source_cast_id, card_id, effect_kind, effect_params, rounds_remaining)
            values ('{id}', '{room}', '{target.PlayerId}', '{caster.PlayerId}', '{cast}', '{await CardId(card)}', '{kind}', '{ep}',
                    {(remaining?.ToString() ?? "null")})
            """);
        return id;
    }

    /// <summary>A live Draw Redirect mark by <paramref name="caster"/> on <paramref name="target"/>, cast in <paramref name="round"/>.</summary>
    public async Task<Guid> Mark(Guid room, Guid round, TestUser caster, TestUser target, string trigger)
    {
        var name = trigger == "next_crit" ? "Marked for Brew" : "Stale Biscuit";
        var ep = trigger == "next_crit"
            ? """{"persist": true, "trigger": "next_crit", "participated_rounds_after_cast": 5}"""
            : """{"persist": true, "trigger": "next_draw"}""";
        var cast = await Cast(round, caster, await Instance(name), target.PlayerId, "draw_redirect", ep);
        await Effect(room, target, caster, cast, name, "draw_redirect", ep, null);
        return cast;
    }

    private static string Q(string? v) => v is null ? "null" : $"'{v}'";
}
