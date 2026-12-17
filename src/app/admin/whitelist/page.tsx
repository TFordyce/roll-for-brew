import Link from "next/link";
import { redirect } from "next/navigation";
import { createClient, getCurrentPlayer } from "@/lib/supabase/server";
import { serverApi } from "@/lib/api/server";
import { getIsAdmin } from "@/lib/api/reads";
import { getAdminModeEnabled } from "@/lib/preferences";
import { canAccessTestRoom } from "@/lib/game/testRoomAccess";
import { CardFrame } from "@/app/_components/CardFrame";
import { AddToWhitelistForm } from "@/app/admin/whitelist/AddToWhitelistForm";
import { WhitelistRow } from "@/app/admin/whitelist/WhitelistRow";

export default async function AdminWhitelistPage() {
  const supabase = await createClient();
  const current = await getCurrentPlayer(supabase);

  if (!current) {
    redirect("/login");
  }

  const api = await serverApi(supabase);
  const isAdmin = await getIsAdmin(api, current.playerId);
  const adminModeEnabled = await getAdminModeEnabled();

  if (!canAccessTestRoom({ isAdmin, adminModeEnabled })) {
    redirect("/");
  }

  const entries = await api.adminListWhitelist();

  return (
    <main className="relative isolate flex min-h-screen flex-col items-center gap-6 bg-tavern-plank p-8">
      <h1 className="font-display text-2xl font-semibold uppercase tracking-widest text-gilt-bright">Whitelist</h1>

      <section className="w-full max-w-2xl">
        <CardFrame title="Add players">
          <p className="mb-4 font-body text-sm text-parchment-dim">
            Only whitelisted Google accounts can sign in. Add someone here before their first login.
          </p>
          <AddToWhitelistForm />
        </CardFrame>
      </section>

      <section className="w-full max-w-2xl">
        <CardFrame title={`Whitelisted (${entries.length})`}>
          {entries.length === 0 ? (
            <p className="font-body text-sm text-parchment-dim">Nobody is whitelisted.</p>
          ) : (
            <div className="overflow-x-auto">
              <table className="w-full text-left">
                <thead>
                  <tr className="border-b border-gilt-dark font-display text-[10px] uppercase tracking-widest text-parchment-dim">
                    <th className="pb-2 pr-3">Email</th>
                    <th className="pb-2 pr-3">Added</th>
                    <th className="pb-2">Action</th>
                  </tr>
                </thead>
                <tbody>
                  {entries.map((entry) => (
                    <WhitelistRow key={entry.email} entry={entry} />
                  ))}
                </tbody>
              </table>
            </div>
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
