using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class PortFlag
{
    public Guid Id { get; set; }

    public string Slice { get; set; } = null!;

    public Guid? RoomId { get; set; }

    public bool Enabled { get; set; }

    public DateTime CreatedAt { get; set; }

    public virtual Room? Room { get; set; }
}
