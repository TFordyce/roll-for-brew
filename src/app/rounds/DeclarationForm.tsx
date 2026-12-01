"use client";

import { useActionState, type ReactNode } from "react";
import { SubmitButton } from "@/app/_components/SubmitButton";
import type { DeclarationActionState } from "@/app/rounds/roundActionHelpers";

const initialState: DeclarationActionState = { status: "idle" };

/** A declare-in / late-declare / withdraw button whose refusal shows inline under it. */
export function DeclarationForm({
  action,
  roundId,
  className,
  buttonClassName,
  children,
}: {
  action: (prev: DeclarationActionState, formData: FormData) => Promise<DeclarationActionState>;
  roundId: string;
  className: string;
  buttonClassName: string;
  children: ReactNode;
}) {
  const [state, formAction] = useActionState(action, initialState);
  return (
    <form action={formAction} className={className}>
      <input type="hidden" name="roundId" value={roundId} />
      <SubmitButton className={buttonClassName}>{children}</SubmitButton>
      {state.status === "error" ? (
        <p role="alert" className="mt-2 font-body text-xs text-red-500">
          {state.message}
        </p>
      ) : null}
    </form>
  );
}
