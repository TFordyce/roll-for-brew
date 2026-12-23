import { notFound, redirect } from "next/navigation";
import { createClient, googlePlayerId } from "@/lib/supabase/server";
import { serverApi } from "@/lib/api/server";
import { getBrewRatingAverage, getPlayer, getPlayerStatsSnapshot, getUsualDrinks } from "@/lib/api/reads";
import { windowFromParam } from "@/lib/api/params";
import { ProfilePage } from "@/app/_components/ProfilePage";

export default async function PlayerProfilePage({
  params,
  searchParams,
}: {
  params: Promise<{ playerId: string }>;
  searchParams: Promise<{ window?: string }>;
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
  const window = windowFromParam((await searchParams).window);

  const api = await serverApi(supabase);
  const targetPlayer = await getPlayer(api, targetPlayerId);

  if (!targetPlayer) {
    notFound();
  }

  const [brewRatingAverage, stats, usualDrinks] = await Promise.all([
    getBrewRatingAverage(api, targetPlayerId, window),
    getPlayerStatsSnapshot(api, targetPlayerId, window),
    getUsualDrinks(api, targetPlayerId),
  ]);

  return (
    <ProfilePage
      viewerPlayerId={viewerPlayerId}
      targetPlayerId={targetPlayerId}
      displayName={targetPlayer.displayName}
      email={targetPlayer.email}
      avatarUrl={targetPlayer.avatarUrl}
      brewRatingAverage={brewRatingAverage}
      stats={stats}
      window={window}
      usualDrinks={usualDrinks}
    />
  );
}
