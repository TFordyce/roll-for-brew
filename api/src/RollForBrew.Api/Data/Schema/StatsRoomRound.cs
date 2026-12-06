using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class StatsRoomRound
{
    public Guid? RoomId { get; set; }

    public Guid? RoundId { get; set; }

    public DateTime? ResolvedAt { get; set; }

    public int? CupsMade { get; set; }

    public string? StarterId { get; set; }

    public string? StarterDisplayName { get; set; }

    public string? StarterEmail { get; set; }

    public string? BrewerId { get; set; }

    public string? BrewerDisplayName { get; set; }

    public string? BrewerEmail { get; set; }

    public bool? HasProxyRoll { get; set; }

    public bool? Backfilled { get; set; }
}
