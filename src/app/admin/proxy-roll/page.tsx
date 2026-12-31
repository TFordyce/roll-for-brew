import Link from "next/link";
import { redirect } from "next/navigation";
import { createClient, getCurrentPlayer } from "@/lib/supabase/server";
import { serverApi } from "@/lib/api/server";
import { getAbsentRealPlayers, getActiveRound, getIsAdmin } from "@/lib/api/reads";
import { getAdminModeEnabled } from "@/lib/preferences";
import { canAccessTestRoom } from "@/lib/game/testRoomAccess";
import { CardFrame } from "@/app/_components/CardFrame";
import { ProxyRollForm } from "./ProxyRollForm";

export default async function AdminProxyRollPage() {
  const supabase = await createClient();
  const current = await getCurrentPlayer(supabase);

  if (!current) {
    redirect("/login");
  }

  const { playerId: realPlayerId } = current;
  const api = await serverApi(supabase);
  const isAdmin = await getIsAdmin(api, realPlayerId);
  const adminModeEnabled = await getAdminModeEnabled();

  if (!canAccessTestRoom({ isAdmin, adminModeEnabled })) {
    redirect("/");
  }

  const { roomId } = await api.enterTodaysRoom();
  const activeRound = await getActiveRound(api, roomId);
  const hasAnyRolls = activeRound ? (await api.getRoundHasAnyRolls(activeRound.id)).hasAnyRolls : false;
  const eligible = activeRound !== null && !hasAnyRolls;
  const absentPlayers = eligible ? await getAbsentRealPlayers(api, roomId) : [];

  return (
    <main className="relative isolate flex min-h-screen flex-col items-center gap-6 bg-tavern-plank p-8">
      <h1 className="font-display text-2xl font-semibold uppercase tracking-widest text-gilt-bright">Proxy Roll</h1>

      <section className="w-full max-w-md">
        <CardFrame title="Enter a roll on someone's behalf">
          {!activeRound ? (
            <p className="font-body text-sm text-parchment-dim">
              No round is currently in progress in today&apos;s room.
            </p>
          ) : hasAnyRolls ? (
            <p className="font-body text-sm text-parchment-dim">
              Today&apos;s round has already started rolling — a Proxy Roll can no longer join it.
            </p>
          ) : absentPlayers.length === 0 ? (
            <p className="font-body text-sm text-parchment-dim">
              Every real player is already present in today&apos;s room.
            </p>
          ) : (
            <ProxyRollForm roundId={activeRound.id} absentPlayers={absentPlayers} />
          )}
        </CardFrame>
      </section>

      <div className="rounded-md bg-parchment/90 px-4 py-2 font-display text-xs uppercase tracking-widest">
        <Link href="/admin/test-room" className="text-tavern-panel underline hover:text-ember">
          Back
        </Link>
      </div>
    </main>
  );
}
