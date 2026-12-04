using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class StatsCupsMadeLast30Day
{
    public string? PlayerId { get; set; }

    public string? DisplayName { get; set; }

    public string? Email { get; set; }

    public long? CupsMade { get; set; }
}
