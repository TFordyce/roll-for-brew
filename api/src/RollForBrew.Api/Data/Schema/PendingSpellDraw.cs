using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class PendingSpellDraw
{
    public Guid RoundId { get; set; }

    public string PlayerId { get; set; } = null!;

    public string Trigger { get; set; } = null!;

    public DateTime CreatedAt { get; set; }

    public virtual Player Player { get; set; } = null!;

    public virtual Round Round { get; set; } = null!;
}
