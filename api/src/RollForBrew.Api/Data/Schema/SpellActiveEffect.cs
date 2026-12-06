using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class SpellActiveEffect
{
    public Guid Id { get; set; }

    public Guid RoomId { get; set; }

    public string TargetPlayerId { get; set; } = null!;

    public string CasterId { get; set; } = null!;

    /// <summary>
    /// Issue #310: NOT NULL. The Cast Log row this effect was promoted from. ON DELETE CASCADE -- deleting the cast (or its round) re-projects the effect away.
    /// </summary>
    public Guid SourceCastId { get; set; }

    public Guid CardId { get; set; }

    public string EffectKind { get; set; } = null!;

    public string EffectParams { get; set; } = null!;

    /// <summary>
    /// Issue #310: immutable duration snapshot (spell_cards.duration_rounds at promotion time; NULL = unbounded ward). Never decremented -- how many rounds remain is derived by _rr_active_effects_as_of from the count of resolved rounds since the source cast.
    /// </summary>
    public int? RoundsRemaining { get; set; }

    public DateTime CreatedAt { get; set; }

    /// <summary>
    /// Issue #428 (spec #401 F2): no dispel can end this effect. Every dispel path skips it: get_dispellable_active_effects never offers it, end_active_effect refuses it, a compelled Detox does not count it as a legal target, and _rr_active_effects_as_of ignores any dispel cast naming it. Set from the effect row&apos;s `undispellable` marker; The Last Cuppa is the only user.
    /// </summary>
    public bool IsUndispellable { get; set; }

    /// <summary>
    /// Issue #429 (spec #401): the round this effect was ended in, when ended by something other than a dispel cast -- an Earl of Earl Grey title displaced by a newer Earl (cast, or passed on by a force). Not live as of that round or later (_rr_active_effects_as_of). Written by finalize_layer&apos;s commit step (_rr_apply_earl_title); cleared by _rr_scrap_round for the scrapped round.
    /// </summary>
    public Guid? EndedInRoundId { get; set; }

    public virtual SpellCard Card { get; set; } = null!;

    public virtual Player Caster { get; set; } = null!;

    public virtual Round? EndedInRound { get; set; }

    public virtual Room Room { get; set; } = null!;

    public virtual SpellCast SourceCast { get; set; } = null!;

    public virtual Player TargetPlayer { get; set; } = null!;
}
