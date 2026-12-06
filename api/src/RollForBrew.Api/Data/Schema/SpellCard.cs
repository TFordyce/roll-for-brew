using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class SpellCard
{
    public Guid Id { get; set; }

    public string Name { get; set; } = null!;

    public string CastingTime { get; set; } = null!;

    public string Target { get; set; } = null!;

    public string Tier { get; set; } = null!;

    public string EffectText { get; set; } = null!;

    public int? DurationRounds { get; set; }

    public string? Polarity { get; set; }

    public string Edition { get; set; } = null!;

    public virtual ICollection<SpellActiveEffect> SpellActiveEffects { get; set; } = new List<SpellActiveEffect>();

    public virtual ICollection<SpellCardEffect> SpellCardEffects { get; set; } = new List<SpellCardEffect>();

    public virtual ICollection<SpellCardRating> SpellCardRatings { get; set; } = new List<SpellCardRating>();

    public virtual ICollection<SpellDeckInstance> SpellDeckInstances { get; set; } = new List<SpellDeckInstance>();
}
