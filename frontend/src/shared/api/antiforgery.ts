/**
 * In-memory antiforgery token (ADR 0003). The token is fetched lazily before the first
 * state-changing request and shared: concurrent callers wait for one in-flight request.
 * - A failed fetch is not cached, so a later call tries again.
 * - reset() (after login/logout, T06/T08) drops the token and detaches any in-flight fetch,
 *   so an older response can never repopulate the store with an obsolete token.
 * The token is never persisted or logged.
 */
export interface AntiforgeryTokenStore {
  get(): Promise<string>;
  reset(): void;
}

export function createAntiforgeryTokenStore(fetchToken: () => Promise<string>): AntiforgeryTokenStore {
  let token: string | undefined;
  let inFlight: Promise<string> | undefined;
  let generation = 0;

  return {
    get(): Promise<string> {
      if (token !== undefined) {
        return Promise.resolve(token);
      }

      if (inFlight === undefined) {
        const requestedGeneration = generation;
        const request = fetchToken()
          .then((value) => {
            if (requestedGeneration === generation) {
              token = value;
            }

            return value;
          })
          .finally(() => {
            if (inFlight === request) {
              inFlight = undefined;
            }
          });
        inFlight = request;
      }

      return inFlight;
    },

    reset(): void {
      generation += 1;
      token = undefined;
      inFlight = undefined;
    },
  };
}
