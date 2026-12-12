import { useRef, useState } from 'react';
import { isUncertain } from './orderErrors';
import { useCreateOrderMutation, type CreateOrderRequest, type Order } from './ordersApi';

interface Attempt {
  readonly key: string;
  readonly fingerprint: string;
  readonly request: CreateOrderRequest;
}

/**
 * Order creation with the backend's Idempotency-Key contract (T15/T17), in memory only:
 * - one key per logical attempt: the same request keeps its key; a changed request gets a new one;
 * - an uncertain outcome (no answer, unreadable answer, server error) keeps the key and the original
 *   request, so the explicit "retry" sends exactly that again and the backend returns the order if the
 *   first attempt was saved (never a second order);
 * - a confirmed rejection (4xx) ends the attempt; nothing is retried automatically, and a second click
 *   while a request is in flight is ignored.
 */
export function useIdempotentCreate() {
  const create = useCreateOrderMutation();
  const attempt = useRef<Attempt | undefined>(undefined);
  const inFlight = useRef(false);
  const [uncertain, setUncertain] = useState(false);

  const send = (current: Attempt, onSuccess: (order: Order) => void, onRejected: (error: unknown) => void) => {
    if (inFlight.current) {
      return;
    }

    inFlight.current = true;
    create.mutate(
      { key: current.key, request: current.request },
      {
        onSuccess: (order) => {
          attempt.current = undefined;
          setUncertain(false);
          onSuccess(order);
        },
        onError: (error) => {
          if (isUncertain(error)) {
            setUncertain(true);
            return;
          }

          attempt.current = undefined;
          setUncertain(false);
          onRejected(error);
        },
        onSettled: () => {
          inFlight.current = false;
        },
      },
    );
  };

  return {
    /** Submits the request: same request → same key (an ambiguous earlier attempt is retried); otherwise a new key. */
    submit(request: CreateOrderRequest, onSuccess: (order: Order) => void, onRejected: (error: unknown) => void) {
      if (inFlight.current) {
        return;
      }

      const fingerprint = JSON.stringify(request);
      const previous = attempt.current;
      const current: Attempt = previous !== undefined && previous.fingerprint === fingerprint ? previous : { key: crypto.randomUUID(), fingerprint, request };
      attempt.current = current;
      setUncertain(false);
      send(current, onSuccess, onRejected);
    },
    /** Sends the original request of an uncertain attempt again, with its key. */
    retry(onSuccess: (order: Order) => void, onRejected: (error: unknown) => void) {
      if (attempt.current !== undefined) {
        send(attempt.current, onSuccess, onRejected);
      }
    },
    uncertain,
    pending: create.isPending,
    error: create.error,
  };
}
