using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class Roll
{
    public Guid RoundId { get; set; }

    public string PlayerId { get; set; } = null!;

    public int Layer { get; set; }

    public int Value { get; set; }

    public string InputMode { get; set; } = null!;

    public int ModifierSnapshot { get; set; }

    public DateTime RolledAt { get; set; }

    public int? DiscardedValue { get; set; }

    public bool EnteredByAdmin { get; set; }

    public int Generation { get; set; }

    public virtual Player Player { get; set; } = null!;

    public virtual Round Round { get; set; } = null!;
}
