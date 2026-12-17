import Link from "next/link";
import { redirect } from "next/navigation";
import { createClient, getCurrentPlayer } from "@/lib/supabase/server";
import { serverApi } from "@/lib/api/server";
import { getCardAssignments, getIsAdmin, getRealPlayers, getTestPlayers } from "@/lib/api/reads";
import { getAdminModeEnabled } from "@/lib/preferences";
import { canAccessTestRoom } from "@/lib/game/testRoomAccess";
import { CardFrame } from "@/app/_components/CardFrame";
import { CardAssignmentTable } from "@/app/admin/cards/CardAssignmentTable";

export default async function AdminCardsPage() {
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

  const [cards, players, testPlayers] = await Promise.all([
    getCardAssignments(api),
    getRealPlayers(api),
    getTestPlayers(api),
  ]);

  return (
    <main className="relative isolate flex min-h-screen flex-col items-center gap-6 bg-tavern-plank p-8">
      <h1 className="font-display text-2xl font-semibold uppercase tracking-widest text-gilt-bright">
        Allocate Spell Cards
      </h1>

      <section className="w-full max-w-3xl">
        <CardFrame title={`Catalog (${cards.length} cards)`}>
          <CardAssignmentTable cards={cards} players={players} testPlayers={testPlayers} />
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
