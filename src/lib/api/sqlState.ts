import { ApiError } from "./client";

/** The `.rpc` error shape the Filler callers still switch on: `{ code: "RFBxx", message }`. */
export type SqlStateError = { code: string; message: string; details: string };

/**
 * Runs an API call and rethrows a refusal named in `codes` (problem code -> SQLSTATE) in the old `.rpc` error's
 * shape, with `messages` (SQLSTATE -> text) as its message when the problem has no detail. Anything else is
 * rethrown as is.
 */
export async function withSqlStates<T>(
  call: () => Promise<T>,
  codes: Record<string, string>,
  messages: Record<string, string> = {},
): Promise<T> {
  try {
    return await call();
  } catch (error) {
    const sqlState = error instanceof ApiError && error.code ? codes[error.code] : undefined;
    if (!sqlState) throw error;
    const message = (error as ApiError).detail ?? messages[sqlState] ?? "";
    throw { code: sqlState, message, details: message } satisfies SqlStateError;
  }
}
