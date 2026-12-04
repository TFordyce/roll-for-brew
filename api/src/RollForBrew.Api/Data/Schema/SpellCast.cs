using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class SpellCast
{
    public Guid Id { get; set; }

    public Guid RoundId { get; set; }

    public string CasterId { get; set; } = null!;

    public Guid CardInstanceId { get; set; }

    public string? TargetPlayerId { get; set; }

    public bool TargetPending { get; set; }

    public string? EffectKind { get; set; }

    public string? EffectParams { get; set; }

    public Guid? ParentCastId { get; set; }

    public DateTime CastAt { get; set; }

    public Guid? ReactionWindowId { get; set; }

    public bool Negated { get; set; }

    public long Seq { get; set; }

    public string? TargetRole { get; set; }

    public string? CastInputs { get; set; }

    public Guid? RedirectedToCastId { get; set; }

    public Guid? SeizedByCastId { get; set; }

    public Guid? CopiedCastId { get; set; }

    public int Generation { get; set; }

    /// <summary>
    /// Provenance link to another spell_casts row. Two uses: (1) sibling link for a two-sided persistent_modifier_transfer (spec §9) -- the target-side row points at the caster-side row in the same round; (2) a synthesised per-round tick (Bitter Leech bitter_leech_tick, Calami-Tea dice_tick) points at its origin cast, possibly in an earlier round. ON DELETE SET NULL (issue #441): deleting the origin round leaves later rounds&apos; tick rows in place, still applied, with this column null. Whole-cast negation keys off card_instance_id, not this column.
    /// </summary>
    public Guid? SourceCastId { get; set; }

    public virtual SpellDeckInstance CardInstance { get; set; } = null!;

    public virtual Player Caster { get; set; } = null!;

    public virtual SpellCast? CopiedCast { get; set; }

    public virtual ICollection<SpellCast> InverseCopiedCast { get; set; } = new List<SpellCast>();

    public virtual ICollection<SpellCast> InverseParentCast { get; set; } = new List<SpellCast>();

    public virtual ICollection<SpellCast> InverseRedirectedToCast { get; set; } = new List<SpellCast>();

    public virtual ICollection<SpellCast> InverseSeizedByCast { get; set; } = new List<SpellCast>();

    public virtual ICollection<SpellCast> InverseSourceCast { get; set; } = new List<SpellCast>();

    public virtual SpellCast? ParentCast { get; set; }

    public virtual SpellReactionWindow? ReactionWindow { get; set; }

    public virtual SpellCast? RedirectedToCast { get; set; }

    public virtual Round Round { get; set; } = null!;

    public virtual ICollection<Round> Rounds { get; set; } = new List<Round>();

    public virtual SpellCast? SeizedByCast { get; set; }

    public virtual SpellCast? SourceCast { get; set; }

    public virtual ICollection<SpellActiveEffect> SpellActiveEffects { get; set; } = new List<SpellActiveEffect>();

    public virtual Player? TargetPlayer { get; set; }
}
