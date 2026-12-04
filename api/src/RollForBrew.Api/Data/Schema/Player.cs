using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class Player
{
    public string Id { get; set; } = null!;

    public string Email { get; set; } = null!;

    public string? DisplayName { get; set; }

    public string? AvatarUrl { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public bool IsAdmin { get; set; }

    public bool IsTest { get; set; }

    public virtual ICollection<AdminActingA> AdminActingAActingAsPlayers { get; set; } = new List<AdminActingA>();

    public virtual AdminActingA? AdminActingAAdminPlayer { get; set; }

    public virtual ICollection<AdminModifierAdjustmentDeletion> AdminModifierAdjustmentDeletionActorPlayers { get; set; } = new List<AdminModifierAdjustmentDeletion>();

    public virtual ICollection<AdminModifierAdjustmentDeletion> AdminModifierAdjustmentDeletionOriginalActorPlayers { get; set; } = new List<AdminModifierAdjustmentDeletion>();

    public virtual ICollection<AdminModifierAdjustmentDeletion> AdminModifierAdjustmentDeletionTargetPlayers { get; set; } = new List<AdminModifierAdjustmentDeletion>();

    public virtual ICollection<AdminRoundDeletion> AdminRoundDeletions { get; set; } = new List<AdminRoundDeletion>();

    public virtual ICollection<BrewRating> BrewRatingBrewers { get; set; } = new List<BrewRating>();

    public virtual ICollection<BrewRating> BrewRatingRaterPlayers { get; set; } = new List<BrewRating>();

    public virtual ICollection<ModifierAdjustment> ModifierAdjustmentActorPlayers { get; set; } = new List<ModifierAdjustment>();

    public virtual ICollection<ModifierAdjustment> ModifierAdjustmentTargetPlayers { get; set; } = new List<ModifierAdjustment>();

    public virtual ICollection<Order> Orders { get; set; } = new List<Order>();

    public virtual ICollection<PendingRoundReplay> PendingRoundReplays { get; set; } = new List<PendingRoundReplay>();

    public virtual ICollection<PendingSpellDraw> PendingSpellDraws { get; set; } = new List<PendingSpellDraw>();

    public virtual PlayerSetting? PlayerSetting { get; set; }

    public virtual ICollection<Roll> Rolls { get; set; } = new List<Roll>();

    public virtual ICollection<RoomPlayer> RoomPlayers { get; set; } = new List<RoomPlayer>();

    public virtual ICollection<Round> RoundBackfilledByNavigations { get; set; } = new List<Round>();

    public virtual ICollection<Round> RoundBrewers { get; set; } = new List<Round>();

    public virtual ICollection<RoundLayerParticipant> RoundLayerParticipants { get; set; } = new List<RoundLayerParticipant>();

    public virtual ICollection<RoundParticipant> RoundParticipants { get; set; } = new List<RoundParticipant>();

    public virtual ICollection<Round> RoundStartedByNavigations { get; set; } = new List<Round>();

    public virtual ICollection<SpellActiveEffect> SpellActiveEffectCasters { get; set; } = new List<SpellActiveEffect>();

    public virtual ICollection<SpellActiveEffect> SpellActiveEffectTargetPlayers { get; set; } = new List<SpellActiveEffect>();

    public virtual ICollection<SpellCardRating> SpellCardRatings { get; set; } = new List<SpellCardRating>();

    public virtual ICollection<SpellCast> SpellCastCasters { get; set; } = new List<SpellCast>();

    public virtual ICollection<SpellCast> SpellCastTargetPlayers { get; set; } = new List<SpellCast>();

    public virtual SpellDeckInstance? SpellDeckInstance { get; set; }

    public virtual ICollection<SpellDraw> SpellDraws { get; set; } = new List<SpellDraw>();

    public virtual ICollection<SpellReactionPass> SpellReactionPasses { get; set; } = new List<SpellReactionPass>();

    public virtual ICollection<SpellReactionSkipVote> SpellReactionSkipVotes { get; set; } = new List<SpellReactionSkipVote>();

    public virtual ICollection<UsualDrink> UsualDrinks { get; set; } = new List<UsualDrink>();
}
