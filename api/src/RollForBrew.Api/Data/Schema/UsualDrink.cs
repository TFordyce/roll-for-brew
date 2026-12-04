using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class UsualDrink
{
    public string PlayerId { get; set; } = null!;

    public string DrinkType { get; set; } = null!;

    public string Milk { get; set; } = null!;

    public string Sugar { get; set; } = null!;

    public DateTime UpdatedAt { get; set; }

    public bool Decaf { get; set; }

    public virtual Player Player { get; set; } = null!;
}
