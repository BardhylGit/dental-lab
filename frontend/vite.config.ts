import { existsSync, readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import react from '@vitejs/plugin-react';
import { defineConfig, type Plugin } from 'vite';

const root = import.meta.dirname;

/**
 * Development only: serves dev/config.json at /config.json. The production build never contains a
 * config.json; the deployment copies the real one from the data root (ADR 0001, D028).
 */
function developmentRuntimeConfig(): Plugin {
  return {
    name: 'dentallab-development-runtime-config',
    apply: 'serve',
    configureServer(server) {
      server.middlewares.use('/config.json', (_request, response) => {
        response.setHeader('Content-Type', 'application/json');
        response.setHeader('Cache-Control', 'no-store');
        response.end(readFileSync(resolve(root, 'dev/config.json')));
      });
    },
  };
}

/**
 * The dev server uses HTTPS with the exported ASP.NET Core development certificate, so it is
 * same-site with the local API (https://localhost:7230) like production. See README.md.
 */
function developmentCertificate() {
  const certificate = process.env.DENTALLAB_DEV_CERT ?? resolve(root, '.cert/localhost.pem');
  const key = process.env.DENTALLAB_DEV_CERT_KEY ?? resolve(root, '.cert/localhost.key');
  if (!existsSync(certificate) || !existsSync(key)) {
    throw new Error(
      `Development certificate not found (${certificate}). Export it with: ` +
        'dotnet dev-certs https --export-path .cert/localhost.pem --format Pem --no-password',
    );
  }
  return { cert: readFileSync(certificate), key: readFileSync(key) };
}

export default defineConfig(({ command, isPreview }) => ({
  plugins: [react(), developmentRuntimeConfig()],
  server: {
    port: 5173,
    strictPort: true,
    https: command === 'serve' && !isPreview ? developmentCertificate() : undefined,
  },
  preview: {
    port: 4173,
    strictPort: true,
  },
  build: {
    outDir: 'dist',
    emptyOutDir: true,
    sourcemap: false,
    // One ~1 MB bundle (Ant Design) is fine on the LAN and cached immutably; no need for the default 500 kB warning.
    chunkSizeWarningLimit: 1200,
  },
}));
