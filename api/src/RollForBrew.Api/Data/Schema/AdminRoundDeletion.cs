using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class AdminRoundDeletion
{
    public Guid Id { get; set; }

    public Guid RoundId { get; set; }

    public Guid RoomId { get; set; }

    public string RoundStatus { get; set; } = null!;

    public string? RoundStartedBy { get; set; }

    public DateTime RoundStartedAt { get; set; }

    public string ActorPlayerId { get; set; } = null!;

    public string Reason { get; set; } = null!;

    public DateTime DeletedAt { get; set; }

    public string? BrewerId { get; set; }

    public int? BrewerModifierGainReverted { get; set; }

    public virtual Player ActorPlayer { get; set; } = null!;

    public virtual Room Room { get; set; } = null!;
}
