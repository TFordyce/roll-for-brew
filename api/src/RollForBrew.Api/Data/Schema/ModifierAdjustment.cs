using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class ModifierAdjustment
{
    public Guid Id { get; set; }

    public Guid RoomId { get; set; }

    public string TargetPlayerId { get; set; } = null!;

    public string ActorPlayerId { get; set; } = null!;

    public int Delta { get; set; }

    public string Reason { get; set; } = null!;

    public DateTime CreatedAt { get; set; }

    public virtual Player ActorPlayer { get; set; } = null!;

    public virtual Room Room { get; set; } = null!;

    public virtual Player TargetPlayer { get; set; } = null!;
}
