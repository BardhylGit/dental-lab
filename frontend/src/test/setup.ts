import '@testing-library/jest-dom/vitest';
import { cleanup, configure } from '@testing-library/react';
import { afterAll, afterEach, beforeAll } from 'vitest';
import '../i18n';
import { server } from './server';

// Administration pages are code-split (React.lazy): the first render of a page in a test file
// also transforms and loads its chunk, which can take longer than the default 1 s (several seconds
// when many test files run in parallel).
configure({ asyncUtilTimeout: 10_000 });

// Network isolation for every test: unhandled requests are rejected, never sent.
beforeAll(() => server.listen({ onUnhandledFrame: 'error' }));
afterEach(() => {
  cleanup();
  server.resetHandlers();
});
afterAll(() => server.close());

// jsdom lacks matchMedia, which Ant Design's responsive components (Grid, Layout.Sider) use.
if (typeof window !== 'undefined' && typeof window.matchMedia !== 'function') {
  Object.defineProperty(window, 'matchMedia', {
    writable: true,
    value: (query: string): MediaQueryList => ({
      matches: false,
      media: query,
      onchange: null,
      addListener: () => undefined,
      removeListener: () => undefined,
      addEventListener: () => undefined,
      removeEventListener: () => undefined,
      dispatchEvent: () => false,
    }),
  });
}

// jsdom lacks ResizeObserver, which Ant Design's Typography ellipsis and tables use.
if (typeof window !== 'undefined' && (window as { ResizeObserver?: unknown }).ResizeObserver === undefined) {
  const noop = () => undefined;
  Object.defineProperty(window, 'ResizeObserver', {
    writable: true,
    value: function ResizeObserverStub() {
      return { observe: noop, unobserve: noop, disconnect: noop };
    },
  });
}
