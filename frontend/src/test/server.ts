import { setupServer } from 'msw/node';
import { operationsStatusHandler } from './api';

/**
 * The one MSW server for every test file, started in setup.ts. Any request without a handler
 * fails the request (onUnhandledFrame: 'error'), so no test can reach the real backend or any
 * external service. Tests add handlers with server.use(...); they are reset after each test.
 *
 * The only initial handler answers the administrators' operations alert (T34) with "not monitored",
 * so the shell's alert stays hidden; a test's own server.use(...) handler takes precedence.
 */
export const server = setupServer(operationsStatusHandler());
