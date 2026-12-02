import { setupServer } from 'msw/node';

/**
 * The one MSW server for every test file, started in setup.ts. Any request without a handler
 * fails the request (onUnhandledFrame: 'error'), so no test can reach the real backend or any
 * external service. Tests add handlers with server.use(...); they are reset after each test.
 */
export const server = setupServer();
