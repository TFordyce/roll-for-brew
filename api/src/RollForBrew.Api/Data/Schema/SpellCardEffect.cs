using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class SpellCardEffect
{
    public Guid Id { get; set; }

    public Guid CardId { get; set; }

    public string TargetRole { get; set; } = null!;

    public string EffectKind { get; set; } = null!;

    public string EffectParams { get; set; } = null!;

    public int Ordinal { get; set; }

    public virtual SpellCard Card { get; set; } = null!;
}
