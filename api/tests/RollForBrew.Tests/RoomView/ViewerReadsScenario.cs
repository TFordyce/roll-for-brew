using RollForBrew.Api.Data;
using RollForBrew.Domain.RoomView;
using RollForBrew.Tests.Harness;

namespace RollForBrew.Tests.RoomView;

/// <summary>
/// One database that exercises every viewer read the room view ported from SQL at #665.
/// <list type="bullet">
/// <item>Yesterday's room <c>R0</c>: one resolved round <c>r0</c> where D marked B (Marked for Brew)
/// and gave A a Courage Token, both carried into today.</item>
/// <item>Today's room <c>R1</c>: <c>r1</c> resolved (rolls D 20, C 18 mod 0, B 18 mod 1, A 15; C cast a
/// 2-round Cast-Iron Kettle and B The Last Cuppa); <c>r2</c> closed at Layer 0 with A, B and C in and D
/// absent. In r2: a Cold Tea die on A, C's Yorkshire Terror waiting on a target, B's Brewmageddon
/// compelling A and C, A's Tea Party Revolt, C's Loaf of Lipton (C is exempt), an open Layer-0 window
/// holding A's Milk First? and a token spend, and an earlier closed Layer-0 window.</item>
/// <item>Hands: A holds Greater Detox (with Lesser Detox pending swap), B Tea Heist, C Last Drip, D Lucky Sip.</item>
/// <item>A owes draws for r0 and r1 (and one for the unresolved r2, which does not count).</item>
/// <item>The Test Room: an open round with A in it, and an admin F who is not a player there.</item>
/// </list>
/// E is a player in no room.
/// </summary>
public sealed class ViewerReadsScenario : IAsyncLifetime
{
    private static int _seq;

    public TestDatabase Db { get; private set; } = null!;
    public TestUser A { get; private set; } = null!;
    public TestUser B { get; private set; } = null!;
    public TestUser C { get; private set; } = null!;
    public TestUser D { get; private set; } = null!;
    public TestUser E { get; private set; } = null!;
    public TestUser F { get; private set; } = null!;

    public Guid R0 { get; } = Guid.NewGuid();
    public Guid R1 { get; } = Guid.NewGuid();
    public Guid TestRoom { get; private set; }
    public Guid Round0 { get; } = Guid.NewGuid();
    public Guid Round1 { get; } = Guid.NewGuid();
    public Guid Round2 { get; } = Guid.NewGuid();
    public Guid TestRound { get; } = Guid.NewGuid();

    public Guid HeldA { get; } = Guid.NewGuid();
    public Guid SwapA { get; } = Guid.NewGuid();
    public Guid HeldC { get; } = Guid.NewGuid();

    public Guid CastMark { get; } = Guid.NewGuid();
    public Guid CastCourage { get; } = Guid.NewGuid();
    public Guid CastKettle { get; } = Guid.NewGuid();
    public Guid CastCuppa { get; } = Guid.NewGuid();
    public Guid CastCold { get; } = Guid.NewGuid();
    public Guid CastYork { get; } = Guid.NewGuid();
    public Guid CastBrewm { get; } = Guid.NewGuid();
    public Guid CastRevolt { get; } = Guid.NewGuid();
    public Guid CastLoaf { get; } = Guid.NewGuid();
    public Guid CastMilk { get; } = Guid.NewGuid();
    public Guid CastSpend { get; } = Guid.NewGuid();

    public Guid EffectMark { get; } = Guid.NewGuid();
    public Guid EffectCourage { get; } = Guid.NewGuid();
    public Guid EffectKettle { get; } = Guid.NewGuid();
    public Guid EffectCuppa { get; } = Guid.NewGuid();

    public Guid OpenWindow { get; } = Guid.NewGuid();
    public Guid ClosedWindow { get; } = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        Db = await TestPostgres.CreateDatabase();
        var n = Interlocked.Increment(ref _seq);
        A = await Db.AddUser($"vr-a-{n}");
        B = await Db.AddUser($"vr-b-{n}");
        C = await Db.AddUser($"vr-c-{n}");
        D = await Db.AddUser($"vr-d-{n}");
        E = await Db.AddUser($"vr-e-{n}");
        F = await Db.AddUser($"vr-f-{n}", admin: true);
        TestRoom = await Db.Scalar<Guid>("select id from public.rooms where is_test limit 1");

        string Card(string name) => $"(select id from public.spell_cards where name = '{name.Replace("'", "''")}')";
        string a = A.PlayerId, b = B.PlayerId, c = C.PlayerId, d = D.PlayerId, f = F.PlayerId;

        await Db.Execute($$"""
            insert into public.rooms (id, date) values ('{{R0}}', date '2045-01-01'), ('{{R1}}', date '2045-01-02');
            insert into public.room_players (room_id, player_id, modifier) values
              ('{{R0}}', '{{a}}', 0), ('{{R0}}', '{{b}}', 0), ('{{R0}}', '{{c}}', 0), ('{{R0}}', '{{d}}', 0),
              ('{{R1}}', '{{a}}', 0), ('{{R1}}', '{{b}}', 1), ('{{R1}}', '{{c}}', 0), ('{{R1}}', '{{d}}', 0),
              ('{{TestRoom}}', '{{a}}', 0);

            insert into public.rounds (id, room_id, started_by, status, started_at, closed_at, resolved_at, brewer_id) values
              ('{{Round0}}', '{{R0}}', '{{a}}', 'resolved', now() - interval '2 days', now() - interval '2 days', now() - interval '2 days', '{{a}}'),
              ('{{Round1}}', '{{R1}}', '{{a}}', 'resolved', now() - interval '2 hours', now() - interval '2 hours', now() - interval '110 minutes', '{{a}}');
            insert into public.rounds (id, room_id, started_by, status, started_at, closed_at, current_layer) values
              ('{{Round2}}', '{{R1}}', '{{a}}', 'closed', now() - interval '10 minutes', now() - interval '9 minutes', 0),
              ('{{TestRound}}', '{{TestRoom}}', '{{a}}', 'open', now() - interval '1 minute', null, 0);
            insert into public.round_participants (round_id, player_id) values
              ('{{Round0}}', '{{a}}'), ('{{Round0}}', '{{b}}'), ('{{Round0}}', '{{c}}'), ('{{Round0}}', '{{d}}'),
              ('{{Round1}}', '{{a}}'), ('{{Round1}}', '{{b}}'), ('{{Round1}}', '{{c}}'), ('{{Round1}}', '{{d}}'),
              ('{{Round2}}', '{{a}}'), ('{{Round2}}', '{{b}}'), ('{{Round2}}', '{{c}}'),
              ('{{TestRound}}', '{{a}}');
            insert into public.rolls (round_id, player_id, layer, value, input_mode, modifier_snapshot) values
              ('{{Round1}}', '{{a}}', 0, 15, 'in_app', 0), ('{{Round1}}', '{{b}}', 0, 18, 'in_app', 1),
              ('{{Round1}}', '{{c}}', 0, 18, 'in_app', 0), ('{{Round1}}', '{{d}}', 0, 20, 'in_app', 0),
              ('{{Round2}}', '{{a}}', 0, 7, 'in_app', 0), ('{{Round2}}', '{{b}}', 0, 12, 'in_app', 1);

            insert into public.spell_deck_instances (id, card_id, location, held_by_player) values
              ('{{HeldA}}', {{Card("Greater Detox")}}, 'held', '{{a}}'),
              ('{{SwapA}}', {{Card("Lesser Detox")}}, 'pending_swap', '{{a}}'),
              (gen_random_uuid(), {{Card("Tea Heist")}}, 'held', '{{b}}'),
              ('{{HeldC}}', {{Card("Last Drip")}}, 'held', '{{c}}'),
              (gen_random_uuid(), {{Card("Lucky Sip")}}, 'held', '{{d}}');

            create temp table k (name text, instance uuid default gen_random_uuid()) on commit drop;
            insert into k (name) values ('Marked for Brew'), ('Liquid Courage'), ('Cast-Iron Kettle'), ('The Last Cuppa'),
              ('Cold Tea'), ('Yorkshire Terror'), ('Brewmageddon'), ('Tea Party Revolt'), ('Loaf of Lipton'), ('Milk First?');
            insert into public.spell_deck_instances (id, card_id, location)
              select k.instance, sc.id, 'in_deck' from k join public.spell_cards sc on sc.name = k.name;

            insert into public.spell_reaction_windows (id, round_id, layer, status, opened_at, closed_at) values
              ('{{ClosedWindow}}', '{{Round2}}', 0, 'closed', now() - interval '8 minutes', now() - interval '7 minutes'),
              ('{{OpenWindow}}', '{{Round2}}', 0, 'open', now() - interval '6 minutes', null);

            insert into public.spell_casts
              (id, round_id, caster_id, card_instance_id, target_player_id, target_pending, effect_kind, effect_params,
               cast_at, reaction_window_id, cast_inputs) values
              ('{{CastMark}}', '{{Round0}}', '{{d}}', (select instance from k where name = 'Marked for Brew'), '{{b}}', false, 'draw_redirect',
               '{"persist": true, "trigger": "next_crit", "participated_rounds_after_cast": 5}', now() - interval '2 days', null, '{}'),
              ('{{CastCourage}}', '{{Round0}}', '{{d}}', (select instance from k where name = 'Liquid Courage'), '{{a}}', false, 'courage_token',
               '{"dice": "1d6", "persist": true, "participated_rounds_from_cast": 3}', now() - interval '2 days', null, '{}'),
              ('{{CastKettle}}', '{{Round1}}', '{{c}}', (select instance from k where name = 'Cast-Iron Kettle'), '{{c}}', false, 'ward',
               '{"domain": ["modifier", "roll"], "polarity": ["negative"]}', now() - interval '2 hours', null, '{}'),
              ('{{CastCuppa}}', '{{Round1}}', '{{b}}', (select instance from k where name = 'The Last Cuppa'), '{{b}}', false, 'brewer_immunity',
               '{"mode": "last_cuppa", "persist": true, "undispellable": true, "override_proof": true}', now() - interval '2 hours', null, '{}'),
              ('{{CastCold}}', '{{Round2}}', '{{b}}', (select instance from k where name = 'Cold Tea'), '{{a}}', false, 'dice_modifier',
               '{"dice": "1d4"}', now() - interval '9 minutes', null, '{}'),
              ('{{CastYork}}', '{{Round2}}', '{{c}}', (select instance from k where name = 'Yorkshire Terror'), null, true, 'forced_reroll',
               '{}', now() - interval '9 minutes', null, '{}'),
              ('{{CastBrewm}}', '{{Round2}}', '{{b}}', (select instance from k where name = 'Brewmageddon'), null, false, 'compel_cast',
               '{}', now() - interval '9 minutes', null,
               jsonb_build_object('compelled', jsonb_build_array(
                 jsonb_build_object('player_id', '{{c}}', 'card_instance_id', '{{HeldC}}', 'casting_time', 'A'),
                 jsonb_build_object('player_id', '{{a}}', 'card_instance_id', '{{HeldA}}', 'casting_time', 'A')))),
              ('{{CastRevolt}}', '{{Round2}}', '{{a}}', (select instance from k where name = 'Tea Party Revolt'), null, false, 'tea_maker_override',
               '{"mode": "chosen", "picker": "lowest_roller"}', now() - interval '9 minutes', null,
               jsonb_build_object('revolt_picker', '{{a}}', 'revolt_pick_since', now())),
              ('{{CastLoaf}}', '{{Round2}}', '{{c}}', (select instance from k where name = 'Loaf of Lipton'), '{{c}}', false, 'tea_maker_override',
               '{"mode": "chosen", "exempt_from_rolling": true, "modifier_gain_multiplier": 2}', now() - interval '9 minutes', null, '{}'),
              ('{{CastMilk}}', '{{Round2}}', '{{a}}', (select instance from k where name = 'Milk First?'), '{{b}}', false, 'forced_reroll',
               '{}', now() - interval '5 minutes', '{{OpenWindow}}', '{}'),
              ('{{CastSpend}}', '{{Round2}}', '{{a}}', (select instance from k where name = 'Liquid Courage'), '{{a}}', false, 'dice_modifier',
               '{"dice": "1d6"}', now() - interval '4 minutes', '{{OpenWindow}}',
               jsonb_build_object('courage_token_cast_id', gen_random_uuid()::text));

            insert into public.spell_active_effects
              (id, room_id, target_player_id, caster_id, source_cast_id, card_id, effect_kind, effect_params, rounds_remaining, created_at, is_undispellable) values
              ('{{EffectMark}}', '{{R0}}', '{{b}}', '{{d}}', '{{CastMark}}', {{Card("Marked for Brew")}}, 'draw_redirect',
               '{"persist": true, "trigger": "next_crit", "participated_rounds_after_cast": 5}', null, now() - interval '2 days', false),
              ('{{EffectCourage}}', '{{R0}}', '{{a}}', '{{d}}', '{{CastCourage}}', {{Card("Liquid Courage")}}, 'courage_token',
               '{"dice": "1d6", "persist": true, "participated_rounds_from_cast": 3}', null, now() - interval '2 days' + interval '1 second', false),
              ('{{EffectKettle}}', '{{R1}}', '{{c}}', '{{c}}', '{{CastKettle}}', {{Card("Cast-Iron Kettle")}}, 'ward',
               '{"domain": ["modifier", "roll"], "polarity": ["negative"]}', 2, now() - interval '2 hours', false),
              ('{{EffectCuppa}}', '{{R1}}', '{{b}}', '{{b}}', '{{CastCuppa}}', {{Card("The Last Cuppa")}}, 'brewer_immunity',
               '{"mode": "last_cuppa", "persist": true, "undispellable": true, "override_proof": true}', null, now() - interval '2 hours' + interval '1 second', true);

            insert into public.pending_spell_draws (round_id, player_id, trigger, created_at) values
              ('{{Round0}}', '{{a}}', 'nat1', now() - interval '2 days'),
              ('{{Round1}}', '{{a}}', 'nat20', now() - interval '110 minutes'),
              ('{{Round2}}', '{{a}}', 'nat20', now() - interval '8 minutes');

            insert into public.admin_acting_as (admin_player_id, acting_as_player_id) values ('{{f}}', null);
            """);
    }

    public Task SetActingAs(TestUser admin, TestUser? target) =>
        Db.Execute($"update public.admin_acting_as set acting_as_player_id = {(target is null ? "null" : $"'{target.PlayerId}'")} where admin_player_id = '{admin.PlayerId}'");

    /// <summary>The projected room view as the API loads and projects it.</summary>
    public async Task<(string Viewer, LoadedRoomView Loaded, RoomViewResponse View)> Project(TestUser caller, Guid room)
    {
        await using var ds = RoomStore.BuildDataSource(Db.ApiConnectionString);
        var loaded = (await new RoomStore(ds).Read(caller.Caller, s => s.LoadView(room)))!;
        var view = RoomViewProjector.Project(loaded.Snapshot, loaded.Version, loaded.ViewerId, loaded.Extras);
        return (loaded.ViewerId, loaded, view);
    }

    public async Task DisposeAsync() => await Db.DisposeAsync();
}
