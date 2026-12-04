using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class Whitelist
{
    public string Email { get; set; } = null!;

    public DateTime CreatedAt { get; set; }
}
