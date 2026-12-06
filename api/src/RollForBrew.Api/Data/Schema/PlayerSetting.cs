using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class PlayerSetting
{
    public string PlayerId { get; set; } = null!;

    public string RollInputMode { get; set; } = null!;

    public DateTime UpdatedAt { get; set; }

    public virtual Player Player { get; set; } = null!;
}
