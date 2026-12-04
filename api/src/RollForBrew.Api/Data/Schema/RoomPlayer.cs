using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class RoomPlayer
{
    public Guid RoomId { get; set; }

    public string PlayerId { get; set; } = null!;

    public int Modifier { get; set; }

    public DateTime CreatedAt { get; set; }

    public virtual Player Player { get; set; } = null!;

    public virtual Room Room { get; set; } = null!;
}
