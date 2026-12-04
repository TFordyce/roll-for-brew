using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class SpellDraw
{
    public Guid Id { get; set; }

    public string PlayerId { get; set; } = null!;

    public Guid CardInstanceId { get; set; }

    public string Trigger { get; set; } = null!;

    public DateTime DrawnAt { get; set; }

    public virtual SpellDeckInstance CardInstance { get; set; } = null!;

    public virtual Player Player { get; set; } = null!;
}
