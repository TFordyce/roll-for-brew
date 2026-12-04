using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class SpellDeckInstance
{
    public Guid Id { get; set; }

    public Guid CardId { get; set; }

    public string Location { get; set; } = null!;

    public string? HeldByPlayer { get; set; }

    /// <summary>
    /// Issue #644: a Test Room copy of a card, made by an admin allocation to a Test Player. Never in_deck (parked at test_spent instead); End Test Session deletes it.
    /// </summary>
    public bool IsTestCopy { get; set; }

    public virtual SpellCard Card { get; set; } = null!;

    public virtual Player? HeldByPlayerNavigation { get; set; }

    public virtual ICollection<SpellCast> SpellCasts { get; set; } = new List<SpellCast>();

    public virtual ICollection<SpellDraw> SpellDraws { get; set; } = new List<SpellDraw>();
}
