using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class RoundParticipant
{
    public Guid RoundId { get; set; }

    public string PlayerId { get; set; } = null!;

    public DateTime DeclaredAt { get; set; }

    public DateTime? ExcludedAt { get; set; }

    public virtual Player Player { get; set; } = null!;

    public virtual Round Round { get; set; } = null!;
}
