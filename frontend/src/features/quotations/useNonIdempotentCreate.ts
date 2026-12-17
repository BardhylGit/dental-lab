import { useRef, useState } from 'react';
import { isConfirmedRejection } from '../orders/useIdempotentCreate';

/** Text input as an optional API value: blank is null, otherwise trimmed. */
export const clean = (value: string) => (value.trim().length === 0 ? null : value.trim());

interface Handlers<TResult> {
  onSuccess: (result: TResult) => void;
  onError: (error: Error) => void;
  onSettled: () => void;
}

/**
 * Creation of a draft quotation (direct or from an order) is not idempotent (T20: no key, no number).
 * A second click while a request is in flight is ignored. After an uncertain outcome (no answer,
 * unreadable answer, server error) nothing is retried automatically: the page tells the operator the
 * draft may already exist, points to the list to verify, and asks for confirmation before saving again.
 * A first send refused with a 4xx created nothing.
 */
export function useNonIdempotentCreate<TRequest, TResult>(mutate: (request: TRequest, handlers: Handlers<TResult>) => void) {
  const inFlight = useRef(false);
  const [uncertain, setUncertain] = useState<unknown>(undefined);
  return {
    uncertain,
    submit(request: TRequest, onSuccess: (result: TResult) => void, onRejected: (error: unknown) => void) {
      if (inFlight.current) {
        return;
      }

      inFlight.current = true;
      mutate(request, {
        onSuccess: (result) => {
          setUncertain(undefined);
          onSuccess(result);
        },
        onError: (error) => {
          if (isConfirmedRejection(error, false)) {
            onRejected(error);
          } else {
            setUncertain(error);
          }
        },
        onSettled: () => {
          inFlight.current = false;
        },
      });
    },
  };
}
