// Verifies the production build in dist/ (T05 acceptance criteria). Run after `npm run build`.
// Checks: IIS web.config with the SPA rewrite rule, no config.json (the deployment copies the real one
// from the data root), content-hashed assets, no source maps, and no external runtime resources.
import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative, resolve } from 'node:path';

const dist = resolve(import.meta.dirname, '..', 'dist');
const failures = [];
const fail = (message) => failures.push(message);

if (!existsSync(dist)) {
  console.error('dist/ not found. Run "npm run build" first.');
  process.exit(1);
}

function* walk(directory) {
  for (const entry of readdirSync(directory)) {
    const path = join(directory, entry);
    if (statSync(path).isDirectory()) {
      yield* walk(path);
    } else {
      yield path;
    }
  }
}

const files = [...walk(dist)].map((path) => relative(dist, path).replaceAll('\\', '/'));
const read = (name) => readFileSync(join(dist, name), 'utf8');

// 1. Required files and forbidden ones.
if (!files.includes('index.html')) fail('index.html is missing.');
if (!files.includes('web.config')) fail('web.config is missing.');
if (files.includes('config.json')) fail('config.json must not be in dist/ (the deployment provides it).');
for (const file of files.filter((f) => f.endsWith('.map'))) fail(`Source map in production output: ${file}`);

// 2. web.config: well-formed enough and carries the SPA rewrite rule and cache rules.
if (files.includes('web.config')) {
  const webConfig = read('web.config');
  if (!/<action\s+type="Rewrite"\s+url="\/index\.html"\s*\/>/.test(webConfig)) fail('web.config has no rewrite to /index.html.');
  if (!/matchType="IsFile"\s+negate="true"/.test(webConfig)) fail('web.config rewrite does not exclude existing files.');
  if (!/cacheControlMode="DisableCache"/.test(webConfig)) fail('web.config does not disable caching by default.');
  if (!/max-age=31536000, immutable/.test(webConfig)) fail('web.config has no immutable cache header for /assets.');
  if (!/<location path="config\.json">[\s\S]*?value="no-store"[\s\S]*?<\/location>/.test(webConfig)) {
    fail('web.config does not serve config.json with no-store.');
  }
  // T32: security headers.
  const csp = /name="Content-Security-Policy"\s+value="([^"]*)"/.exec(webConfig)?.[1];
  if (!csp) fail('web.config sends no Content-Security-Policy.');
  else {
    if (!/script-src 'self';/.test(csp)) fail("Content-Security-Policy must restrict scripts to 'self'.");
    if (!/connect-src 'self' https:\/\/[a-z0-9.-]+(:\d+)?;/.test(csp)) fail('Content-Security-Policy connect-src must name one HTTPS API origin.');
    if (/unsafe-eval|\*/.test(csp)) fail('Content-Security-Policy must not allow eval or wildcards.');
  }
  for (const header of ['X-Content-Type-Options', 'X-Frame-Options', 'Referrer-Policy', 'Strict-Transport-Security']) {
    if (!new RegExp(`name="${header}"`).test(webConfig)) fail(`web.config does not send ${header}.`);
  }
  if (!/removeServerHeader="true"/.test(webConfig)) fail('web.config does not remove the Server header.');
}

// 3. Assets are content-hashed (safe for immutable caching).
const assets = files.filter((f) => f.startsWith('assets/'));
if (assets.length === 0) fail('No files under assets/.');
for (const asset of assets) {
  if (!/-[A-Za-z0-9_-]{8,}\.[a-z0-9]+$/.test(asset)) fail(`Asset without a content hash: ${asset}`);
}

// 4. No external resources: HTML and CSS may reference only local files.
const external = /(?:src|href)\s*=\s*["'](?:https?:)?\/\/|url\(\s*["']?(?:https?:)?\/\/|@import\s+(?:url\()?\s*["']?(?:https?:)?\/\//i;
for (const file of files.filter((f) => /\.(html|css)$/.test(f))) {
  if (external.test(read(file))) fail(`External resource reference in ${file}.`);
}

// 5. JavaScript must not reference CDNs, remote fonts or analytics.
const forbiddenHosts = [
  'fonts.googleapis.com',
  'fonts.gstatic.com',
  'cdn.jsdelivr.net',
  'unpkg.com',
  'cdnjs.cloudflare.com',
  'ajax.googleapis.com',
  'googletagmanager.com',
  'google-analytics.com',
  'cdn.tailwindcss.com',
];
const hostsInJavaScript = new Set();
for (const file of files.filter((f) => f.endsWith('.js'))) {
  const content = read(file);
  for (const host of forbiddenHosts) {
    if (content.includes(host)) fail(`${file} references ${host}.`);
  }
  for (const match of content.matchAll(/https?:\/\/([a-z0-9.-]+)/gi)) hostsInJavaScript.add(match[1].toLowerCase());
}

if (failures.length > 0) {
  console.error('dist verification FAILED:');
  for (const message of failures) console.error(`  - ${message}`);
  process.exit(1);
}

console.log(`dist verification passed (${files.length} files, ${assets.length} hashed assets).`);
console.log('  web.config: SPA rewrite, no-cache default, config.json no-store, immutable /assets, CSP and security headers; config.json absent; no source maps.');
console.log('  HTML/CSS: no external references; JS: no CDN, remote-font or analytics hosts.');
console.log(`  Hosts that appear only as text in bundled JS (documentation links, XML namespaces): ${[...hostsInJavaScript].sort().join(', ') || 'none'}`);
