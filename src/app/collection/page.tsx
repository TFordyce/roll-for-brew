import { redirect } from "next/navigation";
import { createClient, googlePlayerId } from "@/lib/supabase/server";
import { serverApi } from "@/lib/api/server";
import { getPlayerSpellCollection } from "@/lib/api/reads";
import { SpellCollectionPage } from "@/app/_components/SpellCollectionPage";

export default async function CollectionPage() {
  const supabase = await createClient();
  const {
    data: { user },
  } = await supabase.auth.getUser();

  if (!user) {
    redirect("/login");
  }

  const playerId = googlePlayerId(user);
  const api = await serverApi(supabase);
  const cards = await getPlayerSpellCollection(api, playerId);

  return (
    <SpellCollectionPage
      viewerPlayerId={playerId}
      targetPlayerId={playerId}
      heading="Spell Collection"
      cards={cards}
    />
  );
}
