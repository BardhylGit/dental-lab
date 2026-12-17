import type { UseMutationResult } from '@tanstack/react-query';
import { useRef, useState } from 'react';
import { isConfirmedRejection } from '../orders/useIdempotentCreate';
import type { KeyedRequest } from './quotationsApi';

export type AttemptOutcome = 'sent' | 'busy' | 'unresolved';

/**
 * An idempotent quotation operation (issue, convert-to-order) with the backend's Idempotency-Key
 * contract, in memory only (the same rules as T17 order creation):
 * - one key per logical attempt, sent with the version the operator reviewed;
 * - an ambiguous outcome (no answer, unreadable answer, server error, or an answer that comes before
 *   the key is checked: authentication, permissions, antiforgery, throttling) leaves the attempt
 *   **unresolved**: its key and version are kept and only the explicit retry sends exactly them again
 *   (the backend replays the stored result if the first send was saved); a new attempt with a new key
 *   is refused while one is unresolved;
 * - a confirmed rejection resolves the attempt, and so does a reload that shows the operation's effect
 *   (`settle`);
 * - nothing is retried automatically, and a second click while a request is in flight is ignored.
 */
export function useKeyedAttempt<TResult>(mutation: UseMutationResult<TResult, Error, KeyedRequest>) {
  const attempt = useRef<KeyedRequest | undefined>(undefined);
  const inFlight = useRef(false);
  const unresolvedRef = useRef(false);
  const [unresolved, setUnresolvedState] = useState(false);
  const [lastError, setLastError] = useState<unknown>(undefined);
  const setUnresolved = (value: boolean) => {
    unresolvedRef.current = value;
    setUnresolvedState(value);
  };

  const send = (current: KeyedRequest, onSuccess: (result: TResult) => void, onRejected: (error: unknown) => void) => {
    inFlight.current = true;
    const afterAmbiguousSend = unresolvedRef.current;
    setLastError(undefined);
    mutation.mutate(current, {
      onSuccess: (result) => {
        attempt.current = undefined;
        setUnresolved(false);
        onSuccess(result);
      },
      onError: (error) => {
        if (isConfirmedRejection(error, afterAmbiguousSend)) {
          attempt.current = undefined;
          setUnresolved(false);
          onRejected(error);
          return;
        }

        setLastError(error);
        setUnresolved(true);
      },
      onSettled: () => {
        inFlight.current = false;
      },
    });
  };

  return {
    /** Starts a new attempt (new key) for the version; refused while an earlier one is unresolved. */
    start(version: number, onSuccess: (result: TResult) => void, onRejected: (error: unknown) => void): AttemptOutcome {
      if (inFlight.current) {
        return 'busy';
      }

      if (unresolvedRef.current) {
        return 'unresolved';
      }

      const current: KeyedRequest = { key: crypto.randomUUID(), version };
      attempt.current = current;
      send(current, onSuccess, onRejected);
      return 'sent';
    },
    /** Sends the unresolved attempt again: the same key and the same version. */
    retry(onSuccess: (result: TResult) => void, onRejected: (error: unknown) => void) {
      if (attempt.current !== undefined && !inFlight.current) {
        send(attempt.current, onSuccess, onRejected);
      }
    },
    /** The reloaded state shows the operation's effect: the unresolved attempt needs no retry. */
    settle() {
      if (!inFlight.current) {
        attempt.current = undefined;
        setUnresolved(false);
        setLastError(undefined);
      }
    },
    unresolved,
    lastError,
    pending: mutation.isPending,
  };
}
