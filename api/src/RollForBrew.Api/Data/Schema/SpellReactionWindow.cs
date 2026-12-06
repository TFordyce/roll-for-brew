using System;
using System.Collections.Generic;

namespace RollForBrew.Api.Data.Schema;

public partial class SpellReactionWindow
{
    public Guid Id { get; set; }

    public Guid RoundId { get; set; }

    public int Layer { get; set; }

    public string Status { get; set; } = null!;

    public int PollRound { get; set; }

    public DateTime OpenedAt { get; set; }

    public DateTime? ClosedAt { get; set; }

    public int Generation { get; set; }

    public DateTime PollRoundStartedAt { get; set; }

    public virtual Round Round { get; set; } = null!;

    public virtual ICollection<SpellCast> SpellCasts { get; set; } = new List<SpellCast>();

    public virtual ICollection<SpellReactionPass> SpellReactionPasses { get; set; } = new List<SpellReactionPass>();

    public virtual ICollection<SpellReactionSkipVote> SpellReactionSkipVotes { get; set; } = new List<SpellReactionSkipVote>();
}
