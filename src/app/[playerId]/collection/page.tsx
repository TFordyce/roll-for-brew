import { notFound, redirect } from "next/navigation";
import { createClient, googlePlayerId } from "@/lib/supabase/server";
import { serverApi } from "@/lib/api/server";
import { getPlayer, getPlayerSpellCollection } from "@/lib/api/reads";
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

  const api = await serverApi(supabase);
  const targetPlayer = await getPlayer(api, targetPlayerId);

  if (!targetPlayer) {
    notFound();
  }

  const cards = await getPlayerSpellCollection(api, targetPlayerId);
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
