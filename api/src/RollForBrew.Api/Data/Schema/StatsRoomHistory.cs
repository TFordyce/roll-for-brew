using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class StatsRoomHistory
{
    public Guid? RoomId { get; set; }

    public DateOnly? Date { get; set; }

    public long? ResolvedRoundCount { get; set; }
}
