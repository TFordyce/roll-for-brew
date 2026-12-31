using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RollForBrew.Api.Data.Migrations
{
    /// <summary>
    /// Issue #728: takes Yorkshire Terror out of play. It is cast before the roll, so rerolling the target's unseen die
    /// changes nothing. Its deck instance moves to <c>benched</c>, which draws skip, even from a player's hand: a held
    /// card would go back to the deck once cast. The catalogue row and its effect stay, because past rounds show them.
    /// </summary>
    public partial class BenchYorkshireTerror : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                do $$
                declare
                  v_instance uuid;
                  v_holder text;
                begin
                  select i.id, case when i.location = 'held' then i.held_by_player end
                    into strict v_instance, v_holder
                    from public.spell_deck_instances i
                    join public.spell_cards c on c.id = i.card_id
                   where c.name = 'Yorkshire Terror' and not i.is_test_copy
                     for update of i;

                  update public.spell_deck_instances
                     set location = 'benched', held_by_player = null
                   where id = v_instance;

                  -- If the holder was choosing between it and a newly drawn card, they keep the new card.
                  update public.spell_deck_instances
                     set location = 'held'
                   where held_by_player = v_holder and location = 'pending_swap';
                end;
                $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                update public.spell_deck_instances i
                   set location = 'in_deck'
                  from public.spell_cards c
                 where c.id = i.card_id and c.name = 'Yorkshire Terror' and i.location = 'benched';
                """);
        }
    }
}
