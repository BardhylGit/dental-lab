// @vitest-environment node
import { describe, expect, it } from 'vitest';
import { createAntiforgeryTokenStore } from './antiforgery';

/** A token fetch the test resolves or rejects explicitly, to control timing. */
function controlledFetches() {
  const pending: { resolve: (token: string) => void; reject: (error: Error) => void }[] = [];
  const fetchToken = () =>
    new Promise<string>((resolve, reject) => {
      pending.push({ resolve, reject });
    });
  return { fetchToken, pending };
}

describe('createAntiforgeryTokenStore', () => {
  it('fetches lazily and caches the token in memory', async () => {
    let calls = 0;
    const store = createAntiforgeryTokenStore(() => Promise.resolve(`token-${++calls}`));

    expect(calls).toBe(0);
    await expect(store.get()).resolves.toBe('token-1');
    await expect(store.get()).resolves.toBe('token-1');
    expect(calls).toBe(1);
  });

  it('shares one in-flight request between concurrent callers', async () => {
    const { fetchToken, pending } = controlledFetches();
    const store = createAntiforgeryTokenStore(fetchToken);

    const all = Promise.all([store.get(), store.get(), store.get()]);
    expect(pending).toHaveLength(1);
    pending[0]?.resolve('shared');

    await expect(all).resolves.toEqual(['shared', 'shared', 'shared']);
  });

  it('does not cache a failed fetch, so the next call tries again', async () => {
    const { fetchToken, pending } = controlledFetches();
    const store = createAntiforgeryTokenStore(fetchToken);

    const first = Promise.allSettled([store.get(), store.get()]);
    pending[0]?.reject(new Error('token endpoint down'));
    const results = await first;
    expect(results.map((r) => r.status)).toEqual(['rejected', 'rejected']);

    const retry = store.get();
    expect(pending).toHaveLength(2);
    pending[1]?.resolve('after-failure');
    await expect(retry).resolves.toBe('after-failure');
  });

  it('reset drops the cached token', async () => {
    let calls = 0;
    const store = createAntiforgeryTokenStore(() => Promise.resolve(`token-${++calls}`));

    await store.get();
    store.reset();

    await expect(store.get()).resolves.toBe('token-2');
  });

  it('an in-flight fetch from before reset never repopulates the store', async () => {
    const { fetchToken, pending } = controlledFetches();
    const store = createAntiforgeryTokenStore(fetchToken);

    const beforeReset = store.get();
    store.reset();
    pending[0]?.resolve('obsolete');
    await expect(beforeReset).resolves.toBe('obsolete');

    const afterReset = store.get();
    expect(pending).toHaveLength(2);
    pending[1]?.resolve('fresh');
    await expect(afterReset).resolves.toBe('fresh');
    await expect(store.get()).resolves.toBe('fresh');
  });

  it('an old fetch resolving after a newer one has started does not replace it', async () => {
    const { fetchToken, pending } = controlledFetches();
    const store = createAntiforgeryTokenStore(fetchToken);

    const old = store.get();
    store.reset();
    const current = store.get();
    expect(pending).toHaveLength(2);

    pending[1]?.resolve('fresh');
    pending[0]?.resolve('obsolete');
    await Promise.all([old, current]);

    await expect(store.get()).resolves.toBe('fresh');
    expect(pending).toHaveLength(2);
  });
});
