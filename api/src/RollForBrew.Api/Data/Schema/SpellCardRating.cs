using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class SpellCardRating
{
    public Guid Id { get; set; }

    public Guid CardId { get; set; }

    public string RaterPlayerId { get; set; } = null!;

    public int Score { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public virtual SpellCard Card { get; set; } = null!;

    public virtual Player RaterPlayer { get; set; } = null!;
}
