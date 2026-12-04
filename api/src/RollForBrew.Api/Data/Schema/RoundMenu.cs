using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class RoundMenu
{
    public Guid? RoundId { get; set; }

    public string? PlayerId { get; set; }

    public string? DrinkType { get; set; }

    public string? Milk { get; set; }

    public string? Sugar { get; set; }

    public bool? Decaf { get; set; }

    public bool? NoPreferenceSet { get; set; }
}
