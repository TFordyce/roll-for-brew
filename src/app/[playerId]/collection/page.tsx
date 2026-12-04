import { notFound, redirect } from "next/navigation";
import { createClient } from "@/lib/supabase/server";
import { getPlayer, googlePlayerId } from "@/lib/supabase/players";
import { getPlayerSpellCollection } from "@/lib/supabase/spellCards";
import { SpellCollectionPage } from "@/app/_components/SpellCollectionPage";

export default async function PlayerCollectionPage({
  params,
}: {
  params: Promise<{ playerId: string }>;
}) {
  const supabase = await createClient();
  const {
    data: { user },
  } = await supabase.auth.getUser();

  if (!user) {
    redirect("/login");
  }

  const viewerPlayerId = googlePlayerId(user);
  const { playerId: targetPlayerId } = await params;

  const targetPlayer = await getPlayer(supabase, targetPlayerId);

  if (!targetPlayer) {
    notFound();
  }

  const cards = await getPlayerSpellCollection(supabase, targetPlayerId);
  const heading =
    targetPlayerId === viewerPlayerId
      ? "Spell Collection"
      : `${targetPlayer.displayName ?? targetPlayer.email}'s Collection`;

  return (
    <SpellCollectionPage
      viewerPlayerId={viewerPlayerId}
      targetPlayerId={targetPlayerId}
      heading={heading}
      cards={cards}
    />
  );
}
