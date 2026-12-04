using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class RoundLayerParticipant
{
    public Guid RoundId { get; set; }

    public int Layer { get; set; }

    public string PlayerId { get; set; } = null!;

    public DateTime? ExcludedAt { get; set; }

    public DateTime EnteredAt { get; set; }

    public virtual Player Player { get; set; } = null!;

    public virtual Round Round { get; set; } = null!;
}
