import Link from "next/link";
import { redirect } from "next/navigation";
import { createClient, getCurrentPlayer } from "@/lib/supabase/server";
import { serverApi } from "@/lib/api/server";
import { getPlayer } from "@/lib/api/reads";
import { getAdminModeEnabled, getHoldOwnDieUntilReveal } from "@/lib/preferences";
import { canAccessTestRoom } from "@/lib/game/testRoomAccess";
import { initialsFrom } from "@/lib/game/initials";
import { Nav } from "@/app/Nav";
import { ParallaxBackdrop } from "@/app/_components/ParallaxBackdrop";
import { SignOutBadge } from "@/app/_components/SignOutBadge";
import { RoomViewProvider } from "@/lib/room/RoomViewProvider";
import { enterTodaysRoomAndLoadView } from "@/lib/room/loadInitialRoomView";
import { RoomScreen } from "@/app/rounds/RoomScreen";

export default async function HomePage() {
  const supabase = await createClient();
  const current = await getCurrentPlayer(supabase);

  if (!current) {
    redirect("/login");
  }

  const { playerId, user } = current;
  const api = await serverApi(supabase);

  const player = await getPlayer(api, playerId);
  const isAdmin = player?.isAdmin === true;
  const adminModeEnabled = isAdmin ? await getAdminModeEnabled() : false;
  const showAdminMenu = canAccessTestRoom({ isAdmin, adminModeEnabled });
  const holdOwnDieUntilReveal = await getHoldOwnDieUntilReveal();

  const { roomId, initialView } = await enterTodaysRoomAndLoadView(supabase);
  const signOutName = player?.displayName ?? player?.email ?? user.email ?? "";
  return (
    <RoomViewProvider roomId={roomId} initialView={initialView}>
      <RoomScreen
        variant="home"
        holdOwnDieUntilReveal={holdOwnDieUntilReveal}
        raterInitials={initialsFrom(player?.displayName ?? null, player?.email ?? user.email ?? "")}
        top={
          <>
            <ParallaxBackdrop playerId={playerId} />
            <SignOutBadge name={signOutName} showAdminMenu={showAdminMenu} />
          </>
        }
        afterTopPanels={
          <>
            <h1 className="font-display text-2xl font-semibold uppercase tracking-widest text-gilt-bright">
              Roll for Brew
            </h1>
            <Nav active="room" />
          </>
        }
        bottom={
          <div className="rounded-md bg-parchment/90 px-4 py-2 font-display text-xs uppercase tracking-widest">
            <Link href="/settings" className="text-tavern-panel underline hover:text-ember">
              Settings
            </Link>
          </div>
        }
      />
    </RoomViewProvider>
  );
}
