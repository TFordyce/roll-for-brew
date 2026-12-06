using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class PendingRoundReplay
{
    public Guid RoundId { get; set; }

    public Guid RoomId { get; set; }

    public string CasterId { get; set; } = null!;

    public DateTime CreatedAt { get; set; }

    public virtual Player Caster { get; set; } = null!;

    public virtual Room Room { get; set; } = null!;

    public virtual Round Round { get; set; } = null!;
}
