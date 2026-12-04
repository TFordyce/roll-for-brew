using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class BrewRating
{
    public Guid Id { get; set; }

    public Guid RoundId { get; set; }

    public string BrewerId { get; set; } = null!;

    public string RaterPlayerId { get; set; } = null!;

    public int Score { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public virtual Player Brewer { get; set; } = null!;

    public virtual Player RaterPlayer { get; set; } = null!;

    public virtual Round Round { get; set; } = null!;
}
