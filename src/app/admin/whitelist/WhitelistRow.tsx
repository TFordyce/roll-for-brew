"use client";

import { useActionState } from "react";
import { removeFromWhitelistAction, type RemoveFromWhitelistState } from "./actions";
import type { WhitelistEntry } from "@/lib/supabase/adminWhitelist";

const initialState: RemoveFromWhitelistState = { status: "idle" };

export function WhitelistRow({ entry }: { entry: WhitelistEntry }) {
  const [state, formAction, isPending] = useActionState(removeFromWhitelistAction, initialState);

  return (
    <tr className="border-b border-gilt-dark/50 align-top">
      <td className="py-2 pr-3 font-body text-sm text-parchment">{entry.email}</td>
      <td className="py-2 pr-3 font-body text-sm text-parchment-dim">{entry.createdAt.slice(0, 10)}</td>
      <td className="py-2">
        <form
          action={formAction}
          onSubmit={(event) => {
            if (!confirm(`Remove ${entry.email}? They are signed out at their next token refresh.`)) {
              event.preventDefault();
            }
          }}
        >
          <input type="hidden" name="email" value={entry.email} />
          <button
            type="submit"
            disabled={isPending}
            className="rounded-md border-2 border-gilt-dark bg-transparent px-3 py-1 font-display text-xs uppercase tracking-widest text-parchment-dim hover:border-gilt hover:text-parchment disabled:cursor-not-allowed"
          >
            {isPending ? "Removing…" : "Remove"}
          </button>
        </form>
        {state.status === "error" ? (
          <p role="alert" className="mt-1 font-body text-xs text-red-500">
            {state.message}
          </p>
        ) : null}
      </td>
    </tr>
  );
}
