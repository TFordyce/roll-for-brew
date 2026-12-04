using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class SpellReactionPass
{
    public Guid Id { get; set; }

    public Guid WindowId { get; set; }

    public int PollRound { get; set; }

    public string PlayerId { get; set; } = null!;

    public DateTime PassedAt { get; set; }

    public string Reason { get; set; } = null!;

    public virtual Player Player { get; set; } = null!;

    public virtual SpellReactionWindow Window { get; set; } = null!;
}
