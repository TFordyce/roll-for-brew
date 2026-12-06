using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class AdminModifierAdjustmentDeletion
{
    public Guid Id { get; set; }

    public Guid AdjustmentId { get; set; }

    public Guid RoomId { get; set; }

    public string TargetPlayerId { get; set; } = null!;

    public string OriginalActorPlayerId { get; set; } = null!;

    public int Delta { get; set; }

    public string OriginalReason { get; set; } = null!;

    public string ActorPlayerId { get; set; } = null!;

    public string Reason { get; set; } = null!;

    public DateTime DeletedAt { get; set; }

    public virtual Player ActorPlayer { get; set; } = null!;

    public virtual Player OriginalActorPlayer { get; set; } = null!;

    public virtual Room Room { get; set; } = null!;

    public virtual Player TargetPlayer { get; set; } = null!;
}
