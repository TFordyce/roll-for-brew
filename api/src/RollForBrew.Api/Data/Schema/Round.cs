using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class Round
{
    public Guid Id { get; set; }

    public Guid RoomId { get; set; }

    public string StartedBy { get; set; } = null!;

    public string Status { get; set; } = null!;

    public DateTime StartedAt { get; set; }

    public DateTime? ResolvedAt { get; set; }

    public string? BrewerId { get; set; }

    public int? CupsMade { get; set; }

    public int CurrentLayer { get; set; }

    public DateTime? ClosedAt { get; set; }

    public int BrewerModifierGain { get; set; }

    public string? BackfilledBy { get; set; }

    public DateTime? BackfilledAt { get; set; }

    public int ReplayGeneration { get; set; }

    public string? ResolutionTrace { get; set; }

    /// <summary>
    /// Issue #315: append-only array of scrapped replay generations, each { generation, brewer_id, cups_made, brewer_modifier_gain, resolved_at, resolution_trace, rolls, layer_participants }. Feeds the deferred generation-0 Round Recap disclosure; rounds.replay_generation is the live counter.
    /// </summary>
    public string ScrappedGenerations { get; set; } = null!;

    /// <summary>
    /// Issue #351: layer-0 rollers whose generation-0 roll _rr_scrap_round carried over on scrap because they hold an active negative-polarity roll-domain ward -- they do not re-roll in the replay generation, and resolve_round emits a `roll_frozen` Trace step for each. Empty unless the round has been scrapped for replay.
    /// </summary>
    public List<string> ReplayFrozenRollers { get; set; } = null!;

    /// <summary>
    /// Issue #407 / ADR 0007: layer-0 Resolution Summary written by resolve_round beside resolution_trace -- one { player_id, roll, snapshot, composed, total, nat, dice_reduced } entry per layer-0 roller. Null for rounds resolved before it existed (no backfill).
    /// </summary>
    public string? ResolutionSummary { get; set; }

    /// <summary>
    /// Issue #432 (spec #401): what made the Tea Maker brew, when a later round reads it back. &apos;brew_iou&apos; -- a Brew IOU override picked the Tea Maker, so its caster owes a Brew Debt; &apos;brew_debt&apos; -- this round paid that debt. Null otherwise. Written by finalize_layer; cleared by _rr_scrap_round.
    /// </summary>
    public string? BrewerSource { get; set; }

    /// <summary>
    /// Issue #432: the Brew IOU cast behind brewer_source (the same cast on both the Brew IOU round and the round that pays it). SET NULL when the cast is deleted (a Round replay scrap of the Brew IOU round).
    /// </summary>
    public Guid? BrewerSourceCastId { get; set; }

    public virtual Player? BackfilledByNavigation { get; set; }

    public virtual ICollection<BrewRating> BrewRatings { get; set; } = new List<BrewRating>();

    public virtual Player? Brewer { get; set; }

    public virtual SpellCast? BrewerSourceCast { get; set; }

    public virtual ICollection<Order> Orders { get; set; } = new List<Order>();

    public virtual PendingRoundReplay? PendingRoundReplay { get; set; }

    public virtual ICollection<PendingSpellDraw> PendingSpellDraws { get; set; } = new List<PendingSpellDraw>();

    public virtual ICollection<Roll> Rolls { get; set; } = new List<Roll>();

    public virtual Room Room { get; set; } = null!;

    public virtual ICollection<RoundLayerParticipant> RoundLayerParticipants { get; set; } = new List<RoundLayerParticipant>();

    public virtual ICollection<RoundParticipant> RoundParticipants { get; set; } = new List<RoundParticipant>();

    public virtual ICollection<SpellActiveEffect> SpellActiveEffects { get; set; } = new List<SpellActiveEffect>();

    public virtual ICollection<SpellCast> SpellCasts { get; set; } = new List<SpellCast>();

    public virtual SpellReactionWindow? SpellReactionWindow { get; set; }

    public virtual Player StartedByNavigation { get; set; } = null!;
}
