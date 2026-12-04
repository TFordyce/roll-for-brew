using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class Order
{
    public Guid RoundId { get; set; }

    public string PlayerId { get; set; } = null!;

    public string DrinkType { get; set; } = null!;

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public virtual Player Player { get; set; } = null!;

    public virtual Round Round { get; set; } = null!;
}
