using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class Room
{
    public Guid Id { get; set; }

    public DateOnly? Date { get; set; }

    public DateTime CreatedAt { get; set; }

    public bool IsTest { get; set; }

    public long Version { get; set; }

    public virtual ICollection<AdminModifierAdjustmentDeletion> AdminModifierAdjustmentDeletions { get; set; } = new List<AdminModifierAdjustmentDeletion>();

    public virtual ICollection<AdminRoundDeletion> AdminRoundDeletions { get; set; } = new List<AdminRoundDeletion>();

    public virtual ICollection<ModifierAdjustment> ModifierAdjustments { get; set; } = new List<ModifierAdjustment>();

    public virtual ICollection<PendingRoundReplay> PendingRoundReplays { get; set; } = new List<PendingRoundReplay>();

    public virtual ICollection<PortFlag> PortFlags { get; set; } = new List<PortFlag>();

    public virtual ICollection<RoomPlayer> RoomPlayers { get; set; } = new List<RoomPlayer>();

    public virtual Round? Round { get; set; }

    public virtual ICollection<SpellActiveEffect> SpellActiveEffects { get; set; } = new List<SpellActiveEffect>();
}
