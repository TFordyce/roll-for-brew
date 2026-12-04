using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class StatsRoomAdjustment
{
    public Guid? RoomId { get; set; }

    public Guid? AdjustmentId { get; set; }

    public DateTime? CreatedAt { get; set; }

    public int? Delta { get; set; }

    public string? Reason { get; set; }

    public string? ActorId { get; set; }

    public string? ActorDisplayName { get; set; }

    public string? ActorEmail { get; set; }

    public string? TargetId { get; set; }

    public string? TargetDisplayName { get; set; }

    public string? TargetEmail { get; set; }
}
