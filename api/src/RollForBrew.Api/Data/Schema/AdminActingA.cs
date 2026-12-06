using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class AdminActingA
{
    public string AdminPlayerId { get; set; } = null!;

    public string? ActingAsPlayerId { get; set; }

    public virtual Player? ActingAsPlayer { get; set; }

    public virtual Player AdminPlayer { get; set; } = null!;
}
