using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class StatsBrewRatingLast30Day
{
    public string? PlayerId { get; set; }

    public decimal? AverageScore { get; set; }
}
