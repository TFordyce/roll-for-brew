"use client";

import { useActionState } from "react";
import { addToWhitelistAction, type AddToWhitelistState } from "./actions";

const initialState: AddToWhitelistState = { status: "idle" };

export function AddToWhitelistForm() {
  const [state, formAction, isPending] = useActionState(addToWhitelistAction, initialState);

  return (
    <form action={formAction} className="flex flex-col gap-3">
      <label className="flex flex-col gap-1 font-body text-sm text-parchment">
        Emails
        <textarea
          name="emails"
          required
          rows={3}
          placeholder="someone@example.com, another@example.com"
          className="rounded-md border-2 border-gilt-dark bg-tavern-panel-dark px-2 py-1 font-body text-sm text-parchment focus:border-gilt focus:outline-none"
        />
      </label>
      <p className="font-body text-xs text-parchment-dim">
        One or more, separated by commas, spaces or new lines. They are trimmed and lowercased.
      </p>
      <button
        type="submit"
        disabled={isPending}
        className="self-start rounded-md border-2 border-gilt bg-ember px-4 py-2 font-display text-xs uppercase tracking-widest text-parchment hover:bg-ember-bright disabled:cursor-not-allowed disabled:border-gilt-dark disabled:bg-tavern-panel-dark disabled:text-parchment-dim"
      >
        {isPending ? "Adding…" : "Add to whitelist"}
      </button>

      {state.status === "error" ? (
        <p role="alert" className="font-body text-sm text-red-500">
          {state.message}
        </p>
      ) : null}
      {state.status === "success" ? (
        <div role="status" className="flex flex-col gap-1 font-body text-sm text-parchment">
          {state.added.length > 0 ? <p>Added: {state.added.join(", ")}</p> : null}
          {state.alreadyWhitelisted.length > 0 ? (
            <p className="text-parchment-dim">Already whitelisted: {state.alreadyWhitelisted.join(", ")}</p>
          ) : null}
        </div>
      ) : null}
    </form>
  );
}
