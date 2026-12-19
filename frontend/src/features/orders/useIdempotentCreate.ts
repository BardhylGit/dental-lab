import type { UseMutationResult } from '@tanstack/react-query';
import { useRef, useState } from 'react';
import { ApiError } from '../../shared/api/apiError';
import { useCreateOrderMutation } from './ordersApi';

interface Attempt<TRequest> {
  readonly key: string;
  readonly fingerprint: string;
  readonly request: TRequest;
}

/** A mutation that sends a request with the caller's Idempotency-Key. */
export type KeyedSubmission<TRequest, TResult> = UseMutationResult<TResult, Error, { key: string; request: TRequest }>;

/**
 * Answers that happen before the backend looks at the Idempotency-Key (authentication, permissions,
 * antiforgery, a pending password change, throttling, timeouts) say nothing about an earlier attempt.
 */
const inconclusiveStatuses = new Set([401, 403, 408, 425, 429]);
const inconclusiveCodes = new Set(['antiforgery_validation_failed', 'password_change_required', 'unauthorized', 'forbidden']);

/**
 * Whether an error proves that the attempt created nothing.
 * - On the attempt's first send, any 4xx answer does: that request was refused and nothing was sent
 *   before it.
 * - After an ambiguous send, only a 4xx from the creation logic itself does: the backend replays a
 *   stored order before any business check (T15), so a business 4xx proves the earlier send created
 *   nothing, while an authentication, permission, antiforgery, password-change, throttling or timeout
 *   answer comes before the key is looked at and proves nothing.
 * Everything else (no answer, unreadable answer, 5xx) is ambiguous.
 */
export function isConfirmedRejection(error: unknown, afterAmbiguousSend = true): boolean {
  if (!(error instanceof ApiError) || error.kind !== 'http' || error.status === undefined || error.status < 400 || error.status >= 500) {
    return false;
  }

  return !afterAmbiguousSend || (!inconclusiveStatuses.has(error.status) && !inconclusiveCodes.has(error.code));
}

export type SubmitOutcome = 'sent' | 'busy' | 'blocked';

/**
 * Order creation with the backend's Idempotency-Key contract (T15/T17), in memory only:
 * - one key per logical attempt;
 * - an ambiguous outcome (no answer, unreadable answer, server error, or an answer that comes before
 *   the key is checked) leaves the attempt **unresolved**: its key and original request are kept, the
 *   explicit retry sends exactly them again (the backend returns the order if the first send was
 *   saved), and a changed request is refused ("blocked") instead of being sent under a new key, which
 *   could create a second order;
 * - only a confirmed rejection resolves the attempt; the operator may also abandon an unresolved
 *   attempt explicitly, after a warning that the order may already exist;
 * - nothing is retried automatically, and a second click while a request is in flight is ignored.
 */
export function useIdempotentCreate() {
  return useIdempotentSubmission(useCreateOrderMutation());
}

/**
 * The same contract for any request sent with an Idempotency-Key that creates something from the
 * complete request (order creation, T17; payment registration, T27).
 */
export function useIdempotentSubmission<TRequest, TResult>(create: KeyedSubmission<TRequest, TResult>) {
  const attempt = useRef<Attempt<TRequest> | undefined>(undefined);
  const inFlight = useRef(false);
  const [unresolved, setUnresolvedState] = useState(false);
  // Also kept in a ref: a navigation blocker reads it when the navigation happens.
  const unresolvedRef = useRef(false);
  const [lastError, setLastError] = useState<unknown>(undefined);
  const setUnresolved = (value: boolean) => {
    unresolvedRef.current = value;
    setUnresolvedState(value);
  };

  const send = (current: Attempt<TRequest>, onSuccess: (result: TResult) => void, onRejected: (error: unknown) => void) => {
    inFlight.current = true;
    const afterAmbiguousSend = unresolvedRef.current;
    setLastError(undefined);
    create.mutate(
      { key: current.key, request: current.request },
      {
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
      },
    );
  };

  return {
    /**
     * Sends a request. Without an unresolved attempt it starts a new one (new key). With one, the same
     * request is sent again with the original key; a different request is refused ('blocked').
     */
    submit(request: TRequest, onSuccess: (result: TResult) => void, onRejected: (error: unknown) => void): SubmitOutcome {
      if (inFlight.current) {
        return 'busy';
      }

      const fingerprint = JSON.stringify(request);
      const previous = attempt.current;
      if (previous !== undefined && unresolvedRef.current) {
        if (previous.fingerprint !== fingerprint) {
          return 'blocked';
        }

        send(previous, onSuccess, onRejected);
        return 'sent';
      }

      const current: Attempt<TRequest> = { key: crypto.randomUUID(), fingerprint, request };
      attempt.current = current;
      send(current, onSuccess, onRejected);
      return 'sent';
    },
    /** Sends the original request of the unresolved attempt again, with its key. */
    retry(onSuccess: (result: TResult) => void, onRejected: (error: unknown) => void) {
      if (attempt.current !== undefined && !inFlight.current) {
        send(attempt.current, onSuccess, onRejected);
      }
    },
    /** Explicitly gives up an unresolved attempt (its result may exist); the next save starts a new one. */
    abandon() {
      if (!inFlight.current) {
        attempt.current = undefined;
        setUnresolved(false);
        setLastError(undefined);
      }
    },
    /** True while an earlier send may or may not have created something (an order, a payment). */
    unresolved,
    /** The current value, for callbacks that run outside rendering (navigation blockers). */
    isUnresolved: () => unresolvedRef.current,
    /** The error of the last ambiguous send (to explain it: network, server, session, permission). */
    lastError,
    pending: create.isPending,
  };
}
