using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class StatsLossPercentageLast30Day
{
    public string? PlayerId { get; set; }

    public string? DisplayName { get; set; }

    public string? Email { get; set; }

    public long? RoundsPlayed { get; set; }

    public long? RoundsLost { get; set; }

    public decimal? LossPercentage { get; set; }
}
